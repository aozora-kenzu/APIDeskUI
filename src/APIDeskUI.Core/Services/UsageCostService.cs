using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;

namespace APIDeskUI.Core.Services;

// Mengelola kalkulasi estimasi biaya USD per token dan persistensi ledger pemakaian di data/usage-ledger.json
public sealed class UsageCostService
{
    private const int MaxLedgerEntries = 5000;
    private readonly PortableStorageService _storage;
    private readonly object _syncRoot = new();

    public UsageCostService(PortableStorageService storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public static decimal CalculateCostUsd(TokenUsageRecord usage, ModelPricing? pricing)
    {
        if (usage is null || pricing is null || !pricing.HasPricing)
        {
            return 0m;
        }

        var cached = Math.Clamp(usage.CachedInputTokens, 0, usage.InputTokens);
        var uncachedInput = Math.Max(0, usage.InputTokens - cached);
        var output = Math.Max(0, usage.OutputTokens);

        var cachedRate = pricing.CachedInputPerMillionUsd > 0m
            ? pricing.CachedInputPerMillionUsd
            : pricing.InputPerMillionUsd;

        var inputCost = (uncachedInput / 1_000_000m) * pricing.InputPerMillionUsd;
        var cachedCost = (cached / 1_000_000m) * cachedRate;
        var outputCost = (output / 1_000_000m) * pricing.OutputPerMillionUsd;

        return Math.Round(inputCost + cachedCost + outputCost, 6, MidpointRounding.AwayFromZero);
    }

    public static ModelPricing? ResolveEffectivePricing(ProviderProfile? profile, string? modelId)
    {
        if (profile is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(modelId))
        {
            var model = profile.Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
            if (model?.Pricing is { HasPricing: true })
            {
                return model.Pricing;
            }
        }

        return profile.DefaultPricing.HasPricing ? profile.DefaultPricing : null;
    }

    public TokenUsageRecord RecordUsage(
        string sessionId,
        ProviderProfile profile,
        string modelId,
        TokenUsageRecord rawUsage,
        DateTimeOffset? timestampOverride = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(rawUsage);

        var enriched = rawUsage.Clone();
        var pricing = ResolveEffectivePricing(profile, modelId);
        if (enriched.EstimatedCostUsd <= 0m && pricing is not null)
        {
            enriched.EstimatedCostUsd = CalculateCostUsd(enriched, pricing);
        }

        lock (_syncRoot)
        {
            var ledger = LoadLedgerInternal();
            ledger.Entries.Add(new UsageLedgerEntry
            {
                Timestamp = timestampOverride ?? DateTimeOffset.UtcNow,
                SessionId = sessionId,
                ProviderProfileId = profile.Id,
                ProviderName = profile.Name,
                ModelId = modelId,
                Usage = enriched.Clone()
            });

            if (ledger.Entries.Count > MaxLedgerEntries)
            {
                ledger.Entries.RemoveRange(0, ledger.Entries.Count - MaxLedgerEntries);
            }

            SaveLedgerInternal(ledger);
        }

        return enriched;
    }

    public UsageSummaryStats GetSummary(DateTimeOffset? nowOverride = null)
    {
        var nowLocal = (nowOverride ?? DateTimeOffset.UtcNow).ToLocalTime();
        var todayDate = nowLocal.Date;
        var monthYear = (nowLocal.Year, nowLocal.Month);

        var today = new TokenUsageRecord();
        var thisMonth = new TokenUsageRecord();
        var allTime = new TokenUsageRecord();
        var reqToday = 0;
        var reqMonth = 0;

        lock (_syncRoot)
        {
            var ledger = LoadLedgerInternal();
            foreach (var entry in ledger.Entries)
            {
                allTime.Add(entry.Usage);

                var localTs = entry.Timestamp.ToLocalTime();
                if (localTs.Year == monthYear.Year && localTs.Month == monthYear.Month)
                {
                    thisMonth.Add(entry.Usage);
                    reqMonth++;

                    if (localTs.Date == todayDate)
                    {
                        today.Add(entry.Usage);
                        reqToday++;
                    }
                }
            }
        }

        return new UsageSummaryStats
        {
            Today = today,
            ThisMonth = thisMonth,
            AllTime = allTime,
            RequestsToday = reqToday,
            RequestsThisMonth = reqMonth
        };
    }

    public void ClearLedger()
    {
        lock (_syncRoot)
        {
            SaveLedgerInternal(new UsageLedgerData());
        }
    }

    private UsageLedgerData LoadLedgerInternal()
    {
        _storage.EnsureDirectories();
        if (!File.Exists(_storage.UsageLedgerFilePath))
        {
            return new UsageLedgerData();
        }

        try
        {
            var json = File.ReadAllText(_storage.UsageLedgerFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<UsageLedgerData>(json, PortableStorageService.JsonOptions) ?? new UsageLedgerData();
        }
        catch
        {
            return new UsageLedgerData();
        }
    }

    private void SaveLedgerInternal(UsageLedgerData ledger)
    {
        _storage.EnsureDirectories();
        var json = JsonSerializer.Serialize(ledger, PortableStorageService.JsonOptions);
        PortableStorageService.WriteTextAtomic(_storage.UsageLedgerFilePath, json);
    }
}
