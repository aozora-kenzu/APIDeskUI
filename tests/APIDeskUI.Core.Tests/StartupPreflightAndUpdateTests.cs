using System.Security.Cryptography;
using System.Text;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class StartupPreflightAndUpdateTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-pre-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task StartupPreflight_DetectsMissingProviderMissingApiKeyAndReadyLocalOllama()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);
        var settings = new AppSettings();

        var preflight = new StartupPreflightService(store, () => @"C:\Program Files\PowerShell\7\pwsh.exe");

        // 1. Belum ada profil
        var r1 = await preflight.RunAsync(settings);
        Assert.Equal(StartupPreflightStatus.ProviderMissing, r1.Status);
        Assert.True(r1.NeedsSetupModal);

        // 2. Profil memerlukan API key namun kosong
        var deepseek = store.CreateFromTemplate("template-deepseek");
        store.UpsertProfile(deepseek);
        settings.ActiveProviderProfileId = deepseek.Id;

        var r2 = await preflight.RunAsync(settings);
        Assert.Equal(StartupPreflightStatus.ApiKeyMissing, r2.Status);
        Assert.True(r2.NeedsSetupModal);

        // 3. Profil Ollama lokal (RequiresApiKey = false) langsung Ready
        var ollama = store.CreateFromTemplate("template-ollama");
        store.UpsertProfile(ollama);
        settings.ActiveProviderProfileId = ollama.Id;

        var r3 = await preflight.RunAsync(settings);
        Assert.Equal(StartupPreflightStatus.Ready, r3.Status);
        Assert.False(r3.NeedsSetupModal);
        Assert.True(r3.PowerShell7Available);
    }

    [Fact]
    public async Task GitHubUpdateService_ChecksReleaseDownloadsAndVerifiesSha256()
    {
        var fakeExeBytes = Encoding.UTF8.GetBytes("FAKE-APIDESKUI-EXE-BINARY-v1.1.0");
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(fakeExeBytes));

        var releaseJson = """
        {
          "tag_name": "v1.1.0",
          "html_url": "https://example.test/releases/v1.1.0",
          "assets": [
            { "name": "APIDeskUI.exe", "browser_download_url": "https://downloads.test/APIDeskUI.exe" },
            { "name": "APIDeskUI.exe.sha256", "browser_download_url": "https://downloads.test/APIDeskUI.exe.sha256" }
          ]
        }
        """;

        var handler = new MockHttpMessageHandler((req, _, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/releases/latest"))
            {
                return Task.FromResult(MockHttpMessageHandler.JsonResponse(releaseJson));
            }
            if (url.EndsWith("APIDeskUI.exe"))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(fakeExeBytes)
                });
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($"{expectedSha}  APIDeskUI.exe", Encoding.ASCII)
            });
        });

        using var http = new HttpClient(handler);
        var updater = new GitHubUpdateService(http);

        var check = await updater.CheckForUpdatesAsync("1.0.0");
        Assert.True(check.Success);
        Assert.True(check.UpdateAvailable);
        Assert.True(check.CanSelfUpdate);
        Assert.Equal("1.1.0", check.LatestVersion);

        var staged = await updater.DownloadAndVerifyUpdateAsync(check, Path.Combine(_tempRoot, "updates"));
        Assert.True(File.Exists(staged));
        Assert.Equal(fakeExeBytes, await File.ReadAllBytesAsync(staged));

        var script = GitHubUpdateService.BuildSelfReplaceScript(1234, @"C:\Tools\APIDeskUI.exe", staged);
        Assert.Contains("TARGET_PID=1234", script);
        Assert.Contains("move /Y", script);
    }

    [Fact]
    public async Task GitHubUpdateService_RejectsCorruptedChecksumAndDeletesStagedFile()
    {
        var handler = new MockHttpMessageHandler((req, _, _) =>
        {
            if (req.RequestUri!.ToString().EndsWith(".sha256"))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('a', 64) + "  APIDeskUI.exe")
                });
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("corrupted-bytes"))
            });
        });

        using var http = new HttpClient(handler);
        var updater = new GitHubUpdateService(http);

        var release = new AppUpdateCheckResult
        {
            UpdateAvailable = true,
            LatestVersion = "1.2.0",
            ExeDownloadUrl = "https://downloads.test/APIDeskUI.exe",
            ChecksumDownloadUrl = "https://downloads.test/APIDeskUI.exe.sha256"
        };

        var updatesDir = Path.Combine(_tempRoot, "bad-updates");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            updater.DownloadAndVerifyUpdateAsync(release, updatesDir));

        Assert.Empty(Directory.GetFiles(updatesDir));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
