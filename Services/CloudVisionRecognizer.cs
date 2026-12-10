using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MathSnip.Models;

namespace MathSnip.Services;

public sealed class CloudVisionRecognizer : IFormulaRecognizer
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(45)
    };

    private const string FormulaPrompt =
        "Transcribe the mathematical formula or equation in this image into accurate LaTeX. " +
        "Return ONLY the raw LaTeX expression without surrounding $, $$, \\[, \\], markdown code fences, or any explanation. " +
        "Preserve subscripts, superscripts, fractions, matrices, aligned environments, and \\text{...} accurately.";

    private readonly AppConfig _config;

    public CloudVisionRecognizer(AppConfig config)
    {
        _config = config;
    }

    public string Name => $"{_config.CloudProvider} ({_config.ModelName})";

    public async Task<RecognitionResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string base64 = Convert.ToBase64String(pngBytes);

        string rawText = _config.CloudProvider == CloudProviderPreset.Gemini
            ? await CallGeminiAsync(base64, ct)
            : await CallOpenAiCompatibleAsync(base64, ct);

        sw.Stop();
        string cleaned = LatexCleaner.CleanInnerLatex(rawText);
        if (string.IsNullOrWhiteSpace(cleaned))
            throw new InvalidOperationException("模型返回结果为空，请检查截图是否包含清晰公式或更换模型。");

        return new RecognitionResult(cleaned, Name, sw.ElapsedMilliseconds);
    }

    private async Task<string> CallGeminiAsync(string base64Png, CancellationToken ct)
    {
        string baseUrl = string.IsNullOrWhiteSpace(_config.ApiBaseUrl)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : _config.ApiBaseUrl.TrimEnd('/');
        string model = string.IsNullOrWhiteSpace(_config.ModelName) ? "gemini-2.5-flash" : _config.ModelName.Trim();

        if (string.IsNullOrWhiteSpace(_config.ApiKey))
            throw new InvalidOperationException("请先在「设置」中填写 Gemini API Key（可在 Google AI Studio 免费获取），或切换至本地离线 ONNX 模式。");

        string url = $"{baseUrl}/models/{Uri.EscapeDataString(model)}:generateContent";

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = FormulaPrompt },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = "image/png",
                                data = base64Png
                            }
                        }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0.0,
                maxOutputTokens = 2048
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("x-goog-api-key", _config.ApiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini API 错误 ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");

        var node = JsonNode.Parse(body);
        return node?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>() ?? string.Empty;
    }

    private async Task<string> CallOpenAiCompatibleAsync(string base64Png, CancellationToken ct)
    {
        string baseUrl = ResolveOpenAiBaseUrl(_config);
        string model = string.IsNullOrWhiteSpace(_config.ModelName)
            ? GetDefaultModel(_config.CloudProvider)
            : _config.ModelName.Trim();

        bool isLocalEndpoint = baseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                               baseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(_config.ApiKey) && !isLocalEndpoint)
            throw new InvalidOperationException("请先在「设置」中填写 API Key，或切换至本地离线 ONNX 模式。");

        string endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl.TrimEnd('/')}/chat/completions";

        var payload = new
        {
            model,
            temperature = 0.0,
            max_tokens = 2048,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = FormulaPrompt },
                        new
                        {
                            type = "image_url",
                            image_url = new { url = $"data:image/png;base64,{base64Png}" }
                        }
                    }
                }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        if (!string.IsNullOrWhiteSpace(_config.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"API 错误 ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");

        var node = JsonNode.Parse(body);
        return node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? string.Empty;
    }

    public static string ResolveOpenAiBaseUrl(AppConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.ApiBaseUrl) &&
            cfg.CloudProvider == CloudProviderPreset.OpenAiCompatible)
            return cfg.ApiBaseUrl.TrimEnd('/');

        return cfg.CloudProvider switch
        {
            CloudProviderPreset.SiliconFlow => "https://api.siliconflow.cn/v1",
            CloudProviderPreset.AliyunBailian => "https://dashscope.aliyuncs.com/compatible-mode/v1",
            CloudProviderPreset.Gemini => "https://generativelanguage.googleapis.com/v1beta",
            _ => string.IsNullOrWhiteSpace(cfg.ApiBaseUrl) ? "https://api.openai.com/v1" : cfg.ApiBaseUrl.TrimEnd('/')
        };
    }

    public static string GetDefaultModel(CloudProviderPreset preset) => preset switch
    {
        CloudProviderPreset.Gemini => "gemini-2.5-flash",
        CloudProviderPreset.SiliconFlow => "Qwen/Qwen2.5-VL-72B-Instruct",
        CloudProviderPreset.AliyunBailian => "qwen-vl-plus",
        _ => "gpt-4o-mini"
    };

    private static string ExtractErrorMessage(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            string? msg = node?["error"]?["message"]?.GetValue<string>()
                          ?? node?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(msg))
                return msg;
        }
        catch
        {
            // Fallback to raw snippet
        }
        return body.Length > 260 ? body[..260] + "..." : body;
    }
}
