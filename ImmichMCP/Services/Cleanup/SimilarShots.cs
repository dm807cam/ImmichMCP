using System.Globalization;
using ImmichMCP.Models.Assets;

namespace ImmichMCP.Services.Cleanup;

/// <summary>Tuning for <see cref="SimilarShots.FindSeries"/>.</summary>
public sealed record SimilarSeriesOptions
{
    /// <summary>Maximum time between two consecutive shots of the same series.</summary>
    public TimeSpan MaxGap { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum time between the first and the last shot of a series.</summary>
    public TimeSpan MaxSpan { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Minimum ThumbHash similarity (0..1) to at least one shot already in the series.</summary>
    public double MinSimilarity { get; init; } = 0.75;

    /// <summary>Shots taken further apart than this (both with GPS) are never the same scene.</summary>
    public double MaxDistanceMeters { get; init; } = 150;

    public int MinSize { get; init; } = 2;
}

/// <summary>A run of photos of the same scene taken moments apart.</summary>
public sealed record SimilarSeries(
    string SeriesId,
    IReadOnlyList<Asset> Assets,
    DateTime Start,
    DateTime End,
    double MinSimilarity);

/// <summary>Best-shot recommendation for one series.</summary>
public sealed record SeriesRecommendation(
    SimilarSeries Series,
    RankedAsset Best,
    IReadOnlyList<RankedAsset> Others,
    string Confidence,
    IReadOnlyList<string> Notes,
    long ReclaimableBytes)
{
    /// <summary>Selection string accepted by immich_similar_resolve: "keepId:otherId,otherId".</summary>
    public string Selection => $"{Best.Asset.Id}:{string.Join(",", Others.Select(o => o.Asset.Id))}";
}

/// <summary>
/// Finds "five shots of the same scene" series — photos that are not duplicates, but alternatives
/// of one moment — and suggests the best shot of each.
///
/// Grouping: photos are ordered by capture time; a photo joins the current series when it was taken
/// within <see cref="SimilarSeriesOptions.MaxGap"/> of the previous one, the series is not longer than
/// <see cref="SimilarSeriesOptions.MaxSpan"/>, it was not taken far away (GPS), and its ThumbHash
/// looks like at least one photo already in the series. ThumbHash is the tiny image placeholder Immich
/// returns with every asset, so no image has to be downloaded.
///
/// Ranking: within one scene and camera, a JPEG/HEIC that needs more bytes per pixel holds more fine
/// detail, which mostly means it is sharper (blur and camera shake compress well). That is combined with
/// the number of recognised faces, shutter speed, ISO and the user's own favorites/ratings/edits.
/// Whether eyes are open or the expression is right cannot be seen in metadata, which is why the
/// recommendation can be checked visually with immich_similar_review.
/// </summary>
public static class SimilarShots
{
    public static IReadOnlyList<SimilarSeries> FindSeries(IEnumerable<Asset> assets, SimilarSeriesOptions? options = null)
    {
        options ??= new SimilarSeriesOptions();

        var candidates = assets
            .Where(IsEligible)
            .DistinctBy(a => a.Id)
            .Select(a => (Asset: a, Features: ThumbHash.TryDecode(a.Thumbhash, out var f) ? f : null))
            .Where(x => x.Features is not null)
            .OrderBy(x => x.Asset.FileCreatedAt)
            .ThenBy(x => x.Asset.Id, StringComparer.Ordinal)
            .ToList();

        var result = new List<SimilarSeries>();
        var current = new List<(Asset Asset, ThumbHashFeatures Features)>();
        var currentMinSimilarity = 1.0;

        void Close()
        {
            if (current.Count >= options.MinSize)
            {
                var members = current.Select(c => c.Asset).ToList();
                result.Add(new SimilarSeries(
                    members[0].Id,
                    members,
                    members[0].FileCreatedAt,
                    members[^1].FileCreatedAt,
                    Math.Round(currentMinSimilarity, 3)));
            }

            current.Clear();
            currentMinSimilarity = 1.0;
        }

        foreach (var (asset, features) in candidates)
        {
            if (current.Count > 0)
            {
                var previous = current[^1].Asset;
                var joins = asset.FileCreatedAt - previous.FileCreatedAt <= options.MaxGap
                            && asset.FileCreatedAt - current[0].Asset.FileCreatedAt <= options.MaxSpan
                            && !TooFarApart(previous, asset, options.MaxDistanceMeters);

                double best = 0;
                if (joins)
                {
                    best = current.Max(c => ThumbHash.Similarity(c.Features, features!));
                    joins = best >= options.MinSimilarity;
                }

                if (joins)
                {
                    current.Add((asset, features!));
                    currentMinSimilarity = Math.Min(currentMinSimilarity, best);
                    continue;
                }

                Close();
            }

            current.Add((asset, features!));
        }

        Close();
        return result;
    }

    public static SeriesRecommendation Recommend(SimilarSeries series)
    {
        var ranked = Score(series.Assets);
        var ordered = ranked
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => MediaFacts.FileSize(r.Asset) ?? 0)
            .ThenBy(r => r.Asset.FileCreatedAt)
            .ToList();

        var best = ordered[0];
        var others = ordered.Skip(1).ToList();
        var notes = new List<string>();

        var margin = others.Count == 0 ? double.MaxValue : best.Score - others[0].Score;
        var bestCuration = Curation(best.Asset);
        string confidence;
        if (bestCuration > 0 && others.All(o => Curation(o.Asset) < bestCuration))
        {
            confidence = DuplicateRanker.ConfidenceHigh;
            notes.Add("You already marked this shot as a favorite or rated it.");
        }
        else if (margin >= 10)
        {
            confidence = DuplicateRanker.ConfidenceMedium;
        }
        else
        {
            confidence = DuplicateRanker.ConfidenceLow;
            notes.Add("The shots are technically very close; compare them visually with immich_similar_review.");
        }

        if (others.Any(o => o.Asset.IsFavorite))
        {
            notes.Add("Another shot in this series is a favorite; review before deleting.");
            if (confidence == DuplicateRanker.ConfidenceHigh) confidence = DuplicateRanker.ConfidenceMedium;
        }

        if (others.Any(o => !string.IsNullOrEmpty(o.Asset.LivePhotoVideoId)))
        {
            notes.Add("Some alternatives are live photos; their motion part is deleted with them.");
        }

        notes.Add("Metadata cannot tell closed eyes or expressions; this pick is based on sharpness proxies and your ratings.");

        return new SeriesRecommendation(
            series,
            best,
            others,
            confidence,
            notes,
            others.Sum(o => MediaFacts.FileSize(o.Asset) ?? 0));
    }

    /// <summary>Scores the shots of one series relative to each other.</summary>
    public static IReadOnlyList<RankedAsset> Score(IReadOnlyList<Asset> assets)
    {
        var bytesPerPixel = assets.ToDictionary(a => a.Id, BytesPerPixel);
        var maxBpp = bytesPerPixel.Values.Max() ?? 0;
        var sameFormat = assets.Select(a => MediaFacts.Extension(a).ToLowerInvariant()).Distinct().Count() == 1;
        var maxPixels = assets.Select(MediaFacts.Pixels).Max() ?? 0;
        var faces = assets.ToDictionary(a => a.Id, FaceCount);
        var maxFaces = faces.Values.Max();
        var exposures = assets.ToDictionary(a => a.Id, a => ParseExposureSeconds(a.ExifInfo?.ExposureTime));
        var fastest = exposures.Values.Where(e => e.HasValue).Min();
        var isos = assets.Select(a => a.ExifInfo?.Iso).Where(i => i is > 0).ToList();
        var minIso = isos.Count > 0 ? isos.Min() : null;

        var result = new List<RankedAsset>(assets.Count);
        foreach (var asset in assets)
        {
            double score = 0;
            var reasons = new List<string>();

            // Detail (sharpness proxy). Only fully trusted when every shot uses the same format.
            if (bytesPerPixel[asset.Id] is { } bpp && maxBpp > 0)
            {
                var ratio = bpp / maxBpp;
                score += (sameFormat ? 35 : 12) * ratio;
                if (assets.Count > 1)
                {
                    reasons.Add(ratio >= 0.999
                        ? "most fine detail of the series (usually the sharpest)"
                        : ratio < 0.85
                            ? $"{1 - ratio:P0} less detail than the best shot (possibly blurred)"
                            : "similar detail");
                }
            }

            var pixels = MediaFacts.Pixels(asset);
            if (pixels.HasValue && maxPixels > 0)
            {
                var ratio = (double)pixels.Value / maxPixels;
                score += 10 * ratio;
                if (ratio < 0.95) reasons.Add($"lower resolution ({MediaFacts.FormatDimensions(asset)})");
            }

            if (maxFaces > 0)
            {
                score += 12.0 * faces[asset.Id] / maxFaces;
                if (faces[asset.Id] == maxFaces) reasons.Add($"{maxFaces} recognised person(s) visible (most in the series)");
                else reasons.Add($"only {faces[asset.Id]} of {maxFaces} recognised people visible (someone turned away?)");
            }

            if (exposures[asset.Id] is { } exposure && fastest is { } min && exposure > min * 1.5 && exposure >= 1.0 / 30)
            {
                score -= Math.Min(10, 4 * Math.Log2(exposure / min));
                reasons.Add($"slower shutter ({asset.ExifInfo?.ExposureTime}s), more risk of motion blur");
            }

            if (asset.ExifInfo?.Iso is > 0 && minIso is > 0 && asset.ExifInfo.Iso > minIso * 1.5)
            {
                score -= 3;
                reasons.Add($"higher ISO {asset.ExifInfo.Iso} (more noise)");
            }

            if (asset.IsFavorite)
            {
                score += 30;
                reasons.Add("marked as favorite");
            }

            var rating = MediaFacts.Rating(asset);
            if (rating > 0)
            {
                score += rating * 5;
                reasons.Add($"rated {rating}★");
            }

            if (asset.IsEdited)
            {
                score += 6;
                reasons.Add("edited in Immich");
            }

            if (asset.IsOffline)
            {
                score -= 30;
                reasons.Add("file is offline");
            }

            result.Add(new RankedAsset(asset, Math.Round(score, 1), reasons));
        }

        return result;
    }

    // Favorite outranks any star rating; 0 = the user expressed no preference.
    private static int Curation(Asset asset) => (asset.IsFavorite ? 10 : 0) + MediaFacts.Rating(asset);

    internal static double? ParseExposureSeconds(string? exposure)
    {
        if (string.IsNullOrWhiteSpace(exposure)) return null;
        var text = exposure.Trim().TrimEnd('s', 'S').Trim();
        var slash = text.IndexOf('/');
        if (slash > 0 &&
            double.TryParse(text[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(text[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
            den > 0)
        {
            return num / den;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : null;
    }

    private static bool IsEligible(Asset asset)
    {
        if (!MediaFacts.IsImage(asset) || asset.IsTrashed) return false;
        if (asset.Visibility is "hidden" or "locked") return false;
        if (asset.Stack is not null) return false; // already grouped by the user
        // Rapid-fire screenshots are not "shots of a scene".
        var junk = UnwantedMediaDetector.Evaluate(asset, [UnwantedMediaDetector.Screenshot]);
        return junk is null || junk.Confidence < UnwantedMediaDetector.MediumThreshold;
    }

    private static double? BytesPerPixel(Asset asset)
    {
        var size = MediaFacts.FileSize(asset);
        var pixels = MediaFacts.Pixels(asset);
        return size.HasValue && pixels is > 0 ? (double)size.Value / pixels.Value : null;
    }

    private static int FaceCount(Asset asset) => asset.People?.Count(p => !p.IsHidden) ?? 0;

    private static bool TooFarApart(Asset a, Asset b, double maxMeters)
    {
        if (!MediaFacts.HasLocation(a) || !MediaFacts.HasLocation(b)) return false;
        const double earthRadius = 6_371_000;
        var lat1 = a.ExifInfo!.Latitude!.Value * Math.PI / 180;
        var lat2 = b.ExifInfo!.Latitude!.Value * Math.PI / 180;
        var dLat = lat2 - lat1;
        var dLon = (b.ExifInfo.Longitude!.Value - a.ExifInfo.Longitude!.Value) * Math.PI / 180;
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earthRadius * Math.Asin(Math.Sqrt(h)) > maxMeters;
    }
}
