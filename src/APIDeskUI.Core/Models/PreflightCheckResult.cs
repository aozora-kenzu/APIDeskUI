namespace APIDeskUI.Core.Models;

// Status kesiapan startup aplikasi berdasarkan profil provider & runtime lokal
public enum StartupPreflightStatus
{
    Ready = 0,
    ProviderMissing = 1,
    ApiKeyMissing = 2,
    ReadyWithWarnings = 3
}

// Hasil pemeriksaan startup preflight non-blocking
public sealed class PreflightCheckResult
{
    public StartupPreflightStatus Status { get; set; } = StartupPreflightStatus.ProviderMissing;
    public bool HasActiveProvider { get; set; }
    public string ActiveProviderName { get; set; } = string.Empty;
    public string ActiveBaseUrl { get; set; } = string.Empty;
    public bool RequiresApiKey { get; set; }
    public bool HasApiKey { get; set; }
    public bool PowerShell7Available { get; set; }
    public string PowerShellPath { get; set; } = string.Empty;
    public string SummaryMessage { get; set; } = string.Empty;
    public List<string> Warnings { get; set; } = [];

    public bool NeedsSetupModal => Status is StartupPreflightStatus.ProviderMissing or StartupPreflightStatus.ApiKeyMissing;
}
