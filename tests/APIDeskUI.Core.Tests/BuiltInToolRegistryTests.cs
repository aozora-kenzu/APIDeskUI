using System.Text.Json;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services.Agent;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class BuiltInToolRegistryTests : IDisposable
{
    private readonly string _workspaceRoot = Path.Combine(Path.GetTempPath(), "apideskui-tools-" + Guid.NewGuid().ToString("N"));
    private readonly string _outsideRoot = Path.Combine(Path.GetTempPath(), "apideskui-outside-" + Guid.NewGuid().ToString("N"));

    public BuiltInToolRegistryTests()
    {
        Directory.CreateDirectory(_workspaceRoot);
        Directory.CreateDirectory(_outsideRoot);
    }

    [Fact]
    public void WorkspacePathGuard_BlocksPathTraversalAndAllowsConfiguredExtraDirs()
    {
        Assert.True(WorkspacePathGuard.TryResolveSafePath("src/App.cs", _workspaceRoot, [], out var inside, out _));
        Assert.StartsWith(_workspaceRoot, inside, StringComparison.OrdinalIgnoreCase);

        // Path traversal keluar workspace wajib ditolak
        Assert.False(WorkspacePathGuard.TryResolveSafePath(@"..\secret.txt", _workspaceRoot, [], out _, out var err1));
        Assert.Contains("Access denied", err1);

        // Path absolut di luar workspace wajib ditolak bila tidak ada di AllowedDirectories
        var outsideFile = Path.Combine(_outsideRoot, "note.txt");
        Assert.False(WorkspacePathGuard.TryResolveSafePath(outsideFile, _workspaceRoot, [], out _, out _));

        // Diizinkan bila _outsideRoot masuk AllowedDirectories
        Assert.True(WorkspacePathGuard.TryResolveSafePath(outsideFile, _workspaceRoot, [_outsideRoot], out var allowedPath, out _));
        Assert.Equal(Path.GetFullPath(outsideFile), allowedPath);
    }

    [Fact]
    public async Task WriteReadEditListSearchTools_WorkDeterministicallyInWorkspace()
    {
        var registry = new BuiltInToolRegistry();

        // 1. write_file
        Assert.True(registry.TryGetTool("write_file", out var writeTool));
        var writeRes = await writeTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "write_file",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new
            {
                path = "src/Hello.cs",
                content = "namespace Demo;\npublic class Hello\n{\n    public string Greet() => \"Hi\";\n}\n"
            })
        });
        Assert.True(writeRes.Success);
        Assert.True(File.Exists(Path.Combine(_workspaceRoot, "src", "Hello.cs")));

        // 2. read_file dengan rentang baris
        Assert.True(registry.TryGetTool("read_file", out var readTool));
        var readRes = await readTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "read_file",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new { path = "src/Hello.cs", start_line = 2, end_line = 4 })
        });
        Assert.True(readRes.Success);
        Assert.Contains("2: public class Hello", readRes.Output);
        Assert.Contains("4:     public string Greet() => \"Hi\";", readRes.Output);

        // 3. edit_file + unified diff
        Assert.True(registry.TryGetTool("edit_file", out var editTool));
        var editRes = await editTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "edit_file",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new
            {
                path = "src/Hello.cs",
                old_text = "=> \"Hi\";",
                new_text = "=> \"Hello APIDeskUI\";"
            })
        });
        Assert.True(editRes.Success);
        Assert.Contains("-    public string Greet() => \"Hi\";", editRes.Output);
        Assert.Contains("+    public string Greet() => \"Hello APIDeskUI\";", editRes.Output);

        // 4. list_directory harus melewati folder .git & bin
        Directory.CreateDirectory(Path.Combine(_workspaceRoot, ".git"));
        Directory.CreateDirectory(Path.Combine(_workspaceRoot, "bin"));
        File.WriteAllText(Path.Combine(_workspaceRoot, "bin", "ignored.dll"), "x");

        Assert.True(registry.TryGetTool("list_directory", out var listTool));
        var listRes = await listTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "list_directory",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = "{}"
        });
        Assert.True(listRes.Success);
        Assert.Contains("src/Hello.cs", listRes.Output);
        Assert.DoesNotContain(".git", listRes.Output);
        Assert.DoesNotContain("ignored.dll", listRes.Output);

        // 5. search_files berdasarkan query
        Assert.True(registry.TryGetTool("search_files", out var searchTool));
        var searchRes = await searchTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "search_files",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new { pattern = "*.cs", query = "Hello APIDeskUI" })
        });
        Assert.True(searchRes.Success);
        Assert.Contains("src/Hello.cs:4:", searchRes.Output);
    }

    [Fact]
    public async Task EditFile_FailsWhenTargetIsAmbiguousOrMissing()
    {
        File.WriteAllText(Path.Combine(_workspaceRoot, "dup.txt"), "foo\nfoo\n");
        var registry = new BuiltInToolRegistry();
        Assert.True(registry.TryGetTool("edit_file", out var editTool));

        var dupRes = await editTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "edit_file",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new { path = "dup.txt", old_text = "foo", new_text = "bar" })
        });
        Assert.False(dupRes.Success);
        Assert.Contains("matched 2 times", dupRes.ErrorMessage);
    }

    [Fact]
    public async Task RunCommand_ExitZeroWithStderr_SucceedsWithoutErrorAlertPrefix()
    {
        var registry = new BuiltInToolRegistry();
        Assert.True(registry.TryGetTool("run_command", out var runTool));

        var res = await runTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "run_command",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new
            {
                command = "Write-Output 'ok-line'; [Console]::Error.WriteLine('non-fatal-notice'); exit 0"
            })
        });

        Assert.True(res.Success);
        Assert.Contains("Exit Code: 0", res.Output);
        Assert.Contains("ok-line", res.Output);
        Assert.Contains("non-fatal-notice", res.Output);
        Assert.DoesNotContain("--- stderr ---", res.Output);
        Assert.DoesNotContain("[STDERR]", res.Output);
    }

    [Fact]
    public async Task RunCommand_NonZeroExit_FailsAndReportsExitCode()
    {
        var registry = new BuiltInToolRegistry();
        Assert.True(registry.TryGetTool("run_command", out var runTool));

        var res = await runTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "run_command",
            WorkspacePath = _workspaceRoot,
            ArgumentsJson = JsonSerializer.Serialize(new { command = "exit 7" })
        });

        Assert.False(res.Success);
        Assert.Contains("exited with code 7", res.ErrorMessage);
    }

    public void Dispose()
    {
        foreach (var dir in new[] { _workspaceRoot, _outsideRoot })
        {
            if (Directory.Exists(dir))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
