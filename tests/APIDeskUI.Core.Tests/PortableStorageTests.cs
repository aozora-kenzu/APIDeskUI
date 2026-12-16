using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class PortableStorageTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void EnsureDirectories_CreatesFullPortableLayoutInsideBaseDir()
    {
        var storage = new PortableStorageService(_tempRoot);
        storage.EnsureDirectories();

        Assert.True(Directory.Exists(storage.DataDirectory));
        Assert.True(Directory.Exists(storage.SessionsDirectory));
        Assert.True(Directory.Exists(storage.AttachmentsDirectory));
        Assert.True(Directory.Exists(storage.LogsDirectory));
        Assert.True(Directory.Exists(storage.ExportsDirectory));
        Assert.StartsWith(_tempRoot, storage.SettingsFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_tempRoot, storage.ProvidersFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_tempRoot, storage.SecretsFilePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveAndLoadSettings_RoundTripsCorrectly()
    {
        var storage = new PortableStorageService(_tempRoot);
        var settings = new AppSettings
        {
            ActiveProviderProfileId = "prof-1",
            ActiveModelId = "deepseek-chat",
            DefaultAgentMode = AgentMode.ChatOnly,
            ApprovalPolicy = ToolApprovalPolicy.AutoApproveReadOnly,
            EnableDesktopNotifications = false,
            AutoCheckUpdatesOnStartup = false
        };

        storage.SaveSettings(settings);
        var loaded = storage.LoadSettings();

        Assert.Equal("prof-1", loaded.ActiveProviderProfileId);
        Assert.Equal("deepseek-chat", loaded.ActiveModelId);
        Assert.Equal(AgentMode.ChatOnly, loaded.DefaultAgentMode);
        Assert.Equal(ToolApprovalPolicy.AutoApproveReadOnly, loaded.ApprovalPolicy);
        Assert.False(loaded.EnableDesktopNotifications);
        Assert.False(loaded.AutoCheckUpdatesOnStartup);
        Assert.NotEmpty(loaded.SystemPromptPresets);
    }

    [Fact]
    public void LoadSettings_WhenCorruptedJson_FallsBackToDefaultsSafely()
    {
        var storage = new PortableStorageService(_tempRoot);
        storage.EnsureDirectories();
        File.WriteAllText(storage.SettingsFilePath, "{ corrupted-json ");

        var loaded = storage.LoadSettings();

        Assert.Equal(ToolApprovalPolicy.AskEveryTime, loaded.ApprovalPolicy);
        Assert.Equal(AgentMode.Agent, loaded.DefaultAgentMode);
        Assert.NotEmpty(loaded.SystemPromptPresets);
    }

    [Fact]
    public void SaveAndLoadWindowState_PreservesMaximizedAndBounds()
    {
        var storage = new PortableStorageService(_tempRoot);
        storage.SaveWindowState(new WindowStateData
        {
            Width = 1440,
            Height = 900,
            X = 120,
            Y = 80,
            IsMaximized = true
        });

        var loaded = storage.LoadWindowState();
        Assert.Equal(1440, loaded.Width);
        Assert.Equal(900, loaded.Height);
        Assert.Equal(120, loaded.X);
        Assert.Equal(80, loaded.Y);
        Assert.True(loaded.IsMaximized);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
