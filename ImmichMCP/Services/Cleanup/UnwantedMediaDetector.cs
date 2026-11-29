using System.Text.RegularExpressions;
using ImmichMCP.Models.Assets;

namespace ImmichMCP.Services.Cleanup;

/// <summary>A CLIP (smart search) hit that suggests an asset belongs to a cleanup category.</summary>
public sealed record SemanticHit(string Category, string Query);

/// <summary>An asset that probably does not belong in a photo library, with the evidence.</summary>
public sealed record CleanupCandidate(
    Asset Asset,
    string Category,
    double Confidence,
    string ConfidenceLevel,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Heuristic detector for media that usually clutters a photo library: screenshots, screen
/// recordings, images forwarded through messengers, memes, photographed documents/receipts and
/// tiny web images/stickers.
///
/// Each category collects independent signals with a weight in [0, 1] and combines them with a
/// noisy-OR (1 - Π(1 - wᵢ)), so two weak signals add up but never exceed certainty. Signals that
/// only look at shape or content (dimensions, CLIP similarity) are suppressed when the asset carries
/// camera EXIF, because real camera photos are almost never screenshots.
/// </summary>
public static class UnwantedMediaDetector
{
    public const string Screenshot = "screenshot";
    public const string ScreenRecording = "screen_recording";
    public const string Messaging = "messaging";
    public const string Meme = "meme";
    public const string Document = "document";
    public const string LowQuality = "low_quality";

    public static readonly IReadOnlyList<string> AllCategories =
        [Screenshot, ScreenRecording, Messaging, Meme, Document, LowQuality];

    public const double HighThreshold = 0.85;
    public const double MediumThreshold = 0.6;
    public const double LowThreshold = 0.3;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // Screenshot file names across OSes and common UI languages.
    private static readonly Regex ScreenshotName = new(
        @"screenshot|screen[ _-]?shot|bildschirmfoto|capture d.?[ée]cran|captura de pantalla|" +
        @"schermafbeelding|sk[äa]rmavbild|sk[æa]rmbillede|skjermbilde|n[äa]ytt[öo]kuva|zrzut ekranu|" +
        @"sn[íi]mek obrazovky|istantanea|schermata|снимок экрана|スクリーンショット|截屏|屏幕截图|스크린샷",
        Options);

    private static readonly Regex ScreenshotPath = new(@"[/\\](screenshots?|bildschirmfotos?|screen ?shots?)[/\\]", Options);

    private static readonly Regex ScreenRecordingName = new(
        @"rpreplay|screen[ _-]?recording|screenrecord|screen[ _-]?capture|bildschirmaufnahme|" +
        @"enregistrement de l.?[ée]cran|grabaci[óo]n de pantalla|schermopname|" +
        @"^(screen|record)[_-]\d{8}|^screen-\d{4}-\d{2}-\d{2}",
        Options);

    private static readonly Regex ScreenRecordingPath = new(@"[/\\](screen ?recordings?|screenrecorder|screenrecords?)[/\\]", Options);

    // WhatsApp, Telegram, Signal, Facebook/Messenger, Snapchat, Instagram, generic "received".
    private static readonly Regex MessengerName = new(
        @"^(IMG|VID|AUD|PTT|STK|DOC)-\d{8}-WA\d+|whatsapp (image|video)|^photo_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}|" +
        @"^video_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}|^signal-\d{4}-\d{2}-\d{2}|^FB_IMG_|^received_|" +
        @"^Snapchat-\d+|^Messenger_creation|^\d{6,}_\d{6,}_\d{6,}_n\.|telegram",
        Options);

    private static readonly Regex MessengerPath = new(
        @"[/\\](whatsapp|whatsapp images|whatsapp video|telegram|telegram images|signal|messenger|snapchat|instagram)[/\\]",
        Options);

    private static readonly Regex DownloadPath = new(@"[/\\](downloads?|download images)[/\\]", Options);

    private static readonly Regex DocumentName = new(
        @"(?<![a-z])(scan|scanned|receipt|invoice|beleg|quittung|rechnung|kassenbon|dokument|document|formular|vertrag)(?![a-z])|^cam[ _]?scanner",
        Options);

    // Native screen resolutions of common phones, tablets and monitors (orientation-independent).
    private static readonly HashSet<(int, int)> ScreenResolutions = BuildScreenResolutions();

    /// <summary>
    /// CLIP prompts used with Immich smart search to surface content-based candidates.
    /// They only ever contribute weak evidence; the detector combines them with metadata.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> SemanticQueries = new Dictionary<string, string[]>
    {
        [Screenshot] = ["a screenshot of a phone screen", "a screenshot of a computer screen with text"],
        [Meme] = ["an internet meme with a text caption"],
        [Document] = ["a photo of a paper receipt", "a photo of a printed document page", "a photo of a whiteboard"],
    };

    /// <summary>
    /// Server-side file-name substrings (Immich originalFileName ILIKE) that cheaply pull likely
    /// candidates from the whole library, independent of the scan window.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> FileNameProbes = new Dictionary<string, string[]>
    {
        [Screenshot] = ["screenshot", "screen shot", "bildschirmfoto", "capture d", "captura de pantalla", "schermafbeelding", "skärmavbild"],
        [ScreenRecording] = ["rpreplay", "screenrecord", "screen recording", "screen_recording", "bildschirmaufnahme"],
        [Messaging] = ["-WA", "whatsapp", "FB_IMG", "received_", "signal-", "telegram", "snapchat"],
    };

    /// <summary>
    /// Server-side folder substrings (Immich originalPath ILIKE). Most useful for external
    /// libraries, where the original device/folder structure is preserved.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PathProbes = new Dictionary<string, string[]>
    {
        [Screenshot] = ["/screenshots/", "/bildschirmfotos/"],
        [ScreenRecording] = ["/screenrecord", "/screen recordings/"],
        [Messaging] = ["/whatsapp", "/telegram"],
    };

    public static bool IsMessengerFileName(string? fileName) =>
        !string.IsNullOrEmpty(fileName) && MessengerName.IsMatch(fileName);

    public static string LevelFor(double confidence) => confidence switch
    {
        >= HighThreshold => "high",
        >= MediumThreshold => "medium",
        _ => "low"
    };

    public static double ThresholdFor(string? level) => level?.Trim().ToLowerInvariant() switch
    {
        "high" => HighThreshold,
        "low" => LowThreshold,
        _ => MediumThreshold
    };

    /// <summary>
    /// Evaluates one asset. Returns the most likely cleanup category, or null when no category
    /// reaches <see cref="LowThreshold"/>.
    /// </summary>
    public static CleanupCandidate? Evaluate(
        Asset asset,
        IReadOnlyCollection<string>? enabledCategories = null,
        IReadOnlyCollection<SemanticHit>? semanticHits = null)
    {
        var enabled = enabledCategories is { Count: > 0 }
            ? new HashSet<string>(enabledCategories, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(AllCategories, StringComparer.OrdinalIgnoreCase);
        semanticHits ??= [];

        var fileName = asset.OriginalFileName ?? string.Empty;
        var path = asset.OriginalPath ?? string.Empty;
        var hasCamera = MediaFacts.HasCameraExif(asset);
        var isImage = MediaFacts.IsImage(asset);
        var isVideo = MediaFacts.IsVideo(asset);
        var (width, height) = MediaFacts.Dimensions(asset);
        var aspect = MediaFacts.AspectRatio(asset);
        var isScreenSized = width.HasValue && height.HasValue &&
                            ScreenResolutions.Contains((Math.Max(width.Value, height.Value), Math.Min(width.Value, height.Value)));

        var scored = new List<(string Category, double Confidence, List<string> Reasons)>();

        void Consider(string category, Action<Signals> collect)
        {
            if (!enabled.Contains(category)) return;
            var signals = new Signals();
            collect(signals);
            if (signals.Reasons.Count == 0) return;
            scored.Add((category, signals.Combined, signals.Reasons));
        }

        IEnumerable<SemanticHit> HitsFor(string category) =>
            semanticHits.Where(h => string.Equals(h.Category, category, StringComparison.OrdinalIgnoreCase));

        Consider(Screenshot, s =>
        {
            if (!isImage) return;
            if (ScreenshotName.IsMatch(fileName)) s.Add(0.92, "file name says it is a screenshot");
            if (ScreenshotPath.IsMatch(path)) s.Add(0.9, "stored in a Screenshots folder");

            if (hasCamera)
            {
                // Real camera photos are practically never screenshots: ignore shape/content hints.
                if (s.Reasons.Count > 0) s.Add(0, $"note: has camera EXIF ({MediaFacts.Camera(asset)})");
                return;
            }

            if (MediaFacts.IsPng(asset)) s.Add(0.45, "PNG without camera metadata");
            if (isScreenSized) s.Add(0.6, $"exact device screen resolution ({MediaFacts.FormatDimensions(asset)})");
            else if (aspect is >= 1.9 and <= 2.4) s.Add(0.45, $"tall phone-screen aspect ratio ({aspect:0.00}:1), not a camera format");
            foreach (var hit in HitsFor(Screenshot)) s.Add(0.35, $"looks like a screenshot (smart search: \"{hit.Query}\")");
        });

        Consider(ScreenRecording, s =>
        {
            if (!isVideo) return;
            if (ScreenRecordingName.IsMatch(fileName)) s.Add(0.92, "file name says it is a screen recording");
            if (ScreenRecordingPath.IsMatch(path)) s.Add(0.88, "stored in a screen recordings folder");
            if (hasCamera) return;
            if (isScreenSized) s.Add(0.5, $"video at an exact device screen resolution ({MediaFacts.FormatDimensions(asset)}) without camera metadata");
        });

        Consider(Messaging, s =>
        {
            // Capped below "high": family photos are often shared through messengers, so these
            // are review suggestions rather than confident deletions.
            if (IsMessengerFileName(fileName)) s.Add(0.6, "received through a messenger app (WhatsApp/Telegram/Signal/Facebook…)");
            if (MessengerPath.IsMatch(path)) s.Add(0.55, "stored in a messenger media folder");
            if (s.Reasons.Count > 0 && !hasCamera && !MediaFacts.HasCaptureDate(asset))
                s.Add(0.3, "metadata was stripped (forwarded copy)");
            s.Cap = 0.8;
        });

        Consider(Meme, s =>
        {
            if (!isImage || hasCamera) return;

            foreach (var hit in HitsFor(Meme)) s.Add(0.45, $"looks like a meme (smart search: \"{hit.Query}\")");
            if (s.Reasons.Count == 0) return;
            if (IsMessengerFileName(fileName) || MessengerPath.IsMatch(path)) s.Add(0.4, "arrived through a messenger");
            if (DownloadPath.IsMatch(path)) s.Add(0.35, "stored in a downloads folder");
            if (!MediaFacts.HasCaptureDate(asset)) s.Add(0.25, "no capture date in metadata");
        });

        Consider(Document, s =>
        {
            if (!isImage) return;
            if (DocumentName.IsMatch(Path.GetFileNameWithoutExtension(fileName))) s.Add(0.55, "file name suggests a scan/receipt/document");
            foreach (var hit in HitsFor(Document)) s.Add(0.4, $"looks like a document (smart search: \"{hit.Query}\")");
            // Documents are usually photographed with a real camera, so camera EXIF does not
            // suppress this category. Keep it a review suggestion.
            s.Cap = 0.8;
        });

        Consider(LowQuality, s =>
        {
            if (!isImage) return;
            if (hasCamera) return;
            var longest = width.HasValue && height.HasValue ? Math.Max(width.Value, height.Value) : (int?)null;
            if (longest is > 0 and < 640) s.Add(0.55, $"tiny image ({MediaFacts.FormatDimensions(asset)}), likely a thumbnail, sticker or icon");
            var ext = MediaFacts.Extension(asset).ToLowerInvariant();
            if (ext == ".gif") s.Add(0.5, "GIF (usually an animation/sticker from the web)");
            else if (ext == ".webp") s.Add(0.4, "WebP without camera metadata (usually saved from the web or a sticker)");
            if (s.Reasons.Count > 0 && DownloadPath.IsMatch(path)) s.Add(0.35, "stored in a downloads folder");
        });

        if (scored.Count == 0)
        {
            return null;
        }

        var best = scored.OrderByDescending(s => s.Confidence).First();
        if (best.Confidence < LowThreshold)
        {
            return null;
        }

        var reasons = best.Reasons;
        if (asset.IsFavorite) reasons.Add("note: marked as favorite");
        if (MediaFacts.Rating(asset) > 0) reasons.Add($"note: rated {MediaFacts.Rating(asset)}★");
        if (asset.People?.Any(p => !string.IsNullOrWhiteSpace(p.Name)) == true) reasons.Add("note: contains recognised people");

        var confidence = Math.Round(best.Confidence, 2);
        return new CleanupCandidate(asset, best.Category, confidence, LevelFor(confidence), reasons);
    }

    private sealed class Signals
    {
        private double _remaining = 1.0;

        public List<string> Reasons { get; } = [];

        public double Cap { get; set; } = 0.99;

        public void Add(double weight, string reason)
        {
            _remaining *= 1 - Math.Clamp(weight, 0, 0.99);
            Reasons.Add(reason);
        }

        public double Combined => Reasons.Count == 0 ? 0 : Math.Min(Cap, 1 - _remaining);
    }

    private static HashSet<(int, int)> BuildScreenResolutions()
    {
        (int, int)[] list =
        [
            // iPhone
            (1334, 750), (1920, 1080), (2208, 1242), (2436, 1125), (1792, 828), (2688, 1242),
            (2340, 1080), (2532, 1170), (2778, 1284), (2556, 1179), (2796, 1290), (2622, 1206), (2868, 1320),
            (1136, 640), (960, 640),
            // Android phones
            (1600, 720), (1520, 720), (2160, 1080), (2220, 1080), (2280, 1080), (2310, 1080), (2400, 1080),
            (2408, 1080), (2412, 1080), (2460, 1080), (2640, 1080), (2800, 1260), (2856, 1280), (2960, 1440),
            (3040, 1440), (3088, 1440), (3120, 1440), (3200, 1440), (3168, 1440), (2992, 1344), (2424, 1080),
            // iPad / Android tablets
            (2048, 1536), (2224, 1668), (2388, 1668), (2732, 2048), (2360, 1640), (2266, 1488), (2160, 1620),
            (2420, 1668), (2752, 2064), (2560, 1600), (2000, 1200), (1920, 1200),
            // Monitors / laptops
            (1366, 768), (1280, 800), (1440, 900), (1536, 864), (1600, 900), (1680, 1050), (2560, 1440),
            (2880, 1800), (3024, 1964), (3456, 2234), (2940, 1912), (3420, 2224), (3840, 2160), (5120, 2880),
            (3440, 1440), (2256, 1504), (2736, 1824), (2880, 1920), (1280, 720)
        ];

        return [.. list];
    }
}
