using ImmichMCP.Models.Assets;

namespace ImmichMCP.Services.Cleanup;

/// <summary>
/// Normalised, null-safe facts about an asset that the duplicate ranker and the unwanted-media
/// detector both reason about.
/// </summary>
internal static class MediaFacts
{
    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dng", ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".orf", ".rw2", ".raf",
        ".pef", ".srw", ".x3f", ".3fr", ".iiq", ".erf", ".kdc", ".mrw", ".raw", ".rwl"
    };

    private static readonly HashSet<string> HighQualityExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".heic", ".heif", ".hif", ".avif", ".jxl", ".tif", ".tiff",
        ".mov", ".mp4", ".m4v", ".hevc"
    };

    private static readonly HashSet<string> LossyWebExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".webp", ".gif", ".bmp", ".3gp", ".webm"
    };

    public static (int? Width, int? Height) Dimensions(Asset asset)
    {
        if (asset.Width is > 0 && asset.Height is > 0)
        {
            return (asset.Width, asset.Height);
        }

        var exif = asset.ExifInfo;
        if (exif?.ExifImageWidth is > 0 && exif.ExifImageHeight is > 0)
        {
            return (exif.ExifImageWidth, exif.ExifImageHeight);
        }

        return (null, null);
    }

    public static long? Pixels(Asset asset)
    {
        var (w, h) = Dimensions(asset);
        return w.HasValue && h.HasValue ? (long)w.Value * h.Value : null;
    }

    /// <summary>Long side divided by short side (orientation-independent), or null.</summary>
    public static double? AspectRatio(Asset asset)
    {
        var (w, h) = Dimensions(asset);
        if (!w.HasValue || !h.HasValue)
        {
            return null;
        }

        var longSide = Math.Max(w.Value, h.Value);
        var shortSide = Math.Min(w.Value, h.Value);
        return shortSide == 0 ? null : (double)longSide / shortSide;
    }

    public static long? FileSize(Asset asset) => asset.ExifInfo?.FileSizeInByte is > 0 ? asset.ExifInfo.FileSizeInByte : null;

    public static string Extension(Asset asset) => Path.GetExtension(asset.OriginalFileName ?? string.Empty);

    public static string MimeType(Asset asset) => asset.OriginalMimeType ?? string.Empty;

    public static bool HasCameraExif(Asset asset) =>
        !string.IsNullOrWhiteSpace(asset.ExifInfo?.Make) || !string.IsNullOrWhiteSpace(asset.ExifInfo?.Model);

    public static bool HasLocation(Asset asset) =>
        asset.ExifInfo?.Latitude is not null && asset.ExifInfo?.Longitude is not null;

    public static bool HasCaptureDate(Asset asset) => asset.ExifInfo?.DateTimeOriginal is not null;

    public static bool IsRaw(Asset asset) => RawExtensions.Contains(Extension(asset));

    public static bool IsHighQualityFormat(Asset asset) => HighQualityExtensions.Contains(Extension(asset));

    public static bool IsLossyWebFormat(Asset asset) => LossyWebExtensions.Contains(Extension(asset));

    public static bool IsPng(Asset asset) =>
        string.Equals(Extension(asset), ".png", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(MimeType(asset), "image/png", StringComparison.OrdinalIgnoreCase);

    public static bool IsImage(Asset asset) => string.Equals(asset.Type, "IMAGE", StringComparison.OrdinalIgnoreCase);

    public static bool IsVideo(Asset asset) => string.Equals(asset.Type, "VIDEO", StringComparison.OrdinalIgnoreCase);

    public static int Rating(Asset asset) => asset.ExifInfo?.Rating ?? 0;

    public static DateTime TakenAt(Asset asset) => asset.ExifInfo?.DateTimeOriginal ?? asset.LocalDateTime;

    public static string? Camera(Asset asset)
    {
        var make = asset.ExifInfo?.Make?.Trim();
        var model = asset.ExifInfo?.Model?.Trim();
        if (string.IsNullOrEmpty(make)) return string.IsNullOrEmpty(model) ? null : model;
        if (string.IsNullOrEmpty(model)) return make;
        return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
    }

    public static string FormatDimensions(Asset asset)
    {
        var (w, h) = Dimensions(asset);
        return w.HasValue && h.HasValue ? $"{w}x{h}" : "unknown size";
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
