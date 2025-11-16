using System.Text.Json.Serialization;

namespace ScanTranslatorAbuse.Models;

public class Translation
{
    [JsonPropertyName("originalText")]
    public string OriginalText { get; set; } = "";

    [JsonPropertyName("translatedText")]
    public string TranslatedText { get; set; } = "";
}

public class TranslationResponse
{
    [JsonPropertyName("credits")]
    public int Credits { get; set; }

    [JsonPropertyName("plan")]
    public string Plan { get; set; } = "";

    [JsonPropertyName("statusCode")]
    public int? StatusCode { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("translations")]
    public Translation[]? Translations { get; set; }

    public bool IsSuccessful()
    {
        // Успех если нет ошибки (StatusCode) и есть поле translations (даже пустое)
        // Пустой массив translations означает что на изображении нет текста - это нормально
        return StatusCode == null && Translations != null;
    }
}
