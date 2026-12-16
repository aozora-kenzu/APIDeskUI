using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class UsageCostAndPreflightTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-usage-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void UsageCostService_CalculatesCostWithCachedInputAndAggregatesByDate()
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

        var now = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

        // 1,000,000 input (500k uncached @ $3 = $1.50, 500k cached @ $0.30 = $0.15) + 100k output @ $15 = $1.50 -> Total $3.15
        var recToday = service.RecordUsage(
            "sess-1",
            profile,
            "claude-sonnet-4",
            new TokenUsageRecord { InputTokens = 1_000_000, CachedInputTokens = 500_000, OutputTokens = 100_000 },
            now);

        Assert.Equal(3.15m, recToday.EstimatedCostUsd);

        // Catatan kemarin (masih bulan yang sama)
        service.RecordUsage(
            "sess-0",
            profile,
            "claude-sonnet-4",
            new TokenUsageRecord { InputTokens = 200_000, OutputTokens = 50_000 },
            now.AddDays(-1));

        // Catatan bulan lalu
        service.RecordUsage(
            "sess-old",
            profile,
            "claude-sonnet-4",
            new TokenUsageRecord { InputTokens = 100_000, OutputTokens = 10_000 },
            now.AddMonths(-1));

        var summary = service.GetSummary(now);
        Assert.Equal(1, summary.RequestsToday);
        Assert.Equal(3.15m, summary.Today.EstimatedCostUsd);
        Assert.Equal(2, summary.RequestsThisMonth);
        Assert.Equal(1_300_000, summary.AllTime.InputTokens);
    }

    [Fact]
    public async Task StartupPreflightService_DetectsMissingProviderMissingApiKeyAndLocalReady()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var providerStore = new ProviderStoreService(storage, secrets);
        var settings = new AppSettings();

        var preflight = new StartupPreflightService(providerStore, () => @"C:\Program Files\PowerShell\7\pwsh.exe");

        // 1. Belum ada profil
        var r1 = await preflight.CheckAsync(settings);
        Assert.Equal(StartupPreflightStatus.ProviderMissing, r1.Status);
        Assert.True(r1.NeedsSetupModal);

        // 2. Profil memerlukan API key tapi key belum diisi
        var openRouter = providerStore.CreateFromTemplate("template-openrouter");
        providerStore.UpsertProfile(openRouter);
        settings.ActiveProviderProfileId = openRouter.Id;

        var r2 = await preflight.CheckAsync(settings);
        Assert.Equal(StartupPreflightStatus.ApiKeyMissing, r2.Status);
        Assert.True(r2.NeedsSetupModal);

        // 3. Profil lokal Ollama tidak memerlukan API key -> Ready
        var ollama = providerStore.CreateFromTemplate("template-ollama");
        providerStore.UpsertProfile(ollama);
        settings.ActiveProviderProfileId = ollama.Id;

        var r3 = await preflight.CheckAsync(settings);
        Assert.Equal(StartupPreflightStatus.Ready, r3.Status);
        Assert.False(r3.NeedsSetupModal);
        Assert.True(r3.PowerShell7Available);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
