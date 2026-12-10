using System.Text.Json.Serialization;

namespace MathSnip.Models;

public enum RecognitionEngineType
{
    CloudApi = 0,
    LocalOnnx = 1
}

public enum CloudProviderPreset
{
    Gemini = 0,
    SiliconFlow = 1,
    AliyunBailian = 2,
    OpenAiCompatible = 3
}

public sealed class AppConfig
{
    public RecognitionEngineType Engine { get; set; } = RecognitionEngineType.CloudApi;
    public CloudProviderPreset CloudProvider { get; set; } = CloudProviderPreset.Gemini;

    /// <summary>
    /// Custom endpoint URL when CloudProvider is OpenAiCompatible (or overridden).
    /// </summary>
    public string ApiBaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";

    public string ModelName { get; set; } = "gemini-2.5-flash";

    /// <summary>
    /// DPAPI-encrypted Base64 string of the API key (never stored in plaintext on disk).
    /// </summary>
    public string EncryptedApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Runtime decrypted key (never serialized to JSON).
    /// </summary>
    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    public string HotkeyModifiers { get; set; } = "Control, Alt";
    public string HotkeyKey { get; set; } = "M";

    public bool HideWindowDuringSnip { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = false;
    public bool AutoCopyFirstFormat { get; set; } = false;
    public int MaxHistoryItems { get; set; } = 30;
    public string LocalModelDir { get; set; } = @"models\rapid_latex_ocr";
}
