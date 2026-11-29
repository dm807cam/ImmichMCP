using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using ImmichMCP.Client;
using ImmichMCP.Models.Assets;
using ImmichMCP.Models.Common;
using ImmichMCP.Models.Search;
using ImmichMCP.Services.Cleanup;
using static ImmichMCP.Utils.ParsingHelpers;

namespace ImmichMCP.Tools;

/// <summary>
/// MCP tools that find media which usually does not belong in a photo library.
/// </summary>
[McpServerToolType]
public static class CleanupTools
{
    internal const int ScanPageSize = 500;
    internal const int MaxScan = 20000;
    private const int ProbeCapPerPattern = 3000;
    private const int ProbePageSize = 1000;
    private const int SemanticResultsPerQuery = 50;

    [McpServerTool(Name = "immich_cleanup_candidates", ReadOnly = true)]
    [Description(
        "Find photos/videos that probably don't belong in the library and suggest them for deletion: " +
        "screenshots, screen recordings, images received via WhatsApp/Telegram/Signal/Facebook, memes, " +
        "photographed receipts/documents, and tiny web images/stickers/GIFs. Combines file-name and folder " +
        "patterns (many languages, e.g. 'Screenshot', 'Bildschirmfoto', 'RPReplay', 'IMG-…-WA…'), metadata " +
        "(no camera EXIF, PNG, exact phone/monitor screen resolutions, phone-screen aspect ratios) and optional " +
        "CLIP smart search. Each candidate has a category, a confidence and the reasons. Favorites and assets " +
        "rated 3★+ are excluded by default. Read-only: review the list, then delete with immich_assets_delete " +
        "(or collect them in an album with immich_albums_create + immich_albums_assets_add for review in Immich).")]
    public static async Task<string> Candidates(
        ImmichClient client,
        [Description("Categories to look for (comma-separated): screenshot, screen_recording, messaging, meme, document, low_quality. Default: all")] string? categories = null,
        [Description("Only consider assets taken after this date (YYYY-MM-DD)")] string? takenAfter = null,
        [Description("Only consider assets taken before this date (YYYY-MM-DD)")] string? takenBefore = null,
        [Description("How many assets to inspect in the broad metadata scan per call (default: 2000, max: 20000, 0 = only file-name and smart-search probes). Continue with startPage from the response.")] int maxScan = 2000,
        [Description("Scan page to start from (pages of 500 assets; use summary.scan_next_page from a previous call)")] int startPage = 1,
        [Description("Use CLIP smart search to find screenshots, memes and documents by content (default: true)")] bool useSmartSearch = true,
        [Description("Minimum confidence to report: high, medium (default) or low")] string? minConfidence = null,
        [Description("Include favorites and assets rated 3 stars or more (default: false)")] bool includeFavorites = false,
        [Description("Maximum number of candidates to return (default: 100, max: 500)")] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var requested = ParseStringArray(categories)?.Select(c => c.ToLowerInvariant()).ToList();
        var unknown = requested?.Where(c => !UnwantedMediaDetector.AllCategories.Contains(c)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            return JsonSerializer.Serialize(McpErrorResponse.Create(
                ErrorCodes.Validation,
                $"Unknown categor{(unknown.Count == 1 ? "y" : "ies")}: {string.Join(", ", unknown)}",
                new { valid_categories = UnwantedMediaDetector.AllCategories },
                new McpMeta { ImmichBaseUrl = client.BaseUrl }));
        }

        var enabled = requested is { Count: > 0 } ? requested.Distinct().ToList() : UnwantedMediaDetector.AllCategories.ToList();
        var threshold = UnwantedMediaDetector.ThresholdFor(minConfidence);
        limit = ClampPageSize(limit, 500);
        maxScan = Math.Clamp(maxScan, 0, MaxScan);
        startPage = Math.Max(1, startPage);
        var after = ParseDate(takenAfter);
        var before = ParseDate(takenBefore);

        var wantsImages = enabled.Any(c => c != UnwantedMediaDetector.ScreenRecording);
        var wantsVideos = enabled.Contains(UnwantedMediaDetector.ScreenRecording) || enabled.Contains(UnwantedMediaDetector.Messaging);
        var scanType = wantsImages && wantsVideos ? null : wantsVideos ? "VIDEO" : "IMAGE";

        var assets = new Dictionary<string, Asset>(StringComparer.Ordinal);
        var semanticHits = new Dictionary<string, List<SemanticHit>>(StringComparer.Ordinal);
        var warnings = new List<string>();

        // 1) Cheap, library-wide file-name and folder probes (server-side substring match).
        var probes = enabled
            .SelectMany(category =>
                (UnwantedMediaDetector.FileNameProbes.TryGetValue(category, out var names) ? names : [])
                .Select(pattern => (Pattern: pattern, IsPath: false))
                .Concat((UnwantedMediaDetector.PathProbes.TryGetValue(category, out var paths) ? paths : [])
                    .Select(pattern => (Pattern: pattern, IsPath: true))))
            .Distinct()
            .ToList();

        var probed = 0;
        foreach (var (pattern, isPath) in probes)
        {
            var fetched = 0;
            for (var page = 1; fetched < ProbeCapPerPattern; page++)
            {
                var result = await client.SearchMetadataAsync(new MetadataSearchRequest
                {
                    OriginalFileName = isPath ? null : pattern,
                    OriginalPath = isPath ? pattern : null,
                    Page = page,
                    Size = ProbePageSize,
                    TakenAfter = after,
                    TakenBefore = before,
                    WithExif = true
                }, cancellationToken).ConfigureAwait(false);

                foreach (var asset in result.Items) assets.TryAdd(asset.Id, asset);
                fetched += result.Items.Count;
                if (string.IsNullOrEmpty(result.NextPage) || result.Items.Count == 0) break;
            }

            if (fetched >= ProbeCapPerPattern)
            {
                warnings.Add($"{(isPath ? "Folder" : "File-name")} probe '{pattern}' hit its cap of {ProbeCapPerPattern}; narrow the date range to see everything.");
            }

            probed += fetched;
        }

        // 2) Broad metadata scan for heuristics that need EXIF/dimensions (e.g. iPhone screenshots
        //    named IMG_1234.PNG). Bounded per call and resumable via startPage.
        var scanned = 0;
        int? scanNextPage = null;
        var scanPage = startPage;
        while (scanned < maxScan)
        {
            var result = await client.SearchMetadataAsync(new MetadataSearchRequest
            {
                Page = scanPage,
                Size = ScanPageSize,
                Type = scanType,
                TakenAfter = after,
                TakenBefore = before,
                WithExif = true
            }, cancellationToken).ConfigureAwait(false);

            foreach (var asset in result.Items) assets.TryAdd(asset.Id, asset);
            scanned += result.Items.Count;

            if (string.IsNullOrEmpty(result.NextPage) || result.Items.Count == 0)
            {
                scanNextPage = null;
                break;
            }

            scanPage++;
            scanNextPage = scanPage;
        }

        // 3) Optional CLIP probes. These only add weak evidence that is combined with metadata.
        var semanticCount = 0;
        var smartSearchAvailable = useSmartSearch;
        foreach (var category in enabled)
        {
            if (!smartSearchAvailable) break;
            if (!UnwantedMediaDetector.SemanticQueries.TryGetValue(category, out var queries)) continue;
            foreach (var query in queries)
            {
                try
                {
                    var result = await client.SearchSmartAsync(new SmartSearchRequest
                    {
                        Query = query,
                        Page = 1,
                        Size = SemanticResultsPerQuery,
                        Type = "IMAGE",
                        TakenAfter = after,
                        TakenBefore = before,
                        WithExif = true
                    }, cancellationToken).ConfigureAwait(false);

                    foreach (var asset in result.Items)
                    {
                        assets.TryAdd(asset.Id, asset);
                        if (!semanticHits.TryGetValue(asset.Id, out var list))
                        {
                            semanticHits[asset.Id] = list = [];
                        }

                        list.Add(new SemanticHit(category, query));
                        semanticCount++;
                    }
                }
                catch (ImmichApiException ex)
                {
                    warnings.Add($"Smart search unavailable ({(int)ex.StatusCode}); continuing with metadata heuristics only.");
                    smartSearchAvailable = false;
                    break;
                }
            }
        }

        // 4) Evaluate everything collected.
        var excludedCurated = 0;
        var candidates = new List<CleanupCandidate>();
        foreach (var asset in assets.Values)
        {
            // Hidden = motion parts of live photos; locked = the user's locked folder.
            if (asset.IsTrashed || asset.Visibility is "hidden" or "locked") continue;

            semanticHits.TryGetValue(asset.Id, out var hits);
            var candidate = UnwantedMediaDetector.Evaluate(asset, enabled, hits);
            if (candidate is null || candidate.Confidence < threshold) continue;

            if (!includeFavorites && (asset.IsFavorite || MediaFacts.Rating(asset) >= 3))
            {
                excludedCurated++;
                continue;
            }

            candidates.Add(candidate);
        }

        var ordered = candidates
            .OrderByDescending(c => c.Confidence)
            .ThenByDescending(c => MediaFacts.TakenAt(c.Asset))
            .ToList();
        var returned = ordered.Take(limit).ToList();

        if (excludedCurated > 0)
        {
            warnings.Add($"{excludedCurated} matching favorite or highly rated asset(s) were excluded; set includeFavorites=true to see them.");
        }

        if (ordered.Count > returned.Count)
        {
            warnings.Add($"Showing {returned.Count} of {ordered.Count} candidates; raise limit or narrow categories/dates to see more.");
        }

        var byCategory = enabled.ToDictionary(
            c => c,
            c =>
            {
                var inCategory = ordered.Where(x => x.Category == c).ToList();
                return new
                {
                    total = inCategory.Count,
                    high = inCategory.Count(x => x.ConfidenceLevel == "high"),
                    medium = inCategory.Count(x => x.ConfidenceLevel == "medium"),
                    low = inCategory.Count(x => x.ConfidenceLevel == "low"),
                    bytes = inCategory.Sum(x => MediaFacts.FileSize(x.Asset) ?? 0)
                };
            });

        var payload = new
        {
            summary = new
            {
                candidates_total = ordered.Count,
                candidates_returned = returned.Count,
                reclaimable_bytes = ordered.Sum(c => MediaFacts.FileSize(c.Asset) ?? 0),
                reclaimable = MediaFacts.FormatBytes(ordered.Sum(c => MediaFacts.FileSize(c.Asset) ?? 0)),
                by_category = byCategory,
                scanned_assets = scanned,
                scan_start_page = startPage,
                scan_next_page = scanNextPage,
                scan_complete = maxScan > 0 && scanNextPage is null,
                file_name_probe_matches = probed,
                smart_search_hits = semanticCount,
                minConfidence = UnwantedMediaDetector.LevelFor(threshold)
            },
            candidates = returned.Select(c =>
            {
                var a = c.Asset;
                return new
                {
                    id = a.Id,
                    file_name = a.OriginalFileName,
                    type = a.Type,
                    category = c.Category,
                    confidence = c.Confidence,
                    confidence_level = c.ConfidenceLevel,
                    reasons = c.Reasons,
                    taken_at = MediaFacts.TakenAt(a),
                    dimensions = MediaFacts.FormatDimensions(a),
                    file_size = MediaFacts.FileSize(a),
                    camera = MediaFacts.Camera(a),
                    thumbnail_url = client.GetAssetDownloadInfo(a.Id, a.OriginalFileName).ThumbnailUrl
                };
            }).ToList(),
            suggested_delete_asset_ids = returned.Select(c => c.Asset.Id).ToList(),
            notes = "Suggestions only; nothing was changed. 'messaging' and 'document' are review suggestions " +
                    "(family photos are often shared through messengers). Delete with immich_assets_delete " +
                    "(moves to trash unless force=true)."
        };

        return JsonSerializer.Serialize(McpResponse<object>.Success(
            payload,
            new McpMeta { Total = ordered.Count, ImmichBaseUrl = client.BaseUrl },
            warnings));
    }
}
