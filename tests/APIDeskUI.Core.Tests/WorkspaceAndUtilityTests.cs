using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class WorkspaceAndUtilityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-ws-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void WorkspaceService_InspectsGitBranchAndAgentsInstructions()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, ".git"));
        File.WriteAllText(Path.Combine(_tempRoot, ".git", "HEAD"), "ref: refs/heads/feat/custom-api\n");
        File.WriteAllText(Path.Combine(_tempRoot, "AGENTS.md"), "# Project Rules\nUse .NET 10.");

        var service = new WorkspaceService();
        var info = service.Inspect(_tempRoot);

        Assert.True(info.Exists);
        Assert.True(info.IsGitRepository);
        Assert.Equal("feat/custom-api", info.GitBranch);
        Assert.Equal("AGENTS.md", info.InstructionsFileName);
        Assert.Contains("Use .NET 10", info.InstructionsPreview);
    }

    [Fact]
    public void ChatListHelper_ContinuesOrderedAndBulletLists()
    {
        Assert.True(ChatListHelper.TryContinueList("1. First item", 13, out var nextOrdered, out var caret1));
        Assert.Equal("1. First item\n2. ", nextOrdered);
        Assert.Equal(nextOrdered.Length, caret1);

        Assert.True(ChatListHelper.TryContinueList("- Bullet one", 12, out var nextBullet, out var caret2));
        Assert.Equal("- Bullet one\n- ", nextBullet);
        Assert.Equal(nextBullet.Length, caret2);

        // Baris kosong daftar keluar dari mode daftar
        Assert.True(ChatListHelper.TryContinueList("1. Item\n2. ", 11, out var exited, out var caret3));
        Assert.Equal("1. Item\n", exited);
        Assert.Equal(8, caret3);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
