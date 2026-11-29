using System.Text.RegularExpressions;
using ImmichMCP.Models.Assets;
using ImmichMCP.Models.Duplicates;

namespace ImmichMCP.Services.Cleanup;

/// <summary>Score and explanation for a single asset inside a duplicate group.</summary>
public sealed record RankedAsset(Asset Asset, double Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Keep/trash recommendation for one duplicate group.
/// </summary>
public sealed record DuplicateRecommendation(
    string DuplicateId,
    RankedAsset Keep,
    IReadOnlyList<RankedAsset> Trash,
    string Confidence,
    IReadOnlyList<string> Warnings,
    long ReclaimableBytes);

/// <summary>
/// Picks the best copy in a duplicate group and suggests the rest for deletion.
///
/// Exactly ONE asset is kept per group on purpose: when a resolve keeps a single asset, Immich
/// merges the albums, tags, favorite flag, best rating, descriptions and (unambiguous) location of
/// every trashed copy into the keeper, so nothing the user curated is lost.
///
/// The score is relative within the group: resolution and file size are normalised against the
/// best value in the group, then format, metadata completeness, user curation and file-name hints
/// (copies, messenger re-compressions) adjust it. Every point awarded is explained in Reasons.
/// </summary>
public static class DuplicateRanker
{
    public const string ConfidenceHigh = "high";
    public const string ConfidenceMedium = "medium";
    public const string ConfidenceLow = "low";

    // "IMG_1234 (1).jpg", "IMG_1234-1.jpg", "photo copy.jpg", "Foto - Kopie.jpg", "IMG_1234_copy.jpg"
    private static readonly Regex CopyMarker = new(
        @"(\s?\(\d{1,3}\)|[ _-](copy|kopie|copie|copia|kopia)( \(?\d+\)?)?|(?<=\d{3})[-~]\d{1,2})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static DuplicateRecommendation Recommend(DuplicateGroup group)
    {
        if (group.Assets.Count == 0)
        {
            throw new ArgumentException("Duplicate group has no assets.", nameof(group));
        }

        var ranked = Score(group);
        var ordered = ranked
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => MediaFacts.Pixels(r.Asset) ?? 0)
            .ThenByDescending(r => MediaFacts.FileSize(r.Asset) ?? 0)
            .ThenBy(r => r.Asset.CreatedAt) // earliest upload is most likely the original
            .ThenBy(r => r.Asset.Id, StringComparer.Ordinal)
            .ToList();

        var keep = ordered[0];
        var trash = ordered.Skip(1).ToList();
        var (confidence, warnings) = AssessConfidence(keep, trash);
        var reclaimable = trash.Sum(t => MediaFacts.FileSize(t.Asset) ?? 0);

        return new DuplicateRecommendation(group.DuplicateId, keep, trash, confidence, warnings, reclaimable);
    }

    /// <summary>Scores every asset in the group. Exposed for testing and for manual overrides.</summary>
    public static IReadOnlyList<RankedAsset> Score(DuplicateGroup group)
    {
        var assets = group.Assets;
        var maxPixels = assets.Select(MediaFacts.Pixels).Max() ?? 0;
        var maxSize = assets.Select(MediaFacts.FileSize).Max() ?? 0;
        var distinctPixels = assets.Select(MediaFacts.Pixels).Where(p => p.HasValue).Distinct().Count();
        var distinctSizes = assets.Select(MediaFacts.FileSize).Where(s => s.HasValue).Distinct().Count();
        var immichSuggested = new HashSet<string>(group.SuggestedKeepAssetIds ?? [], StringComparer.Ordinal);

        var result = new List<RankedAsset>(assets.Count);
        foreach (var asset in assets)
        {
            double score = 0;
            var reasons = new List<string>();

            // --- Image quality proxies (dominant factors) ---
            var pixels = MediaFacts.Pixels(asset);
            if (pixels.HasValue && maxPixels > 0)
            {
                var ratio = (double)pixels.Value / maxPixels;
                score += 40 * ratio;
                if (distinctPixels > 1)
                {
                    reasons.Add(ratio >= 0.999
                        ? $"highest resolution ({MediaFacts.FormatDimensions(asset)})"
                        : $"lower resolution ({MediaFacts.FormatDimensions(asset)}, {ratio:P0} of best)");
                }
            }

            var size = MediaFacts.FileSize(asset);
            if (size.HasValue && maxSize > 0)
            {
                var ratio = (double)size.Value / maxSize;
                score += 25 * ratio;
                if (distinctSizes > 1)
                {
                    reasons.Add(ratio >= 0.999
                        ? $"largest file ({MediaFacts.FormatBytes(size.Value)}, least compressed)"
                        : $"smaller file ({MediaFacts.FormatBytes(size.Value)})");
                }
            }

            if (MediaFacts.IsRaw(asset))
            {
                score += 12;
                reasons.Add("RAW original");
            }
            else if (MediaFacts.IsHighQualityFormat(asset))
            {
                score += 6;
            }
            else if (MediaFacts.IsLossyWebFormat(asset))
            {
                score -= 6;
                reasons.Add($"web/messenger format ({MediaFacts.Extension(asset).TrimStart('.').ToUpperInvariant()})");
            }

            // --- Metadata completeness: copies sent through messengers/social apps lose EXIF ---
            var metadataPoints = 0;
            if (MediaFacts.HasCaptureDate(asset)) metadataPoints += 4;
            if (MediaFacts.HasCameraExif(asset)) metadataPoints += 5;
            if (MediaFacts.HasLocation(asset)) metadataPoints += 5;
            if (!string.IsNullOrWhiteSpace(asset.ExifInfo?.LensModel)) metadataPoints += 1;
            score += metadataPoints;
            if (metadataPoints == 0)
            {
                reasons.Add("no camera metadata (likely a re-saved or forwarded copy)");
            }
            else if (MediaFacts.HasLocation(asset) && assets.Any(a => !MediaFacts.HasLocation(a)))
            {
                reasons.Add("has GPS location");
            }

            // --- User curation ---
            if (asset.IsFavorite)
            {
                score += 15;
                reasons.Add("marked as favorite");
            }

            var rating = MediaFacts.Rating(asset);
            if (rating > 0)
            {
                score += rating * 2;
                reasons.Add($"rated {rating}★");
            }

            if (asset.IsEdited)
            {
                score += 3;
                reasons.Add("edited in Immich");
            }

            if (!string.IsNullOrEmpty(asset.LivePhotoVideoId))
            {
                score += 3;
                reasons.Add("live/motion photo");
            }

            if (asset.People?.Any(p => !string.IsNullOrWhiteSpace(p.Name)) == true)
            {
                score += 2;
            }

            // --- File-name hints ---
            var stem = Path.GetFileNameWithoutExtension(asset.OriginalFileName ?? string.Empty);
            if (UnwantedMediaDetector.IsMessengerFileName(asset.OriginalFileName))
            {
                score -= 10;
                reasons.Add("messenger copy (re-compressed)");
            }
            else if (CopyMarker.IsMatch(stem))
            {
                score -= 8;
                reasons.Add("file name looks like a copy");
            }

            // --- Availability ---
            if (asset.IsOffline)
            {
                score -= 30;
                reasons.Add("file is offline (missing on disk)");
            }

            if (asset.IsTrashed)
            {
                score -= 50;
                reasons.Add("already in trash");
            }

            if (immichSuggested.Contains(asset.Id))
            {
                score += 2;
                reasons.Add("Immich also suggests keeping this");
            }

            result.Add(new RankedAsset(asset, Math.Round(score, 1), reasons));
        }

        return result;
    }

    private static (string Confidence, IReadOnlyList<string> Warnings) AssessConfidence(RankedAsset keep, IReadOnlyList<RankedAsset> trash)
    {
        var warnings = new List<string>();
        var lowered = false;

        var keepPixels = MediaFacts.Pixels(keep.Asset) ?? 0;
        foreach (var t in trash)
        {
            var name = t.Asset.OriginalFileName;

            if ((MediaFacts.Pixels(t.Asset) ?? 0) > keepPixels)
            {
                warnings.Add($"{name} has a higher resolution than the suggested keeper.");
                lowered = true;
            }

            if (!string.Equals(t.Asset.Type, keep.Asset.Type, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{name} is a {t.Asset.Type} while the keeper is a {keep.Asset.Type}.");
                lowered = true;
            }

            if (!string.IsNullOrEmpty(t.Asset.LivePhotoVideoId) && string.IsNullOrEmpty(keep.Asset.LivePhotoVideoId))
            {
                warnings.Add($"{name} is a live/motion photo; its motion part would be lost.");
                lowered = true;
            }

            if (t.Asset.IsEdited && !keep.Asset.IsEdited)
            {
                warnings.Add($"{name} has edits made in Immich that the keeper does not have.");
                lowered = true;
            }

            if (t.Asset.IsFavorite && !keep.Asset.IsFavorite)
            {
                warnings.Add($"{name} is a favorite; Immich will move the favorite flag to the keeper.");
            }

            if (MediaFacts.HasLocation(t.Asset) && !MediaFacts.HasLocation(keep.Asset))
            {
                warnings.Add($"{name} has a GPS location the keeper lacks; Immich copies it only if it is unambiguous.");
            }
        }

        var margin = trash.Count == 0 ? double.MaxValue : keep.Score - trash.Max(t => t.Score);
        if (lowered || margin < 3)
        {
            if (!lowered)
            {
                warnings.Add("Copies are nearly identical in quality; any of them is a fine keeper.");
            }

            return (lowered ? ConfidenceLow : ConfidenceMedium, warnings);
        }

        return (margin >= 8 ? ConfidenceHigh : ConfidenceMedium, warnings);
    }
}
