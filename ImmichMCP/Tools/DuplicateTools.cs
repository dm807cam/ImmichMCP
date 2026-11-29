using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using ImmichMCP.Client;
using ImmichMCP.Models.Assets;
using ImmichMCP.Models.Common;
using ImmichMCP.Models.Duplicates;
using ImmichMCP.Services.Cleanup;
using static ImmichMCP.Utils.ParsingHelpers;

namespace ImmichMCP.Tools;

/// <summary>
/// MCP tools for reviewing and resolving duplicate photos/videos detected by Immich.
/// </summary>
[McpServerToolType]
public static class DuplicateTools
{
    private const int ResolveBatchSize = 50;

    [McpServerTool(Name = "immich_duplicates_list", ReadOnly = true)]
    [Description(
        "List duplicate groups found by Immich's duplicate detection and recommend which copy to KEEP " +
        "(the best one) and which to DELETE. Each asset is scored on resolution, file size, format (RAW > " +
        "JPEG/HEIC > WebP/GIF), metadata (capture date, camera, GPS), favorite/rating/edits, and file-name " +
        "hints (copies like 'IMG_1 (1).jpg', WhatsApp re-compressions). Every group gets a confidence " +
        "(high/medium/low) and warnings when the call is close. Read-only: nothing is deleted. Pass the " +
        "page_duplicate_ids as duplicateIds to immich_duplicates_resolve to apply the suggestions.")]
    public static async Task<string> List(
        ImmichClient client,
        [Description("Page number (default: 1)")] int page = 1,
        [Description("Groups per page (default: 20, max: 100)")] int size = 20,
        [Description("Sort groups by: savings (most reclaimable bytes first, default), date (newest first), or count (largest groups first)")] string? sortBy = null,
        [Description("Only include groups with these confidences (comma-separated: high,medium,low). Default: all")] string? confidence = null,
        CancellationToken cancellationToken = default)
    {
        size = ClampPageSize(size, 100);
        page = Math.Max(1, page);

        var groups = await client.GetDuplicatesAsync(cancellationToken).ConfigureAwait(false);
        var recommendations = groups
            .Where(g => g.Assets.Count > 1)
            .Select(DuplicateRanker.Recommend)
            .ToList();

        var confidenceFilter = ParseStringArray(confidence)?
            .Select(c => c.ToLowerInvariant())
            .ToHashSet();
        if (confidenceFilter is { Count: > 0 })
        {
            recommendations = recommendations.Where(r => confidenceFilter.Contains(r.Confidence)).ToList();
        }

        IEnumerable<DuplicateRecommendation> sorted = (sortBy ?? "savings").Trim().ToLowerInvariant() switch
        {
            "date" => recommendations.OrderByDescending(r => MediaFacts.TakenAt(r.Keep.Asset)),
            "count" => recommendations.OrderByDescending(r => r.Trash.Count + 1).ThenByDescending(r => r.ReclaimableBytes),
            _ => recommendations.OrderByDescending(r => r.ReclaimableBytes)
        };

        var pageItems = sorted.Skip((page - 1) * size).Take(size).ToList();
        var totalReclaimable = recommendations.Sum(r => r.ReclaimableBytes);

        var result = new
        {
            summary = new
            {
                total_groups = recommendations.Count,
                total_assets_suggested_for_deletion = recommendations.Sum(r => r.Trash.Count),
                total_reclaimable_bytes = totalReclaimable,
                total_reclaimable = MediaFacts.FormatBytes(totalReclaimable),
                by_confidence = new
                {
                    high = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceHigh),
                    medium = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceMedium),
                    low = recommendations.Count(r => r.Confidence == DuplicateRanker.ConfidenceLow)
                }
            },
            groups = pageItems.Select(r => new
            {
                duplicate_id = r.DuplicateId,
                confidence = r.Confidence,
                keep = Describe(client, r.Keep),
                delete = r.Trash.Select(t => Describe(client, t)).ToList(),
                reclaimable_bytes = r.ReclaimableBytes,
                warnings = r.Warnings
            }).ToList(),
            page_duplicate_ids = pageItems.Select(r => r.DuplicateId).ToList(),
            page_delete_asset_ids = pageItems.SelectMany(r => r.Trash.Select(t => t.Asset.Id)).ToList(),
            notes = "Keeping exactly one asset per group lets Immich merge albums, tags, favorite, rating, " +
                    "description and location from the deleted copies into the keeper. Deleted copies go to the " +
                    "trash (or are removed permanently if trash is disabled on the server)."
        };

        var hasMore = page * size < recommendations.Count;
        return JsonSerializer.Serialize(McpResponse<object>.Success(
            result,
            new McpMeta
            {
                Page = page,
                PageSize = size,
                Total = recommendations.Count,
                Next = hasMore ? (page + 1).ToString() : null,
                ImmichBaseUrl = client.BaseUrl
            }));
    }

    [McpServerTool(Name = "immich_duplicates_resolve", Destructive = true)]
    [Description(
        "Resolve duplicate groups: keep the best copy and move the other copies to the trash, using the " +
        "recommendations from immich_duplicates_list (or your own keep choices). Immich merges albums, tags, " +
        "favorite, rating, description and location into the kept asset. Low-confidence groups are skipped " +
        "unless includeLowConfidence=true or you pick the keeper with keepAssetIds. Returns a preview " +
        "unless confirm=true.")]
    public static async Task<string> Resolve(
        ImmichClient client,
        [Description("Duplicate group IDs to resolve (comma-separated). Required unless all=true.")] string? duplicateIds = null,
        [Description("Resolve every duplicate group (default: false)")] bool all = false,
        [Description("Optional asset IDs to keep (comma-separated). In any group containing one of these, exactly these are kept and the rest trashed, overriding the recommendation.")] string? keepAssetIds = null,
        [Description("Also resolve groups whose recommendation has low confidence (default: false)")] bool includeLowConfidence = false,
        [Description("Must be true to actually trash the duplicates; otherwise a preview is returned")] bool confirm = false,
        CancellationToken cancellationToken = default)
    {
        var requestedIds = ParseStringArray(duplicateIds) ?? [];
        if (!all && requestedIds.Length == 0)
        {
            return JsonSerializer.Serialize(McpErrorResponse.Create(
                ErrorCodes.Validation,
                "Provide duplicateIds (from immich_duplicates_list) or set all=true.",
                meta: new McpMeta { ImmichBaseUrl = client.BaseUrl }));
        }

        var manualKeep = new HashSet<string>(ParseStringArray(keepAssetIds) ?? [], StringComparer.Ordinal);

        var groups = await client.GetDuplicatesAsync(cancellationToken).ConfigureAwait(false);
        var byId = groups.Where(g => g.Assets.Count > 1).ToDictionary(g => g.DuplicateId, StringComparer.OrdinalIgnoreCase);

        List<string> notFound = all ? [] : requestedIds.Where(id => !byId.ContainsKey(id)).ToList();
        var selected = all
            ? byId.Values.ToList()
            : requestedIds.Where(byId.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).Select(id => byId[id]).ToList();

        var plan = new List<(DuplicateResolveGroup Group, object Preview, long Bytes)>();
        var skipped = new List<object>();

        foreach (var group in selected)
        {
            var recommendation = DuplicateRanker.Recommend(group);
            var manualInGroup = group.Assets.Where(a => manualKeep.Contains(a.Id)).ToList();

            List<Asset> keep;
            List<Asset> trash;
            string basis;
            if (manualInGroup.Count > 0)
            {
                keep = manualInGroup;
                trash = group.Assets.Where(a => !manualKeep.Contains(a.Id)).ToList();
                basis = "manual";
            }
            else if (recommendation.Confidence == DuplicateRanker.ConfidenceLow && !includeLowConfidence)
            {
                skipped.Add(new
                {
                    duplicate_id = group.DuplicateId,
                    reason = "low confidence recommendation; pass keepAssetIds or includeLowConfidence=true",
                    warnings = recommendation.Warnings
                });
                continue;
            }
            else
            {
                keep = [recommendation.Keep.Asset];
                trash = recommendation.Trash.Select(t => t.Asset).ToList();
                basis = recommendation.Confidence;
            }

            var bytes = trash.Sum(a => MediaFacts.FileSize(a) ?? 0);
            plan.Add((
                new DuplicateResolveGroup
                {
                    DuplicateId = group.DuplicateId,
                    KeepAssetIds = keep.Select(a => a.Id).ToList(),
                    TrashAssetIds = trash.Select(a => a.Id).ToList()
                },
                new
                {
                    duplicate_id = group.DuplicateId,
                    basis,
                    keep = keep.Select(a => new { id = a.Id, file_name = a.OriginalFileName, dimensions = MediaFacts.FormatDimensions(a) }).ToList(),
                    trash = trash.Select(a => new { id = a.Id, file_name = a.OriginalFileName, dimensions = MediaFacts.FormatDimensions(a) }).ToList(),
                    reclaimable_bytes = bytes,
                    warnings = manualInGroup.Count > 0 ? Array.Empty<string>() : recommendation.Warnings
                },
                bytes));
        }

        var totalBytes = plan.Sum(p => p.Bytes);
        var totalTrash = plan.Sum(p => p.Group.TrashAssetIds.Count);

        if (!confirm)
        {
            return JsonSerializer.Serialize(McpErrorResponse.Create(
                ErrorCodes.ConfirmationRequired,
                $"Resolving requires confirm=true. Preview: {plan.Count} group(s), {totalTrash} asset(s) would be moved to trash ({MediaFacts.FormatBytes(totalBytes)}).",
                new
                {
                    group_count = plan.Count,
                    trash_asset_count = totalTrash,
                    reclaimable_bytes = totalBytes,
                    preview = plan.Take(25).Select(p => p.Preview).ToList(),
                    preview_truncated = plan.Count > 25,
                    skipped,
                    not_found = notFound
                },
                new McpMeta { ImmichBaseUrl = client.BaseUrl }));
        }

        if (plan.Count == 0)
        {
            return JsonSerializer.Serialize(McpErrorResponse.Create(
                ErrorCodes.Validation,
                "Nothing to resolve: no selected group passed the filters.",
                new { skipped, not_found = notFound },
                new McpMeta { ImmichBaseUrl = client.BaseUrl }));
        }

        var results = new List<DuplicateResolveResult>();
        foreach (var batch in plan.Select(p => p.Group).Chunk(ResolveBatchSize))
        {
            var batchResults = await client.ResolveDuplicatesAsync(
                new DuplicateResolveRequest { Groups = batch.ToList() },
                cancellationToken).ConfigureAwait(false);
            results.AddRange(batchResults);
        }

        var failed = results.Where(r => !r.Success).ToList();
        var succeededIds = results.Where(r => r.Success).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var trashedIds = plan.Where(p => succeededIds.Contains(p.Group.DuplicateId)).SelectMany(p => p.Group.TrashAssetIds).ToList();

        var warnings = new List<string>();
        if (failed.Count > 0) warnings.Add($"{failed.Count} group(s) could not be resolved; see failed.");
        if (skipped.Count > 0) warnings.Add($"{skipped.Count} low-confidence group(s) were skipped.");

        return JsonSerializer.Serialize(McpResponse<object>.Success(
            new
            {
                resolved_groups = succeededIds.Count,
                trashed_asset_count = trashedIds.Count,
                trashed_asset_ids = trashedIds,
                reclaimed_bytes = plan.Where(p => succeededIds.Contains(p.Group.DuplicateId)).Sum(p => p.Bytes),
                failed = failed.Select(f => new { duplicate_id = f.Id, error = f.Error, message = f.ErrorMessage }).ToList(),
                skipped,
                not_found = notFound
            },
            new McpMeta { ImmichBaseUrl = client.BaseUrl },
            warnings));
    }

    [McpServerTool(Name = "immich_duplicates_dismiss")]
    [Description("Mark duplicate groups as 'not duplicates'. Removes the grouping only; no asset is deleted or changed.")]
    public static async Task<string> Dismiss(
        ImmichClient client,
        [Description("Duplicate group IDs to dismiss (comma-separated)")] string duplicateIds,
        CancellationToken cancellationToken = default)
    {
        if (RequireIds(duplicateIds, client.BaseUrl, "duplicate group IDs", out var ids) is { } idsError)
        {
            return idsError;
        }

        await client.DismissDuplicatesAsync(ids, cancellationToken).ConfigureAwait(false);

        return JsonSerializer.Serialize(McpResponse<object>.Success(
            new { dismissed = true, duplicate_ids = ids },
            new McpMeta { ImmichBaseUrl = client.BaseUrl }));
    }

    private static object Describe(ImmichClient client, RankedAsset ranked)
    {
        var a = ranked.Asset;
        var (w, h) = MediaFacts.Dimensions(a);
        return new
        {
            id = a.Id,
            file_name = a.OriginalFileName,
            type = a.Type,
            taken_at = MediaFacts.TakenAt(a),
            width = w,
            height = h,
            file_size = MediaFacts.FileSize(a),
            camera = MediaFacts.Camera(a),
            has_location = MediaFacts.HasLocation(a),
            is_favorite = a.IsFavorite,
            score = ranked.Score,
            reasons = ranked.Reasons,
            thumbnail_url = client.GetAssetDownloadInfo(a.Id, a.OriginalFileName).ThumbnailUrl
        };
    }
}
