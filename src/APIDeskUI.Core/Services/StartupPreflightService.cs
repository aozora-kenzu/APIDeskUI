using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Memeriksa kesiapan profil provider aktif, API key (jika wajib), dan ketersediaan PowerShell 7 saat startup secara non-blocking
public sealed class StartupPreflightService
{
    private readonly ProviderStoreService _providerStore;
    private readonly Func<string?> _powerShellResolver;

    public StartupPreflightService(
        ProviderStoreService providerStore,
        Func<string?>? powerShellResolver = null)
    {
        _providerStore = providerStore ?? throw new ArgumentNullException(nameof(providerStore));
        _powerShellResolver = powerShellResolver ?? ResolvePowerShell7Path;
    }

    public Task<PreflightCheckResult> CheckAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(() => Evaluate(settings), cancellationToken);
    }

    public Task<PreflightCheckResult> RunAsync(AppSettings settings, CancellationToken cancellationToken = default) =>
        CheckAsync(settings, cancellationToken);

    public PreflightCheckResult Evaluate(AppSettings settings)
    {
        var result = new PreflightCheckResult();
        var profiles = _providerStore.LoadProfiles();

        var active = profiles.FirstOrDefault(p =>
            p.Enabled && string.Equals(p.Id, settings.ActiveProviderProfileId, StringComparison.Ordinal))
            ?? profiles.FirstOrDefault(static p => p.Enabled);

        var pwshPath = _powerShellResolver();
        result.PowerShell7Available = !string.IsNullOrWhiteSpace(pwshPath);
        result.PowerShellPath = pwshPath ?? string.Empty;

        if (!result.PowerShell7Available)
        {
            result.Warnings.Add("PowerShell 7 (pwsh) not detected on PATH; built-in terminal tool will fall back to Windows PowerShell 5.1.");
        }

        if (active is null)
        {
            result.Status = StartupPreflightStatus.ProviderMissing;
            result.SummaryMessage = "No Custom API provider profile configured yet. Add an endpoint profile to start chatting.";
            return result;
        }

        result.HasActiveProvider = true;
        result.ActiveProviderName = active.Name;
        result.ActiveBaseUrl = active.GetNormalizedBaseUrl();
        result.RequiresApiKey = active.RequiresApiKey;
        result.HasApiKey = _providerStore.HasApiKey(active.Id);

        if (active.RequiresApiKey && !result.HasApiKey)
        {
            result.Status = StartupPreflightStatus.ApiKeyMissing;
            result.SummaryMessage = $"Provider '{active.Name}' requires an API key before sending requests.";
            return result;
        }

        if (result.Warnings.Count > 0)
        {
            result.Status = StartupPreflightStatus.ReadyWithWarnings;
            result.SummaryMessage = $"Ready with {active.Name} ({result.Warnings.Count} minor warning).";
        }
        else
        {
            result.Status = StartupPreflightStatus.Ready;
            result.SummaryMessage = $"Ready with {active.Name} ({active.Protocol}).";
        }

        return result;
    }

    public static string? ResolvePowerShell7Path()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, "pwsh.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var standardPath = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
            if (File.Exists(standardPath))
            {
                return standardPath;
            }
        }

        return null;
    }
}
