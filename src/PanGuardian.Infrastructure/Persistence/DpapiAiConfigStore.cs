using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Infrastructure.Persistence;

public sealed class DpapiAiConfigStore : IAiConfigStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PanGuardian.AiConfig.v2");
    private readonly string _configPath;

    public DpapiAiConfigStore(string? configPath = null)
    {
        _configPath = string.IsNullOrWhiteSpace(configPath)
            ? AppDataPaths.GetAiConfigPath()
            : configPath;
    }

    public string GetStoragePath() => _configPath;

    public AiConfigDto Load()
    {
        if (!File.Exists(_configPath))
        {
            return new AiConfigDto();
        }

        try
        {
            var json = File.ReadAllText(_configPath, Encoding.UTF8);
            var stored = JsonSerializer.Deserialize<StoredAiConfig>(json);
            if (stored is null)
            {
                return new AiConfigDto();
            }

            return new AiConfigDto
            {
                BaseUrl = string.IsNullOrWhiteSpace(stored.BaseUrl) ? "https://api.openai.com/v1" : stored.BaseUrl,
                Model = string.IsNullOrWhiteSpace(stored.Model) ? "gpt-4o-mini" : stored.Model,
                ApiKey = UnprotectSecret(stored.ProtectedApiKey),
                MaskUserPaths = stored.MaskUserPaths
            };
        }
        catch
        {
            return new AiConfigDto();
        }
    }

    public void Save(AiConfigDto config)
    {
        var dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var stored = new StoredAiConfig
        {
            BaseUrl = config.BaseUrl.Trim(),
            Model = config.Model.Trim(),
            ProtectedApiKey = ProtectSecret(config.ApiKey.Trim()),
            MaskUserPaths = config.MaskUserPaths
        };

        var json = JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_configPath, json, Encoding.UTF8);
    }

    private static string ProtectSecret(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        var bytes = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(encrypted);
        }

        return "b64:" + Convert.ToBase64String(bytes);
    }

    private static string UnprotectSecret(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return string.Empty;
        }

        try
        {
            if (stored.StartsWith("dpapi:", StringComparison.Ordinal) && OperatingSystem.IsWindows())
            {
                var raw = Convert.FromBase64String(stored["dpapi:".Length..]);
                var decrypted = ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(decrypted);
            }

            if (stored.StartsWith("b64:", StringComparison.Ordinal))
            {
                var raw = Convert.FromBase64String(stored["b64:".Length..]);
                return Encoding.UTF8.GetString(raw);
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    private sealed class StoredAiConfig
    {
        public string BaseUrl { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string ProtectedApiKey { get; set; } = string.Empty;
        public bool MaskUserPaths { get; set; } = true;
    }
}
