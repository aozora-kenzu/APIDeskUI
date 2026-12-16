namespace APIDeskUI.Core.Models.Usage;

// Catatan token & estimasi biaya untuk satu respons atau akumulasi sesi
public sealed class TokenUsageRecord
{
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CachedInputTokens { get; set; }
    public long ReasoningTokens { get; set; }
    public decimal EstimatedCostUsd { get; set; }

    public long TotalTokens => InputTokens + OutputTokens;

    public void Add(TokenUsageRecord other)
    {
        if (other is null)
        {
            return;
        }

        InputTokens += Math.Max(0, other.InputTokens);
        OutputTokens += Math.Max(0, other.OutputTokens);
        CachedInputTokens += Math.Max(0, other.CachedInputTokens);
        ReasoningTokens += Math.Max(0, other.ReasoningTokens);
        EstimatedCostUsd += Math.Max(0m, other.EstimatedCostUsd);
    }

    public TokenUsageRecord Clone() => new()
    {
        InputTokens = InputTokens,
        OutputTokens = OutputTokens,
        CachedInputTokens = CachedInputTokens,
        ReasoningTokens = ReasoningTokens,
        EstimatedCostUsd = EstimatedCostUsd
    };
}

// Satu baris histori pemakaian yang disimpan di data/usage-ledger.json
public sealed class UsageLedgerEntry
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string SessionId { get; set; } = string.Empty;
    public string ProviderProfileId { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public TokenUsageRecord Usage { get; set; } = new();
}

// Container file data/usage-ledger.json
public sealed class UsageLedgerData
{
    public List<UsageLedgerEntry> Entries { get; set; } = [];
}

// Ringkasan statistik harian, bulanan, dan total untuk popover Tokens & Cost
public sealed class UsageSummaryStats
{
    public TokenUsageRecord Today { get; init; } = new();
    public TokenUsageRecord ThisMonth { get; init; } = new();
    public TokenUsageRecord AllTime { get; init; } = new();
    public int RequestsToday { get; init; }
    public int RequestsThisMonth { get; init; }
}
