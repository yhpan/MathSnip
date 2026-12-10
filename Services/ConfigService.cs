using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MathSnip.Models;

namespace MathSnip.Services;

public static class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (!File.Exists(PortablePaths.ConfigPath))
                return new AppConfig();

            string json = File.ReadAllText(PortablePaths.ConfigPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
            cfg.ApiKey = Unprotect(cfg.EncryptedApiKey);
            return cfg;
        }
        catch
        {
            return new AppConfig();
        }
    }

    public static void Save(AppConfig config)
    {
        Directory.CreateDirectory(PortablePaths.DataDir);
        config.EncryptedApiKey = Protect(config.ApiKey);
        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(PortablePaths.ConfigPath, json, Encoding.UTF8);
    }

    private static string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        byte[] data = Encoding.UTF8.GetBytes(plainText);
        byte[] encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    private static string Unprotect(string base64Cipher)
    {
        if (string.IsNullOrWhiteSpace(base64Cipher))
            return string.Empty;

        try
        {
            byte[] encrypted = Convert.FromBase64String(base64Cipher);
            byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }
}
