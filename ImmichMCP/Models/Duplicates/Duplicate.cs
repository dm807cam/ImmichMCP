using System.Text.Json.Serialization;
using ImmichMCP.Models.Assets;

namespace ImmichMCP.Models.Duplicates;

/// <summary>
/// A group of assets that Immich's duplicate detection (CLIP embedding distance) considers
/// visually identical or near-identical.
/// </summary>
public record DuplicateGroup
{
    [JsonPropertyName("duplicateId")]
    public string DuplicateId { get; init; } = string.Empty;

    [JsonPropertyName("assets")]
    public List<Asset> Assets { get; init; } = [];

    /// <summary>
    /// Immich's own keep suggestion (largest file size, then most EXIF fields). Used as a
    /// tie-breaking signal by the MCP ranking, not as the final answer.
    /// </summary>
    [JsonPropertyName("suggestedKeepAssetIds")]
    public List<string>? SuggestedKeepAssetIds { get; init; }
}

/// <summary>
/// Request body for <c>POST /api/duplicates/resolve</c>.
/// </summary>
public record DuplicateResolveRequest
{
    [JsonPropertyName("groups")]
    public List<DuplicateResolveGroup> Groups { get; init; } = [];
}

/// <summary>
/// One group to resolve. Immich requires every asset of the group to appear in exactly one
/// of <see cref="KeepAssetIds"/> or <see cref="TrashAssetIds"/>.
/// </summary>
public record DuplicateResolveGroup
{
    [JsonPropertyName("duplicateId")]
    public string DuplicateId { get; init; } = string.Empty;

    [JsonPropertyName("keepAssetIds")]
    public List<string> KeepAssetIds { get; init; } = [];

    [JsonPropertyName("trashAssetIds")]
    public List<string> TrashAssetIds { get; init; } = [];
}

/// <summary>
/// Per-group result returned by <c>POST /api/duplicates/resolve</c>.
/// </summary>
public record DuplicateResolveResult
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("success")]
    public bool Success { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; init; }
}
