using ImmichMCP.Models.Assets;

namespace ImmichMCP.Tests.Fixtures;

/// <summary>
/// Builders for assets with precise metadata, used by the duplicate and cleanup tests.
/// </summary>
public static class CleanupFixtures
{
    public static Asset Photo(
        string id,
        string fileName,
        int width,
        int height,
        long fileSize,
        string? make = "Apple",
        string? model = "iPhone 15 Pro",
        bool withDate = true,
        bool withGps = false,
        bool isFavorite = false,
        int? rating = null,
        string type = "IMAGE",
        string? mimeType = null,
        string? path = null,
        string? livePhotoVideoId = null,
        bool isEdited = false)
    {
        return new Asset
        {
            Id = id,
            Type = type,
            OriginalFileName = fileName,
            OriginalPath = path ?? $"/upload/library/{fileName}",
            OriginalMimeType = mimeType ?? (type == "VIDEO" ? "video/mp4" : "image/jpeg"),
            FileCreatedAt = new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            LocalDateTime = new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2024, 6, 2, 12, 0, 0, DateTimeKind.Utc),
            IsFavorite = isFavorite,
            IsEdited = isEdited,
            LivePhotoVideoId = livePhotoVideoId,
            Width = width,
            Height = height,
            Checksum = id,
            ExifInfo = new ExifInfo
            {
                Make = make,
                Model = model,
                ExifImageWidth = width,
                ExifImageHeight = height,
                FileSizeInByte = fileSize,
                DateTimeOriginal = withDate ? new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc) : null,
                Latitude = withGps ? 52.52 : null,
                Longitude = withGps ? 13.40 : null,
                Rating = rating
            }
        };
    }

    /// <summary>An asset as produced by a phone's screenshot function: PNG, no camera EXIF.</summary>
    public static Asset Screen(string id, string fileName, int width, int height, string? path = null) =>
        Photo(id, fileName, width, height, 900_000, make: null, model: null, withDate: false,
            mimeType: "image/png", path: path);

    public static object SearchResponse(IEnumerable<Asset> items, string? nextPage = null)
    {
        var list = items.ToList();
        return new { assets = new { total = list.Count, count = list.Count, items = list, nextPage } };
    }
}
