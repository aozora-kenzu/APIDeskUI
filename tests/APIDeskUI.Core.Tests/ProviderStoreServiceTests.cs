using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class ProviderStoreServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-prov-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void UpsertProfile_StoresSecretsInDpapiAndStripsSecretHeadersFromJson()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);

        var profile = store.CreateFromTemplate("template-openrouter");
        profile.CustomHeaders.Add(new CustomHeaderItem
        {
            Name = "X-Internal-Secret",
            Value = "cf-secret-header-value-12345",
            IsSecret = true
        });

        store.UpsertProfile(profile, "sk-or-v1-mysecretkey9876543210", updateApiKey: true);

        // Pastikan providers.json tidak menyimpan API key atau secret header
        var rawJson = File.ReadAllText(storage.ProvidersFilePath);
        Assert.DoesNotContain("sk-or-v1-mysecretkey9876543210", rawJson);
        Assert.DoesNotContain("cf-secret-header-value-12345", rawJson);
        Assert.Contains("HTTP-Referer", rawJson);

        // Resolve harus mengembalikan API key & seluruh headers termasuk yang secret
        Assert.Equal("sk-or-v1-mysecretkey9876543210", store.GetApiKey(profile.Id));
        var loaded = Assert.Single(store.LoadProfiles());
        var resolvedHeaders = store.ResolveHeaders(loaded);
        Assert.Equal("https://botsec.dev", resolvedHeaders["HTTP-Referer"]);
        Assert.Equal("cf-secret-header-value-12345", resolvedHeaders["X-Internal-Secret"]);
    }

    [Fact]
    public void DuplicateAndDeleteProfile_ClonesAndCleansUpSecrets()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);

        var original = store.CreateFromTemplate("template-anthropic");
        store.UpsertProfile(original, "sk-ant-original-1234567890abcdef", updateApiKey: true);

        var copy = store.DuplicateProfile(original.Id);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Contains("(Copy)", copy.Name);
        Assert.Equal("sk-ant-original-1234567890abcdef", store.GetApiKey(copy.Id));

        store.DeleteProfile(original.Id);
        Assert.False(store.HasApiKey(original.Id));
        Assert.True(store.HasApiKey(copy.Id));
        Assert.Single(store.LoadProfiles());
    }

    [Fact]
    public void MergeDiscoveredModels_PreservesManualModelsAndExistingPricing()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);

        var profile = store.CreateFromTemplate("template-deepseek");
        store.UpsertProfile(profile);

        store.MergeDiscoveredModels(profile.Id,
        [
            new ModelDescriptor { Id = "deepseek-chat", DisplayName = "DeepSeek Chat Auto" },
            new ModelDescriptor { Id = "deepseek-v3-new", DisplayName = "DeepSeek V3 New" }
        ]);

        var updated = Assert.Single(store.LoadProfiles());
        Assert.Contains(updated.Models, m => m.Id == "deepseek-chat" && m.IsManual && m.Pricing.InputPerMillionUsd == 0.27m);
        Assert.Contains(updated.Models, m => m.Id == "deepseek-reasoner" && m.IsManual);
        Assert.Contains(updated.Models, m => m.Id == "deepseek-v3-new" && !m.IsManual);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
