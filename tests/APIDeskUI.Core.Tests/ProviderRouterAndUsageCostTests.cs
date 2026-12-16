using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class ProviderRouterAndUsageCostTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-router-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ProviderRouterService_RoutesByProtocolAndTestsConnection()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);

        var profile = store.CreateFromTemplate("template-deepseek");
        store.UpsertProfile(profile, "sk-deepseek-test1234567890", updateApiKey: true);

        var handler = new MockHttpMessageHandler((_, _, _) =>
            Task.FromResult(MockHttpMessageHandler.JsonResponse("{\"data\":[{\"id\":\"deepseek-chat\"},{\"id\":\"deepseek-reasoner\"}]}")));
        using var http = new HttpClient(handler);
        var router = ProviderRouterService.CreateDefault(store, http);

        var testResult = await router.TestConnectionAsync(profile);

        Assert.True(testResult.Success);
        Assert.Equal(2, testResult.ModelCount);
        Assert.Contains("discovered 2 model(s)", testResult.Message);
    }

    [Fact]
    public void UsageCostService_CalculatesModelPricingWithCachedDiscountAndPersistsLedger()
    {
        var storage = new PortableStorageService(_tempRoot);
        var service = new UsageCostService(storage);

        var profile = new ProviderProfile
        {
            Id = "p-claude",
            Name = "Anthropic",
            Models =
            [
                new ModelDescriptor
                {
                    Id = "claude-sonnet-4",
                    Pricing = new ModelPricing
                    {
                        InputPerMillionUsd = 3.00m,
                        CachedInputPerMillionUsd = 0.30m,
                        OutputPerMillionUsd = 15.00m
                    }
                }
            ]
        };

        // 1,000,000 input (500k cached + 500k uncached) + 100,000 output
        // Cost = 0.5*3.00 + 0.5*0.30 + 0.1*15.00 = 1.50 + 0.15 + 1.50 = $3.15
        var recorded = service.RecordUsage("sess-1", profile, "claude-sonnet-4", new TokenUsageRecord
        {
            InputTokens = 1_000_000,
            CachedInputTokens = 500_000,
            OutputTokens = 100_000
        });

        Assert.Equal(3.15m, recorded.EstimatedCostUsd);

        var summary = service.GetSummary();
        Assert.Equal(1, summary.RequestsToday);
        Assert.Equal(1_100_000, summary.Today.TotalTokens);
        Assert.Equal(3.15m, summary.AllTime.EstimatedCostUsd);

        service.ClearLedger();
        Assert.Equal(0, service.GetSummary().AllTime.TotalTokens);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
