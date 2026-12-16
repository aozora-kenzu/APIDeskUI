namespace APIDeskUI.Core.Models;

// Tingkat keparahan entri log aplikasi, HTTP/SSE, Agent, dan MCP
public enum AppLogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3
}

// Representasi satu baris log terstruktur yang sudah melalui SecretMasker
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    AppLogLevel Level,
    string Source,
    string Message)
{
    public string FormattedTimestamp => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");

    public string LevelTag => Level switch
    {
        AppLogLevel.Debug => "DBG",
        AppLogLevel.Info => "INF",
        AppLogLevel.Warning => "WRN",
        AppLogLevel.Error => "ERR",
        _ => "INF"
    };

    public string FormatLine() => $"[{FormattedTimestamp}] [{LevelTag}] [{Source}] {Message}";
}
