using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services;

// Penyimpanan rahasia lokal menggunakan Windows DPAPI (CurrentUser scope) di data/secrets.dat
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("APIDeskUI::AKZTeam::DPAPI::v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly PortableStorageService _storage;
    private readonly object _syncRoot = new();

    public DpapiSecretStore(PortableStorageService storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        RegisterExistingSecrets();
    }

    public static string GetProviderApiKeySlot(string profileId) => $"provider:{profileId}:api_key";
    public static string GetProviderHeaderSlot(string profileId, string headerId) => $"provider:{profileId}:header:{headerId}";
    public static string GetMcpHeaderSlot(string serverName, string headerName) => $"mcp:{serverName}:header:{headerName}";
    public static string GetMcpEnvSlot(string serverName, string envName) => $"mcp:{serverName}:env:{envName}";

    public string? GetSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        lock (_syncRoot)
        {
            var map = ReadEncryptedMap();
            if (!map.TryGetValue(key, out var protectedBase64) || string.IsNullOrWhiteSpace(protectedBase64))
            {
                return null;
            }

            byte[]? rawBytes = null;
            try
            {
                var protectedBytes = Convert.FromBase64String(protectedBase64);
                rawBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                var plainText = Encoding.UTF8.GetString(rawBytes);
                SecretMasker.RegisterSecret(plainText);
                return plainText;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (rawBytes is not null)
                {
                    CryptographicOperations.ZeroMemory(rawBytes);
                }
            }
        }
    }

    public void SetSecret(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Secret key cannot be empty.", nameof(key));
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            RemoveSecret(key);
            return;
        }

        var trimmed = value.Trim();

        lock (_syncRoot)
        {
            var map = ReadEncryptedMap();
            var rawBytes = Encoding.UTF8.GetBytes(trimmed);
            try
            {
                var protectedBytes = ProtectedData.Protect(rawBytes, Entropy, DataProtectionScope.CurrentUser);
                map[key] = Convert.ToBase64String(protectedBytes);
                WriteEncryptedMap(map);
                SecretMasker.RegisterSecret(trimmed);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rawBytes);
            }
        }
    }

    public void RemoveSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        lock (_syncRoot)
        {
            var existing = GetSecret(key);
            var map = ReadEncryptedMap();
            if (map.Remove(key))
            {
                WriteEncryptedMap(map);
            }

            SecretMasker.UnregisterSecret(existing);
        }
    }

    public bool HasSecret(string key) => !string.IsNullOrWhiteSpace(GetSecret(key));

    private void RegisterExistingSecrets()
    {
        try
        {
            var map = ReadEncryptedMap();
            foreach (var key in map.Keys)
            {
                _ = GetSecret(key);
            }
        }
        catch
        {
            // Abaikan error dekripsi saat startup jika folder data dipindah dari user Windows lain
        }
    }

    private Dictionary<string, string> ReadEncryptedMap()
    {
        _storage.EnsureDirectories();
        if (!File.Exists(_storage.SecretsFilePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            var json = File.ReadAllText(_storage.SecretsFilePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(parsed, StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void WriteEncryptedMap(Dictionary<string, string> map)
    {
        _storage.EnsureDirectories();
        var json = JsonSerializer.Serialize(map, JsonOptions);
        PortableStorageService.WriteTextAtomic(_storage.SecretsFilePath, json);
    }
}
