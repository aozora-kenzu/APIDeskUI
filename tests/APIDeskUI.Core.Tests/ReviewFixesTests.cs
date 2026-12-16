using System.Diagnostics;
using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Agent;
using APIDeskUI.Core.Services.Mcp;
using Xunit;

namespace APIDeskUI.Core.Tests;

// Pengujian verifikasi perbaikan CODE_REVIEW.md (single-instance mutex, junction guard, MCP DPAPI, self-update rollback, session re-mask, attachments portable, short secret masking)
public sealed class ReviewFixesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-rev-" + Guid.NewGuid().ToString("N"));

    public ReviewFixesTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void SingleInstanceCoordinator_BlocksDuplicateOnSameDirAndAllowsAfterRelease()
    {
        var appDirA = Path.Combine(_tempRoot, "portable-a");
        var appDirB = Path.Combine(_tempRoot, "portable-b");
        Directory.CreateDirectory(appDirA);
        Directory.CreateDirectory(appDirB);

        using var primaryA = SingleInstanceCoordinator.TryAcquire(appDirA);
        Assert.True(primaryA.IsPrimaryInstance);

        // Lokasi portable berbeda tetap boleh berjalan paralel
        using var primaryB = SingleInstanceCoordinator.TryAcquire(appDirB);
        Assert.True(primaryB.IsPrimaryInstance);

        // Lokasi portable yang sama harus ditolak dari thread lain (Mutex bersifat re-entrant pada thread yang sama)
        bool? secondAcquired = null;
        var activated = new ManualResetEventSlim(false);
        primaryA.StartActivationListener(() => activated.Set());

        var worker = new Thread(() =>
        {
            using var secondary = SingleInstanceCoordinator.TryAcquire(appDirA);
            secondAcquired = secondary.IsPrimaryInstance;
            if (!secondary.IsPrimaryInstance)
            {
                secondary.TrySignalExistingInstance();
            }
        });
        worker.Start();
        worker.Join();

        Assert.False(secondAcquired);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(3)));

        // Setelah Release(), proses/thread baru (misalnya pasca Update & Restart) bisa langsung mengakuisisi mutex
        primaryA.Release();
        bool? acquiredAfterRelease = null;
        var worker2 = new Thread(() =>
        {
            using var restarted = SingleInstanceCoordinator.TryAcquire(appDirA);
            acquiredAfterRelease = restarted.IsPrimaryInstance;
        });
        worker2.Start();
        worker2.Join();

        Assert.True(acquiredAfterRelease);
    }

    [Fact]
    public void WorkspacePathGuard_BlocksNtfsJunctionPointingOutsideWorkspace()
    {
        var workspace = Path.Combine(_tempRoot, "ws");
        var outside = Path.Combine(_tempRoot, "outside-secret");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "credentials.txt"), "top-secret");

        var junctionPath = Path.Combine(workspace, "linked-out");
        CreateNtfsJunction(junctionPath, outside);

        // File existing di balik junction menuju luar workspace wajib ditolak
        var okExisting = WorkspacePathGuard.TryResolveSafePath("linked-out/credentials.txt", workspace, [], out _, out var err1);
        Assert.False(okExisting);
        Assert.Contains("Access denied", err1);

        // File baru (belum ada di disk) yang akan ditulis via junction menuju luar workspace juga wajib ditolak
        var okNew = WorkspacePathGuard.TryResolveSafePath("linked-out/new-drop.txt", workspace, [], out _, out var err2);
        Assert.False(okNew);
        Assert.Contains("Access denied", err2);

        // Junction yang targetnya masih di dalam workspace tetap diizinkan
        var innerTarget = Path.Combine(workspace, "real-sub");
        Directory.CreateDirectory(innerTarget);
        var innerJunction = Path.Combine(workspace, "linked-in");
        CreateNtfsJunction(innerJunction, innerTarget);

        var okInner = WorkspacePathGuard.TryResolveSafePath("linked-in/ok.txt", workspace, [], out var resolvedInner, out _);
        Assert.True(okInner);
        Assert.StartsWith(Path.GetFullPath(innerTarget), resolvedInner, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void McpConfigService_EncryptsEnvAndHeadersWithDpapiAndCleansUpOnDelete()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "mcp-dpapi"));
        var secrets = new DpapiSecretStore(storage);
        var configService = new McpConfigService(storage, secrets);

        const string secretEnv = "mcp-secret-env-value-998877";
        const string secretHeader = "Bearer mcp-secret-header-token-445566";

        configService.UpsertServer(new McpServerConfig
        {
            Name = "SecureStdio",
            Type = McpServerType.LocalStdio,
            Command = "npx",
            Args = ["-y", "demo-mcp"],
            Env = new Dictionary<string, string> { ["API_TOKEN"] = secretEnv },
            Enabled = true
        });
        configService.UpsertServer(new McpServerConfig
        {
            Name = "SecureHttp",
            Type = McpServerType.Http,
            Url = "https://mcp.example.test/rpc",
            Headers = new Dictionary<string, string> { ["Authorization"] = secretHeader },
            Enabled = true
        });

        // File mcp-servers.json di disk TIDAK BOLEH mengandung plain text secret
        var diskJson = File.ReadAllText(storage.McpConfigFilePath, Encoding.UTF8);
        Assert.DoesNotContain(secretEnv, diskJson);
        Assert.DoesNotContain(secretHeader, diskJson);
        Assert.Contains(McpConfigService.EncryptedValuePlaceholder, diskJson);

        // LoadServers() harus mendekripsi kembali secara transparan
        var loaded = configService.LoadServers();
        var stdio = Assert.Single(loaded, s => s.Name == "SecureStdio");
        var http = Assert.Single(loaded, s => s.Name == "SecureHttp");
        Assert.Equal(secretEnv, stdio.Env["API_TOKEN"]);
        Assert.Equal(secretHeader, http.Headers["Authorization"]);

        // Menghapus server harus ikut menghapus slot DPAPI terkait
        configService.RemoveServer("SecureHttp");
        Assert.False(secrets.HasSecret(DpapiSecretStore.GetMcpHeaderSlot("securehttp", "Authorization")));
    }

    [Fact]
    public void GitHubUpdateService_BuildSelfReplaceScript_IncludesBackupVerifyRollbackAndExitCodes()
    {
        var script = GitHubUpdateService.BuildSelfReplaceScript(
            4321,
            @"C:\Portable\APIDeskUI.exe",
            @"C:\Portable\data\updates\APIDeskUI-new.exe");

        Assert.Contains("TARGET_PID=4321", script);
        Assert.Contains("BAK_EXE=%CUR_EXE%.bak", script);
        Assert.Contains(":backup_exe", script);
        Assert.Contains(":verify_new", script);
        Assert.Contains("%%~zF LEQ 0", script);
        Assert.Contains(":rollback_exe", script);
        Assert.Contains("update-last.log", script);
        Assert.Contains("exit /b 0", script);
        Assert.Contains("exit /b %EXIT_CODE%", script);
    }

    [Fact]
    public void SessionStoreService_ReMasksSecretsOnLoadListAndExport()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "sess-remask"));
        storage.EnsureDirectories();
        var store = new SessionStoreService(storage);

        // Simulasikan file sesi lama atau hasil edit manual di disk yang masih mengandung secret mentah
        const string leakedKey = "sk-proj-ManualDiskEditLeak1234567890";
        var rawSession = new ChatSessionRecord
        {
            Id = "legacy-sess",
            Title = $"Debug key {leakedKey}",
            Messages =
            [
                new ChatMessageItem
                {
                    Role = ChatRole.User,
                    Content = $"Use {leakedKey}",
                    Thinking = $"Saw {leakedKey}",
                    ToolEvents =
                    [
                        new ChatToolEvent
                        {
                            ToolCallId = "tc-1",
                            Title = $"run_command echo {leakedKey}",
                            Status = "completed",
                            OutputSummary = $"Bearer raw-token-xyz987654"
                        }
                    ]
                }
            ]
        };

        File.WriteAllText(
            Path.Combine(storage.SessionsDirectory, "legacy-sess.json"),
            JsonSerializer.Serialize(rawSession, PortableStorageService.JsonOptions),
            Encoding.UTF8);

        // ListSessions wajib me-mask Title
        var list = store.ListSessions();
        var summary = Assert.Single(list);
        Assert.DoesNotContain(leakedKey, summary.Title);
        Assert.Contains("[REDACTED]", summary.Title);

        // LoadSession wajib me-mask seluruh isi pesan, thinking, dan tool event
        var loaded = store.LoadSession("legacy-sess");
        Assert.NotNull(loaded);
        Assert.DoesNotContain(leakedKey, loaded!.Title);
        Assert.DoesNotContain(leakedKey, loaded.Messages[0].Content);
        Assert.DoesNotContain(leakedKey, loaded.Messages[0].Thinking);
        Assert.DoesNotContain(leakedKey, loaded.Messages[0].ToolEvents[0].Title);
        Assert.DoesNotContain("raw-token-xyz987654", loaded.Messages[0].ToolEvents[0].OutputSummary);

        // ExportToMarkdown & ExportToMarkdownFile juga wajib bebas secret (termasuk nama file export)
        var md = store.ExportToMarkdown(rawSession);
        Assert.DoesNotContain(leakedKey, md);
        var exportedPath = store.ExportToMarkdownFile(rawSession);
        Assert.DoesNotContain(leakedKey, Path.GetFileName(exportedPath));
    }

    [Fact]
    public void PortableStorageService_CopiesAttachmentsToPortableDirAndBlocksTraversal()
    {
        var baseDir = Path.Combine(_tempRoot, "portable-att");
        var externalDir = Path.Combine(_tempRoot, "external-src");
        Directory.CreateDirectory(externalDir);

        var srcFile = Path.Combine(externalDir, "diagram.png");
        File.WriteAllBytes(srcFile, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var storage = new PortableStorageService(baseDir);
        var relPath1 = storage.CopyToPortableAttachments(srcFile);
        var relPath2 = storage.CopyToPortableAttachments(srcFile);

        Assert.StartsWith("data/attachments/", relPath1, StringComparison.Ordinal);
        Assert.Equal(relPath1, relPath2); // Deduplikasi konten identik
        Assert.Equal("diagram.png", PortableStorageService.GetDisplayNameForAttachment(relPath1));

        var resolved = storage.ResolvePortableAttachmentPath(relPath1);
        Assert.True(File.Exists(resolved));
        Assert.StartsWith(storage.AttachmentsDirectory, resolved, StringComparison.OrdinalIgnoreCase);

        // Path relatif yang mencoba keluar dari data/attachments wajib ditolak
        Assert.Equal(string.Empty, storage.ResolvePortableAttachmentPath("data/attachments/../../settings.json"));
    }

    [Fact]
    public void SecretMasker_MasksShortRuntimeSecretsAtTokenBoundariesWithoutCorruptingWords()
    {
        const string shortSecret = "qz9k";
        try
        {
            SecretMasker.RegisterSecret(shortSecret);

            // Muncul sebagai token berdiri sendiri atau setelah pemisah -> wajib ter-redaksi
            Assert.Equal("token=[REDACTED] done", SecretMasker.Mask($"token={shortSecret} done"));
            Assert.Equal("header: \"[REDACTED]\"", SecretMasker.Mask($"header: \"{shortSecret}\""));

            // Muncul sebagai substring di tengah kata/identifier lain -> tidak boleh merusak kata normal
            Assert.Equal("prefixqz9ksuffix", SecretMasker.Mask("prefixqz9ksuffix"));
        }
        finally
        {
            SecretMasker.UnregisterSecret(shortSecret);
        }
    }

    private static void CreateNtfsJunction(string junctionPath, string targetDir)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetDir}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
