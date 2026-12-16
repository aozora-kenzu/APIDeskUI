using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Hasil pengecekan pembaruan aplikasi APIDeskUI dari GitHub Releases
public sealed class AppUpdateCheckResult
{
    public bool Success { get; set; }
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public string ExeDownloadUrl { get; set; } = string.Empty;
    public string ChecksumDownloadUrl { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public bool CanSelfUpdate => UpdateAvailable && !string.IsNullOrWhiteSpace(ExeDownloadUrl);
}

// Memeriksa versi rilis terbaru APIDeskUI di GitHub Releases, verifikasi SHA-256, dan self-replace Update & Restart tanpa menyentuh data/
public sealed partial class GitHubUpdateService
{
    private const string RepoOwner = "aozora-kenzu";
    private const string RepoName = "APIDeskUI";

    private readonly HttpClient _httpClient;

    public GitHubUpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? CreateDefaultHttpClient();
    }

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var apiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
            using var response = await _httpClient.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new AppUpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = currentVersion,
                    Message = $"Release check returned HTTP {(int)response.StatusCode}."
                };
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
            var latestClean = tag.TrimStart('v', 'V');

            var exeUrl = string.Empty;
            var shaUrl = string.Empty;
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                    var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl))
                    {
                        continue;
                    }

                    if (string.Equals(name, "APIDeskUI.exe", StringComparison.OrdinalIgnoreCase) ||
                        (string.IsNullOrWhiteSpace(exeUrl) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        exeUrl = dl;
                    }
                    else if (string.Equals(name, "APIDeskUI.exe.sha256", StringComparison.OrdinalIgnoreCase) ||
                             (string.IsNullOrWhiteSpace(shaUrl) && name.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase)))
                    {
                        shaUrl = dl;
                    }
                }
            }

            var isNewer = IsNewerVersion(currentVersion, latestClean);

            return new AppUpdateCheckResult
            {
                Success = true,
                UpdateAvailable = isNewer,
                CurrentVersion = currentVersion,
                LatestVersion = latestClean,
                ReleaseUrl = htmlUrl,
                ExeDownloadUrl = exeUrl,
                ChecksumDownloadUrl = shaUrl,
                Message = isNewer
                    ? $"New version v{latestClean} is available."
                    : $"APIDeskUI v{currentVersion} is up to date."
            };
        }
        catch (Exception ex)
        {
            return new AppUpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentVersion,
                Message = $"Update check failed: {ex.Message}"
            };
        }
    }

    public async Task<string> DownloadAndVerifyUpdateAsync(
        AppUpdateCheckResult release,
        string updatesDir,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.ExeDownloadUrl))
        {
            throw new InvalidOperationException("Portable executable download URL was not found in the GitHub release.");
        }

        Directory.CreateDirectory(updatesDir);
        var safeVersion = Regex.Replace(
            string.IsNullOrWhiteSpace(release.LatestVersion) ? "latest" : release.LatestVersion,
            @"[^A-Za-z0-9._-]",
            "_");
        var stagedPath = Path.Combine(updatesDir, $"APIDeskUI-v{safeVersion}.exe.new");

        try
        {
            progress?.Report($"Downloading APIDeskUI v{release.LatestVersion}...");
            using (var response = await _httpClient.GetAsync(release.ExeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var netStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var fileStream = File.Create(stagedPath);
                await netStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(release.ChecksumDownloadUrl))
            {
                progress?.Report("Verifying SHA-256 checksum...");
                var checksumRaw = await _httpClient.GetStringAsync(release.ChecksumDownloadUrl, cancellationToken).ConfigureAwait(false);
                var match = Sha256HexRegex().Match(checksumRaw);
                if (!match.Success)
                {
                    throw new InvalidOperationException("Failed to parse expected SHA-256 checksum from release asset.");
                }

                var expectedHash = match.Groups[1].Value.ToLowerInvariant();
                await using var verifyStream = File.OpenRead(stagedPath);
                var actualBytes = await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false);
                var actualHash = Convert.ToHexStringLower(actualBytes);

                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"SHA-256 verification failed (expected {expectedHash[..12]}..., got {actualHash[..12]}...).");
                }
            }

            return stagedPath;
        }
        catch
        {
            if (File.Exists(stagedPath))
            {
                try { File.Delete(stagedPath); } catch { }
            }
            throw;
        }
    }

    public static string BuildSelfReplaceScript(int currentPid, string currentExePath, string stagedExePath)
    {
        var sb = new StringBuilder();
        sb.Append("@echo off\r\n");
        sb.Append("setlocal EnableExtensions\r\n");
        sb.Append($"set \"TARGET_PID={currentPid}\"\r\n");
        sb.Append($"set \"CUR_EXE={currentExePath}\"\r\n");
        sb.Append($"set \"NEW_EXE={stagedExePath}\"\r\n");
        sb.Append("set \"BAK_EXE=%CUR_EXE%.bak\"\r\n");
        sb.Append("set \"UPDATE_LOG=%~dp0update-last.log\"\r\n");
        sb.Append("set \"EXIT_CODE=0\"\r\n");
        sb.Append("if not exist \"%NEW_EXE%\" (\r\n");
        sb.Append("  echo [ERROR] Staged executable not found: %NEW_EXE% > \"%UPDATE_LOG%\"\r\n");
        sb.Append("  set \"EXIT_CODE=2\"\r\n");
        sb.Append("  goto finish_error\r\n");
        sb.Append(")\r\n");
        sb.Append("set \"PID_EXITED=0\"\r\n");
        sb.Append("for /L %%i in (1,1,30) do (\r\n");
        sb.Append("  tasklist /FI \"PID eq %TARGET_PID%\" 2>nul | find \"%TARGET_PID%\" >nul\r\n");
        sb.Append("  if errorlevel 1 (\r\n");
        sb.Append("    set \"PID_EXITED=1\"\r\n");
        sb.Append("    goto backup_exe\r\n");
        sb.Append("  )\r\n");
        sb.Append("  ping -n 2 127.0.0.1 >nul\r\n");
        sb.Append(")\r\n");
        sb.Append("if \"%PID_EXITED%\"==\"0\" (\r\n");
        sb.Append("  echo [ERROR] Timed out waiting for PID %TARGET_PID% to exit. > \"%UPDATE_LOG%\"\r\n");
        sb.Append("  set \"EXIT_CODE=3\"\r\n");
        sb.Append("  goto finish_error\r\n");
        sb.Append(")\r\n");
        sb.Append(":backup_exe\r\n");
        sb.Append("if exist \"%BAK_EXE%\" del /F /Q \"%BAK_EXE%\" >nul 2>nul\r\n");
        sb.Append("set \"BACKUP_OK=0\"\r\n");
        sb.Append("if not exist \"%CUR_EXE%\" (\r\n");
        sb.Append("  set \"BACKUP_OK=1\"\r\n");
        sb.Append("  goto replace_exe\r\n");
        sb.Append(")\r\n");
        sb.Append("for /L %%b in (1,1,15) do (\r\n");
        sb.Append("  move /Y \"%CUR_EXE%\" \"%BAK_EXE%\" >nul 2>nul\r\n");
        sb.Append("  if not errorlevel 1 (\r\n");
        sb.Append("    set \"BACKUP_OK=1\"\r\n");
        sb.Append("    goto replace_exe\r\n");
        sb.Append("  )\r\n");
        sb.Append("  ping -n 2 127.0.0.1 >nul\r\n");
        sb.Append(")\r\n");
        sb.Append("if \"%BACKUP_OK%\"==\"0\" (\r\n");
        sb.Append("  echo [ERROR] Failed to move current executable to backup: %CUR_EXE% > \"%UPDATE_LOG%\"\r\n");
        sb.Append("  set \"EXIT_CODE=4\"\r\n");
        sb.Append("  goto finish_error\r\n");
        sb.Append(")\r\n");
        sb.Append(":replace_exe\r\n");
        sb.Append("set \"REPLACE_OK=0\"\r\n");
        sb.Append("for /L %%j in (1,1,15) do (\r\n");
        sb.Append("  move /Y \"%NEW_EXE%\" \"%CUR_EXE%\" >nul 2>nul\r\n");
        sb.Append("  if not errorlevel 1 (\r\n");
        sb.Append("    set \"REPLACE_OK=1\"\r\n");
        sb.Append("    goto verify_new\r\n");
        sb.Append("  )\r\n");
        sb.Append("  ping -n 2 127.0.0.1 >nul\r\n");
        sb.Append(")\r\n");
        sb.Append("goto rollback_exe\r\n");
        sb.Append(":verify_new\r\n");
        sb.Append("if not exist \"%CUR_EXE%\" goto rollback_exe\r\n");
        sb.Append("for %%F in (\"%CUR_EXE%\") do if %%~zF LEQ 0 goto rollback_exe\r\n");
        sb.Append("if exist \"%BAK_EXE%\" del /F /Q \"%BAK_EXE%\" >nul 2>nul\r\n");
        sb.Append("echo [OK] Updated APIDeskUI successfully. > \"%UPDATE_LOG%\"\r\n");
        sb.Append("start \"\" \"%CUR_EXE%\"\r\n");
        sb.Append("del /F /Q \"%~f0\" >nul 2>nul\r\n");
        sb.Append("exit /b 0\r\n");
        sb.Append(":rollback_exe\r\n");
        sb.Append("echo [ERROR] Replace or verification failed; rolling back backup executable. > \"%UPDATE_LOG%\"\r\n");
        sb.Append("if exist \"%BAK_EXE%\" move /Y \"%BAK_EXE%\" \"%CUR_EXE%\" >nul 2>nul\r\n");
        sb.Append("set \"EXIT_CODE=5\"\r\n");
        sb.Append(":finish_error\r\n");
        sb.Append("if exist \"%CUR_EXE%\" start \"\" \"%CUR_EXE%\"\r\n");
        sb.Append("del /F /Q \"%~f0\" >nul 2>nul\r\n");
        sb.Append("exit /b %EXIT_CODE%\r\n");
        return sb.ToString();
    }

    public static void LaunchSelfReplaceUpdater(
        string updatesDir,
        int currentPid,
        string currentExePath,
        string stagedExePath)
    {
        Directory.CreateDirectory(updatesDir);
        var scriptPath = Path.Combine(updatesDir, "apply-update.cmd");
        var scriptContent = BuildSelfReplaceScript(currentPid, currentExePath, stagedExePath);
        File.WriteAllText(scriptPath, scriptContent, Encoding.ASCII);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            WorkingDirectory = updatesDir,
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    internal static bool IsNewerVersion(string currentRaw, string latestRaw)
    {
        var currentClean = currentRaw.TrimStart('v', 'V').Split('-')[0];
        var latestClean = latestRaw.TrimStart('v', 'V').Split('-')[0];

        if (Version.TryParse(currentClean, out var currentVer) &&
            Version.TryParse(latestClean, out var latestVer))
        {
            return latestVer > currentVer;
        }

        return false;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("APIDeskUI", AppVersionInfo.CurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    [GeneratedRegex(@"\b([0-9a-fA-F]{64})\b", RegexOptions.Compiled)]
    private static partial Regex Sha256HexRegex();
}
