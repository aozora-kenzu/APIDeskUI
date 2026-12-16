using System.Net;
using System.Security.Cryptography;
using System.Text;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class GitHubUpdateServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-upd-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task CheckForUpdatesAsync_DetectsNewerVersionAndResolvesAssets()
    {
        var releaseJson = """
        {
          "tag_name": "v1.2.0",
          "html_url": "https://example.test/releases/tag/v1.2.0",
          "assets": [
            { "name": "APIDeskUI.exe", "browser_download_url": "https://example.test/APIDeskUI.exe" },
            { "name": "APIDeskUI.exe.sha256", "browser_download_url": "https://example.test/APIDeskUI.exe.sha256" }
          ]
        }
        """;

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(releaseJson)));
        var service = new GitHubUpdateService(new HttpClient(handler));

        var result = await service.CheckForUpdatesAsync("1.0.0");

        Assert.True(result.Success);
        Assert.True(result.UpdateAvailable);
        Assert.True(result.CanSelfUpdate);
        Assert.Equal("1.2.0", result.LatestVersion);
        Assert.Equal("https://example.test/APIDeskUI.exe", result.ExeDownloadUrl);
    }

    [Fact]
    public async Task DownloadAndVerifyUpdateAsync_VerifiesSha256AndRejectsMismatch()
    {
        var fakeExeBytes = Encoding.UTF8.GetBytes("APIDeskUI-Fake-Portable-Binary-v1.2.0");
        var validSha = Convert.ToHexStringLower(SHA256.HashData(fakeExeBytes));

        var handler = new StubHttpMessageHandler((req, _, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{validSha}  APIDeskUI.exe\r\n")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeExeBytes)
            });
        });

        var service = new GitHubUpdateService(new HttpClient(handler));
        var release = new AppUpdateCheckResult
        {
            Success = true,
            UpdateAvailable = true,
            LatestVersion = "1.2.0",
            ExeDownloadUrl = "https://example.test/APIDeskUI.exe",
            ChecksumDownloadUrl = "https://example.test/APIDeskUI.exe.sha256"
        };

        var staged = await service.DownloadAndVerifyUpdateAsync(release, _tempRoot);
        Assert.True(File.Exists(staged));

        var badHandler = new StubHttpMessageHandler((req, _, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('0', 64) + "  APIDeskUI.exe\r\n")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fakeExeBytes)
            });
        });

        var badService = new GitHubUpdateService(new HttpClient(badHandler));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            badService.DownloadAndVerifyUpdateAsync(release, Path.Combine(_tempRoot, "bad")));
    }

    [Fact]
    public void BuildSelfReplaceScript_PreservesDataDirectoryAndRestartsExe()
    {
        var script = GitHubUpdateService.BuildSelfReplaceScript(1234, @"C:\Tools\APIDeskUI.exe", @"C:\Tools\data\updates\new.exe");
        Assert.Contains("TARGET_PID=1234", script);
        Assert.Contains("move /Y", script);
        Assert.DoesNotContain("rmdir", script, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
