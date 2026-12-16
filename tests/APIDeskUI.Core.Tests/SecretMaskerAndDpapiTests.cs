using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class SecretMaskerAndDpapiTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-dpapi-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SecretMasker_MasksAllMajorApiKeyAndHeaderPatterns()
    {
        var raw = string.Join(" | ",
            "openai=sk-proj-AbCdEfGhIjKlMnOpQrStUvWx1234",
            "anthropic=sk-ant-api03-1234567890abcdef123456",
            "openrouter=sk-or-v1-1234567890abcdef123456",
            "gemini=AIzaSyA1234567890abcdefghijkLMNOPQRST",
            "groq=gsk_1234567890abcdef1234567890",
            "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig",
            "x-goog-api-key: my-raw-secret-header",
            "{\"api_key\":\"super-secret-json-value\"}");

        var masked = SecretMasker.Mask(raw);

        Assert.DoesNotContain("sk-proj-", masked);
        Assert.DoesNotContain("sk-ant-", masked);
        Assert.DoesNotContain("sk-or-v1-", masked);
        Assert.DoesNotContain("AIzaSyA", masked);
        Assert.DoesNotContain("gsk_1234", masked);
        Assert.DoesNotContain("eyJhbGciOi", masked);
        Assert.DoesNotContain("my-raw-secret-header", masked);
        Assert.DoesNotContain("super-secret-json-value", masked);
        Assert.Contains("[REDACTED]", masked);
    }

    [Fact]
    public void DpapiSecretStore_EncryptsAtRestAndRegistersWithSecretMasker()
    {
        var storage = new PortableStorageService(_tempRoot);
        var store = new DpapiSecretStore(storage);
        var secret = "custom-gateway-token-998877665544";
        var slot = DpapiSecretStore.GetProviderApiKeySlot("p1");

        store.SetSecret(slot, secret);

        // File di disk tidak boleh mengandung plain text secret
        var diskContent = File.ReadAllText(storage.SecretsFilePath);
        Assert.DoesNotContain(secret, diskContent);

        // Harus dapat didekripsi kembali & otomatis teregister di SecretMasker
        Assert.True(store.HasSecret(slot));
        Assert.Equal(secret, store.GetSecret(slot));
        Assert.Equal("Token: [REDACTED]", SecretMasker.Mask($"Token: {secret}"));

        // Hapus secret
        store.RemoveSecret(slot);
        Assert.False(store.HasSecret(slot));
        Assert.Null(store.GetSecret(slot));
    }

    [Fact]
    public void LogService_RedactsSecretsInMemoryAndDailyFile()
    {
        var storage = new PortableStorageService(_tempRoot);
        var logService = new LogService(storage);
        var fakeKey = "sk-proj-VerySecretLogLeakTest1234567890";

        logService.Info("HTTP", $"Sent request with key {fakeKey}");

        var entries = logService.GetEntries();
        Assert.Single(entries);
        Assert.DoesNotContain(fakeKey, entries[0].Message);
        Assert.Contains("[REDACTED]", entries[0].Message);

        var logFiles = Directory.GetFiles(storage.LogsDirectory, "apideskui-*.log");
        Assert.Single(logFiles);
        var fileText = File.ReadAllText(logFiles[0]);
        Assert.DoesNotContain(fakeKey, fileText);
        Assert.Contains("[REDACTED]", fileText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
