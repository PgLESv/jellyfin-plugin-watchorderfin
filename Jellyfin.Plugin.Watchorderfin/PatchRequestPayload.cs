using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Watchorderfin;

/// <summary>
/// Payload File Transformation passes to the callback.
/// </summary>
public class PatchRequestPayload
{
    /// <summary>
    /// Gets or sets the file contents.
    /// </summary>
    [JsonPropertyName("contents")]
    public string? Contents { get; set; }
}
