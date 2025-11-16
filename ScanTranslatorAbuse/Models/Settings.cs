using System.Text.Json.Serialization;

namespace ScanTranslatorAbuse.Models;

public class Settings
{
    [JsonPropertyName("threads")]
    public int Threads { get; set; } = 5;

    [JsonPropertyName("isRotateMode")]
    public bool IsRotateMode { get; set; } = false;

    [JsonPropertyName("compressionQuality")]
    public int CompressionQuality { get; set; } = 70;

    [JsonPropertyName("compressionSpeed")]
    public int CompressionSpeed { get; set; } = 6; // 0-6, где 6 - самый быстрый

    [JsonPropertyName("skipCompression")]
    public bool SkipCompression { get; set; } = false;
}
