using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ImmichMCP.Client;
using ImmichMCP.Models.Assets;
using ImmichMCP.Models.Common;
using ImmichMCP.Models.Duplicates;
using ImmichMCP.Models.Search;
using ImmichMCP.Services.Cleanup;
using static ImmichMCP.Utils.ParsingHelpers;

namespace ImmichMCP.Tools;

/// <summary>
/// MCP tools for "similar shots": several photos of the same scene taken moments apart, where only
/// the best one is worth keeping. Unlike Immich's duplicate detection these are not near-identical.
/// </summary>
[McpServerToolType]
public static class SimilarTools
{
    private const int ScanPageSize = 1000;
    private const int MaxScan = 20000;
    private const int MaxReviewAssets = 12;
    private const int MaxSelections = 200;
    private const int ResolveBatchSize = 50;

    [McpServerTool(Name = "immich_similar_list", ReadOnly = true)]
    [Description(
        "Find series of similar shots: several photos of the same scene taken seconds apart (e.g. five tries of " +
        "the same group photo or sunset) that are NOT exact duplicates. Photos are grouped by capture time, GPS " +
        "and visual similarity of Immich's ThumbHash previews (no downloads). For every series the best shot is " +
        "suggested (most fine detail = usually sharpest, more recognised people visible, faster shutter, lower " +
        "ISO, your favorites/ratings/edits) and the others are suggested for deletion. Metadata cannot see closed " +
        "eyes or expressions: for low/medium confidence series, call immich_similar_review to look at the shots. " +
        "Read-only. Pass a series' selection (or all selections) to immich_similar_resolve.")]
    public static async Task<string> List(
        ImmichClient client,
        [Description("Only photos taken after this date/time (YYYY-MM-DD or ISO). Use continue_taken_after from a previous call to continue.")] string? takenAfter = null,
        [Description("Only photos taken before this date/time (YYYY-MM-DD or ISO)")] string? takenBefore = null,
        [Description("Max seconds between consecutive shots of one series (default: 30)")] int maxGapSeconds = 30,
        [Description("Max seconds from first to last shot of one series (default: 180)")] int maxSpanSeconds = 180,
        [Description("Visual similarity needed to join a series, 0..1 (default: 0.75; higher = stricter)")] double minSimilarity = 0.75,
        [Description("Minimum photos per series (default: 2)")] int minPhotos = 2,
        [Description("Photos to inspect per call (default: 5000, max: 20000)")] int maxScan = 5000,
        [Description("Maximum series to return (default: 25, max: 100)")] int limit = 25,
        [Description("Only photos of these people (comma-separated person IDs)")] string? personIds = null,
        CancellationToken cancellationToken = default)
    {
        var options = new SimilarSeriesOptions
        {
            MaxGap = TimeSpan.FromSeconds(Math.Clamp(maxGapSeconds, 1, 600)),
            MaxSpan = TimeSpan.FromSeconds(Math.Clamp(maxSpanSeconds, 1, 3600)),
            MinSimilarity = Math.Clamp(minSimilarity, 0, 1),
            MinSize = Math.Clamp(minPhotos, 2, 100)
        };
        limit = ClampPageSize(limit, 100);
        maxScan = Math.Clamp(maxScan, 1, MaxScan);
        var after = ParseDate(takenAfter);
        var before = ParseDate(takenBefore);

        var assets = new List<Asset>();
        var more = false;
        for (var page = 1; assets.Count < maxScan; page++)
        {
            var result = await client.SearchMetadataAsync(new MetadataSearchRequest
            {
                Page = page,
                Size = Math.Min(ScanPageSize, maxScan - assets.Count),
                Type = "IMAGE",
                TakenAfter = after,
                TakenBefore = before,
                PersonIds = ParseStringArray(personIds),
                Order = "asc",
                WithExif = true,
                WithPeople = true
            }, cancellationToken).ConfigureAwait(false);

            assets.AddRange(result.Items);
            more = !string.IsNullOrEmpty(result.NextPage) && result.Items.Count > 0;
            if (!more) break;
        }

        var series = SimilarShots.FindSeries(assets, options).ToList();
        DateTime? continueAfter = null;

        if (more && assets.Count > 0)
        {
            // The last series may continue in the next batch: drop it and resume from its start.
            var lastTaken = assets.Max(a => a.FileCreatedAt);
            continueAfter = lastTaken;
            if (series.Count > 0 && series[^1].End >= lastTaken - options.MaxGap)
            {
                continueAfter = series[^1].Start;
                series.RemoveAt(series.Count - 1);
            }
        }

        if (series.Count > limit)
        {
            continueAfter = series[limit].Start;
            series = series.Take(limit).ToList();
        }

        var recommendations = series.Select(SimilarShots.Recommend).ToList();
        var reclaimable = recommendations.Sum(r => r.ReclaimableBytes);

        var payload = new
        {
            summary = new
            {
                series_count = recommendations.Count,
                photos_in_series = recommendations.Sum(r => r.Series.Assets.Count),
                suggested_for_deletion = recommendations.Sum(r => r.Others.Count),
                reclaimable_bytes = reclaimable,
                reclaimable = MediaFacts.FormatBytes(reclaimable),
                by_confidence = new
                {
                    high = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceHigh),
                    medium = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceMedium),
                    low = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceLow)
                },
                scanned_photos = assets.Count,
                complete = continueAfter is null,
                // 1 ms earlier so the series' first shot is included whether takenAfter is inclusive or not.
                continue_taken_after = continueAfter?.AddMilliseconds(-1).ToUniversalTime().ToString("O")
            },
            series = recommendations.Select(r => new
            {
                series_id = r.Series.SeriesId,
                start = r.Series.Start,
                end = r.Series.End,
                photo_count = r.Series.Assets.Count,
                min_similarity = r.Series.MinSimilarity,
                confidence = r.Confidence,
                best = Describe(client, r.Best),
                others = r.Others.Select(o => Describe(client, o)).ToList(),
                selection = r.Selection,
                review_asset_ids = string.Join(",", r.Series.Assets.Select(a => a.Id)),
                reclaimable_bytes = r.ReclaimableBytes,
                notes = r.Notes
            }).ToList(),
            selections = string.Join(";", recommendations.Select(r => r.Selection)),
            next_steps = "Review uncertain series visually with immich_similar_review(assetIds = review_asset_ids), adjust " +
                         "the keeper if needed, then call immich_similar_resolve(selections, action = 'trash' or 'stack')."
        };

        return JsonSerializer.Serialize(McpResponse<object>.Success(
            payload,
            new McpMeta { Total = recommendations.Count, Next = payload.summary.continue_taken_after, ImmichBaseUrl = client.BaseUrl }));
    }

    [McpServerTool(Name = "immich_similar_review", ReadOnly = true)]
    [Description(
        "Show the photos of a series side by side so you can judge them visually (sharpness, closed eyes, " +
        "expressions, framing) and pick the best. Returns each photo as a small inline image (always inline, " +
        "independent of DOWNLOAD_MODE) labelled 'Photo N', plus its technical score and metadata. Read-only.")]
    public static async Task<CallToolResult> Review(
        ImmichClient client,
        [Description("Asset IDs to compare (comma-separated, max 12), e.g. review_asset_ids from immich_similar_list")] string assetIds,
        [Description("Image size: thumbnail (small, default) or preview (larger, more detail, more tokens)")] string? size = null,
        CancellationToken cancellationToken = default)
    {
        var ids = (ParseStringArray(assetIds) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Length == 0 || ids.Length > MaxReviewAssets)
        {
            return Text(McpErrorResponse.Create(
                ErrorCodes.Validation,
                $"Provide between 1 and {MaxReviewAssets} asset IDs.",
                meta: new McpMeta { ImmichBaseUrl = client.BaseUrl }), isError: true);
        }

        var rendition = string.Equals(size, "preview", StringComparison.OrdinalIgnoreCase) ? "preview" : "thumbnail";

        var assets = new List<Asset>();
        var missing = new List<string>();
        foreach (var id in ids)
        {
            var asset = await client.GetAssetAsync(id, cancellationToken).ConfigureAwait(false);
            if (asset is null) missing.Add(id);
            else assets.Add(asset);
        }

        if (assets.Count == 0)
        {
            return Text(McpErrorResponse.Create(
                ErrorCodes.NotFound,
                "None of the assets were found.",
                new { missing },
                new McpMeta { ImmichBaseUrl = client.BaseUrl }), isError: true);
        }

        var scores = SimilarShots.Score(assets).ToDictionary(r => r.Asset.Id);
        var images = new List<ContentBlock>();
        var listing = new List<object>();
        var warnings = new List<string>();
        if (missing.Count > 0) warnings.Add($"Not found: {string.Join(", ", missing)}");

        for (var i = 0; i < assets.Count; i++)
        {
            var asset = assets[i];
            var label = $"Photo {i + 1}";
            listing.Add(new
            {
                label,
                id = asset.Id,
                file_name = asset.OriginalFileName,
                taken_at = asset.FileCreatedAt,
                dimensions = MediaFacts.FormatDimensions(asset),
                file_size = MediaFacts.FileSize(asset),
                exposure_time = asset.ExifInfo?.ExposureTime,
                iso = asset.ExifInfo?.Iso,
                people = asset.People?.Where(p => !p.IsHidden).Select(p => string.IsNullOrWhiteSpace(p.Name) ? "(unnamed)" : p.Name).ToList(),
                is_favorite = asset.IsFavorite,
                rating = MediaFacts.Rating(asset),
                technical_score = scores[asset.Id].Score,
                reasons = scores[asset.Id].Reasons
            });

            images.Add(new TextContentBlock { Text = $"{label}: {asset.OriginalFileName} ({asset.Id})" });
            try
            {
                var (bytes, mimeType) = await client.DownloadAssetThumbnailAsync(asset.Id, rendition, cancellationToken).ConfigureAwait(false);
                images.Add(mimeType is "image/jpeg" or "image/png" or "image/webp" or "image/gif"
                    ? ImageContentBlock.FromBytes(bytes, mimeType)
                    : new EmbeddedResourceBlock
                    {
                        Resource = BlobResourceContents.FromBytes(bytes, client.GetAssetDownloadInfo(asset.Id, asset.OriginalFileName).ThumbnailUrl ?? string.Empty, mimeType)
                    });
            }
            catch (Exception ex) when (ex is ImmichApiException or InlineDownloadTooLargeException)
            {
                images.Add(new TextContentBlock { Text = $"{label}: image unavailable ({ex.Message})" });
                warnings.Add($"{label} could not be loaded.");
            }
        }

        var header = McpResponse<object>.Success(
            new
            {
                photos = listing,
                instructions = "Compare the photos below. Prefer sharp focus on the subject, open eyes, good expressions " +
                               "and framing. Then pass 'keepId:otherId,otherId' to immich_similar_resolve."
            },
            new McpMeta { Total = assets.Count, ImmichBaseUrl = client.BaseUrl },
            warnings);

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(header) }, .. images]
        };
    }

    [McpServerTool(Name = "immich_similar_resolve", Destructive = true)]
    [Description(
        "Apply best-shot choices to series of similar shots. selections is 'keepId:otherId,otherId' per series, " +
        "series separated by ';' (the 'selection'/'selections' values from immich_similar_list, adjusted after " +
        "review). action='trash' (default) moves the other shots to the trash and first merges their albums, tags, " +
        "favorite, rating and description into the kept photo. action='stack' deletes nothing: it stacks the " +
        "shots with the best one on top, so the alternatives disappear from the timeline but stay available. " +
        "Returns a preview unless confirm=true.")]
    public static async Task<string> Resolve(
        ImmichClient client,
        [Description("Selections: 'keepId:otherId,otherId;keepId2:otherId3' (one keeper per series)")] string selections,
        [Description("trash (default) or stack")] string? action = null,
        [Description("Must be true to apply; otherwise a preview is returned")] bool confirm = false,
        CancellationToken cancellationToken = default)
    {
        var mode = (action ?? "trash").Trim().ToLowerInvariant();
        if (mode is not ("trash" or "stack"))
        {
            return Error(client, ErrorCodes.Validation, "action must be 'trash' or 'stack'.");
        }

        if (!TryParseSelections(selections, out var parsed, out var parseError))
        {
            return Error(client, ErrorCodes.Validation, parseError!);
        }

        var allIds = parsed.SelectMany(s => s.Others.Prepend(s.Keep)).ToList();
        var assets = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        foreach (var id in allIds)
        {
            var asset = await client.GetAssetAsync(id, cancellationToken).ConfigureAwait(false);
            if (asset is null) missing.Add(id);
            else assets[id] = asset;
        }

        if (missing.Count > 0)
        {
            return Error(client, ErrorCodes.NotFound, $"{missing.Count} asset(s) not found; nothing was changed.", new { missing });
        }

        var affectedBytes = parsed.Sum(s => s.Others.Sum(id => MediaFacts.FileSize(assets[id]) ?? 0));
        var otherCount = parsed.Sum(s => s.Others.Count);

        if (!confirm)
        {
            var verb = mode == "trash" ? "moved to trash" : "stacked behind the kept photo";
            return Error(client, ErrorCodes.ConfirmationRequired,
                $"Applying requires confirm=true. Preview: {parsed.Count} series, {otherCount} photo(s) would be {verb}" +
                (mode == "trash" ? $" ({MediaFacts.FormatBytes(affectedBytes)})." : "."),
                new
                {
                    action = mode,
                    series_count = parsed.Count,
                    affected_photo_count = otherCount,
                    reclaimable_bytes = mode == "trash" ? affectedBytes : 0,
                    favorites_affected = parsed.SelectMany(s => s.Others).Count(id => assets[id].IsFavorite),
                    preview = parsed.Take(25).Select(s => new
                    {
                        keep = new { id = s.Keep, file_name = assets[s.Keep].OriginalFileName },
                        others = s.Others.Select(id => new { id, file_name = assets[id].OriginalFileName, is_favorite = assets[id].IsFavorite }).ToList()
                    }).ToList(),
                    preview_truncated = parsed.Count > 25
                });
        }

        var failed = new List<object>();
        var done = new List<object>();

        if (mode == "stack")
        {
            foreach (var s in parsed)
            {
                try
                {
                    var stack = await client.CreateStackAsync(s.Others.Prepend(s.Keep).ToArray(), cancellationToken).ConfigureAwait(false);
                    done.Add(new { keep = s.Keep, stack_id = stack?.Id, stacked = s.Others });
                }
                catch (ImmichApiException ex)
                {
                    failed.Add(new { keep = s.Keep, error = ex.Message });
                }
            }
        }
        else
        {
            // Group each series as an ad-hoc Immich duplicate group, then resolve it: Immich merges the
            // albums, tags, favorite, rating and description of the trashed shots into the keeper.
            var groups = new List<(Selection Selection, DuplicateResolveGroup Group)>();
            foreach (var s in parsed)
            {
                var groupId = Guid.NewGuid().ToString();
                try
                {
                    await client.BulkUpdateAssetsAsync(new AssetBulkUpdateRequest
                    {
                        Ids = s.Others.Prepend(s.Keep).ToArray(),
                        DuplicateId = groupId
                    }, cancellationToken).ConfigureAwait(false);
                    groups.Add((s, new DuplicateResolveGroup { DuplicateId = groupId, KeepAssetIds = [s.Keep], TrashAssetIds = s.Others.ToList() }));
                }
                catch (ImmichApiException ex)
                {
                    failed.Add(new { keep = s.Keep, error = ex.Message });
                }
            }

            foreach (var batch in groups.Chunk(ResolveBatchSize))
            {
                var results = await client.ResolveDuplicatesAsync(
                    new DuplicateResolveRequest { Groups = batch.Select(b => b.Group).ToList() },
                    cancellationToken).ConfigureAwait(false);
                var byId = results.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

                foreach (var (selection, group) in batch)
                {
                    if (byId.TryGetValue(group.DuplicateId, out var r) && r.Success)
                    {
                        done.Add(new { keep = selection.Keep, trashed = selection.Others });
                        continue;
                    }

                    failed.Add(new { keep = selection.Keep, error = r?.ErrorMessage ?? r?.Error ?? "no result returned" });
                    try
                    {
                        // Don't leave the ad-hoc grouping behind in Immich's duplicate view.
                        await client.DismissDuplicatesAsync([group.DuplicateId], cancellationToken).ConfigureAwait(false);
                    }
                    catch (ImmichApiException)
                    {
                        // best effort
                    }
                }
            }
        }

        List<string> warnings = failed.Count > 0 ? [$"{failed.Count} series could not be applied; see failed."] : [];
        return JsonSerializer.Serialize(McpResponse<object>.Success(
            new
            {
                action = mode,
                applied_series = done.Count,
                applied = done,
                failed
            },
            new McpMeta { ImmichBaseUrl = client.BaseUrl },
            warnings));
    }

    internal sealed record Selection(string Keep, IReadOnlyList<string> Others);

    internal static bool TryParseSelections(string? input, out List<Selection> selections, out string? error)
    {
        selections = [];
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "selections is required, e.g. 'keepId:otherId,otherId;keepId2:otherId3'.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in input.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            if (colon <= 0)
            {
                error = $"Invalid selection '{part}': expected 'keepId:otherId,otherId'.";
                return false;
            }

            var keep = part[..colon].Trim();
            var others = (ParseStringArray(part[(colon + 1)..]) ?? []).ToList();
            if (others.Count == 0)
            {
                error = $"Selection for {keep} lists no other photos.";
                return false;
            }

            foreach (var id in others.Prepend(keep))
            {
                if (!seen.Add(id))
                {
                    error = $"Asset {id} appears more than once in selections.";
                    return false;
                }
            }

            selections.Add(new Selection(keep, others));
        }

        if (selections.Count == 0)
        {
            error = "selections is empty.";
            return false;
        }

        if (selections.Count > MaxSelections)
        {
            error = $"At most {MaxSelections} series per call.";
            return false;
        }

        return true;
    }

    private static string Error(ImmichClient client, string code, string message, object? details = null) =>
        JsonSerializer.Serialize(McpErrorResponse.Create(code, message, details, new McpMeta { ImmichBaseUrl = client.BaseUrl }));

    private static CallToolResult Text(object payload, bool isError = false) => new()
    {
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(payload) }],
        IsError = isError
    };

    private static object Describe(ImmichClient client, RankedAsset ranked)
    {
        var a = ranked.Asset;
        return new
        {
            id = a.Id,
            file_name = a.OriginalFileName,
            taken_at = a.FileCreatedAt,
            dimensions = MediaFacts.FormatDimensions(a),
            file_size = MediaFacts.FileSize(a),
            exposure_time = a.ExifInfo?.ExposureTime,
            iso = a.ExifInfo?.Iso,
            is_favorite = a.IsFavorite,
            score = ranked.Score,
            reasons = ranked.Reasons,
            thumbnail_url = client.GetAssetDownloadInfo(a.Id, a.OriginalFileName).ThumbnailUrl
        };
    }
}
