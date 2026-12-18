using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Agent;
using APIDeskUI.Core.Services.Mcp;
using APIDeskUI.Core.Services.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// ViewModel root untuk MainWindow: titlebar status, Live Logs drawer, Toast overlay, & 4 custom modals (Settings, Setup, Confirm, About)
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly PortableStorageService _storage;
    private readonly LogService _logService;
    private readonly ProviderStoreService _providerStore;
    private readonly StartupPreflightService _preflightService;
    private readonly McpRuntimeManager _mcpRuntimeManager;
    private readonly ToolApprovalCoordinator _approvalCoordinator;

    private Action? _pendingConfirmAction;

    public MainWindowViewModel(
        PortableStorageService storage,
        LogService logService,
        ProviderStoreService providerStore,
        ProviderRouterService router,
        StartupPreflightService preflightService,
        WorkspaceService workspaceService,
        SessionStoreService sessionStore,
        McpConfigService mcpConfigService,
        McpRuntimeManager mcpRuntimeManager,
        ToolApprovalCoordinator approvalCoordinator,
        AgentOrchestratorService orchestrator,
        UsageCostService usageCostService,
        GitHubUpdateService updateService)
    {
        _storage = storage;
        _logService = logService;
        _providerStore = providerStore;
        _preflightService = preflightService;
        _mcpRuntimeManager = mcpRuntimeManager;
        _approvalCoordinator = approvalCoordinator;

        CurrentSettings = _storage.LoadSettings();
        IsLogDrawerOpen = CurrentSettings.ShowLiveLogsDrawer;

        Providers = new ProvidersViewModel(providerStore, router, ShowToast, OnProvidersChanged);
        Parameters = new ParametersViewModel(CurrentSettings, SaveSettings, ShowToast);
        McpTools = new McpToolsViewModel(mcpConfigService, mcpRuntimeManager, ShowToast);
        Settings = new SettingsViewModel(
            CurrentSettings,
            storage,
            updateService,
            SaveSettings,
            ShowToast,
            (t, m, k, force) => NotifyDesktop?.Invoke(t, m, k, force),
            OnUpdateCheckCompleted,
            () => RequestWindowClose?.Invoke(),
            () => AnimationPreferencesChanged?.Invoke());

        Chat = new ChatViewModel(
            CurrentSettings,
            storage,
            providerStore,
            sessionStore,
            workspaceService,
            orchestrator,
            approvalCoordinator,
            usageCostService,
            logService,
            SaveSettings,
            ShowToast,
            (t, m, k, force) => NotifyDesktop?.Invoke(t, m, k, force),
            OpenConfirmModal,
            OpenSettingsModal,
            OpenAboutModal);

        _logService.EntryAdded += OnLogEntryAdded;
        _logService.EntriesCleared += OnLogsCleared;
    }

    public AppSettings CurrentSettings { get; }
    public ChatViewModel Chat { get; }
    public ProvidersViewModel Providers { get; }
    public ParametersViewModel Parameters { get; }
    public McpToolsViewModel McpTools { get; }
    public SettingsViewModel Settings { get; }

    public ObservableCollection<LogEntry> FilteredLogs { get; } = [];
    public ObservableCollection<ToastNotificationItem> Toasts { get; } = [];
    public string[] LogLevelOptions { get; } = ["ALL", "DBG", "INF", "WRN", "ERR"];

    // Platform delegates di-wire oleh MainWindow.axaml.cs
    public Func<string, Task>? CopyToClipboardAsync
    {
        get => Chat.CopyToClipboardAsync;
        set => Chat.CopyToClipboardAsync = value;
    }
    public Func<Task<string?>>? PickFolderDialogAsync
    {
        get => Chat.PickFolderDialogAsync;
        set => Chat.PickFolderDialogAsync = value;
    }
    public Func<Task<IReadOnlyList<string>>>? PickContextFilesDialogAsync
    {
        get => Chat.PickContextFilesDialogAsync;
        set => Chat.PickContextFilesDialogAsync = value;
    }
    public Func<Task<IReadOnlyList<string>>>? PickImageFilesDialogAsync
    {
        get => Chat.PickImageFilesDialogAsync;
        set => Chat.PickImageFilesDialogAsync = value;
    }
    public Func<string, string, string, Task<string?>>? SaveTextFileDialogAsync
    {
        get => Chat.SaveTextFileDialogAsync;
        set => Chat.SaveTextFileDialogAsync = value;
    }
    public Action<string, string, DesktopNotificationKind, bool>? NotifyDesktop { get; set; }
    public Action? RequestWindowClose { get; set; }
    public Action? AnimationPreferencesChanged { get; set; }

    public bool EffectiveAnimationsEnabled => UiAnimationPolicy.ResolveEffectiveAnimationsEnabled(
        CurrentSettings.ForceSmoothAnimations,
        CurrentSettings.ReducedMotion,
        UiAnimationPolicy.IsWindowsClientAreaAnimationEnabled());

    // Titlebar & Window State
    [ObservableProperty] private bool _isMaximized;
    [ObservableProperty] private bool _isLogDrawerOpen;
    [ObservableProperty] private string _logLevelFilter = "ALL";
    [ObservableProperty] private string _logSearchQuery = string.Empty;

    // Preflight status
    [ObservableProperty] private StartupPreflightStatus _preflightStatus = StartupPreflightStatus.ProviderMissing;
    [ObservableProperty] private string _preflightBadgeText = "Checking...";
    [ObservableProperty] private PreflightCheckResult _preflightResult = new();
    [ObservableProperty] private bool _isCheckingPreflight;

    // App Update badge
    [ObservableProperty] private bool _isAppUpdateAvailable;
    [ObservableProperty] private string _appUpdateBadgeText = string.Empty;

    // Modals
    [ObservableProperty] private bool _isSettingsModalOpen;
    [ObservableProperty] private string _activeSettingsTab = "General"; // General | Providers | Parameters | Mcp
    [ObservableProperty] private bool _isSetupModalOpen;
    [ObservableProperty] private bool _isAboutModalOpen;
    [ObservableProperty] private bool _isConfirmModalOpen;
    [ObservableProperty] private string _confirmModalTitle = string.Empty;
    [ObservableProperty] private string _confirmModalMessage = string.Empty;

    public string AppVersionDisplay => $"v{AppVersionInfo.CurrentVersion}";
    public string AboutSubtitleDisplay => $"v{AppVersionInfo.CurrentVersion} · .NET 10 + Avalonia UI 12 · Zero WebView2";
    public string PowerShellStatusDisplay => PreflightResult.PowerShell7Available
        ? "Available (pwsh)"
        : "Fallback (PowerShell 5.1)";
    public string AppFolderPath => _storage.BaseDirectory;
    public string DataFolderPath => _storage.DataDirectory;

    public bool HasAnyModalOpen =>
        IsSettingsModalOpen || IsSetupModalOpen || IsAboutModalOpen || IsConfirmModalOpen;

    partial void OnLogLevelFilterChanged(string value) => RebuildFilteredLogs();
    partial void OnLogSearchQueryChanged(string value) => RebuildFilteredLogs();
    partial void OnPreflightResultChanged(PreflightCheckResult value) => OnPropertyChanged(nameof(PowerShellStatusDisplay));

    public async Task InitializeAsync()
    {
        _logService.Info("App", $"APIDeskUI {AppVersionDisplay} started (portable data: {_storage.DataDirectory}).");
        Chat.Initialize();

        await RecheckPreflightAsync(openSetupIfNeeded: CurrentSettings.ShowSetupModalOnStartup);

        // Refresh MCP tools & cek update GitHub secara background (non-blocking)
        _ = Task.Run(async () =>
        {
            try
            {
                await _mcpRuntimeManager.RefreshAllEnabledServersAsync();
            }
            catch { }
        });

        if (CurrentSettings.AutoCheckUpdatesOnStartup)
        {
            _ = Settings.CheckForUpdatesAsync();
        }
    }

    public Task ShutdownAsync()
    {
        _approvalCoordinator.CancelAllPending();
        CurrentSettings.ShowLiveLogsDrawer = IsLogDrawerOpen;
        SaveSettings();
        return Task.CompletedTask;
    }

    [RelayCommand]
    public async Task RecheckPreflightAsync(bool openSetupIfNeeded = false)
    {
        if (IsCheckingPreflight) return;
        IsCheckingPreflight = true;
        try
        {
            var result = await _preflightService.CheckAsync(CurrentSettings);
            PreflightResult = result;
            PreflightStatus = result.Status;
            PreflightBadgeText = result.Status switch
            {
                StartupPreflightStatus.Ready => $"{result.ActiveProviderName} · Ready",
                StartupPreflightStatus.ReadyWithWarnings => $"{result.ActiveProviderName} · Ready",
                StartupPreflightStatus.ApiKeyMissing => "API Key Needed",
                _ => "Setup Provider"
            };

            Chat.UpdatePreflightStatus(result);

            if (openSetupIfNeeded && result.NeedsSetupModal)
            {
                IsSetupModalOpen = true;
            }
        }
        finally
        {
            IsCheckingPreflight = false;
        }
    }

    [RelayCommand]
    private void ToggleLogDrawer()
    {
        IsLogDrawerOpen = !IsLogDrawerOpen;
        CurrentSettings.ShowLiveLogsDrawer = IsLogDrawerOpen;
        SaveSettings();
    }

    [RelayCommand]
    private async Task CopyLogsAsync()
    {
        if (CopyToClipboardAsync is null) return;
        var text = string.Join(Environment.NewLine, FilteredLogs.Select(static l => l.FormatLine()));
        await CopyToClipboardAsync(text);
        ShowToast("Logs Copied", $"Copied {FilteredLogs.Count} log lines to clipboard.", ToastKind.Info);
    }

    [RelayCommand]
    private void ExportLogs()
    {
        var path = _logService.ExportLogs();
        ShowToast("Logs Exported", $"Saved redacted logs to {Path.GetFileName(path)}.", ToastKind.Success);
    }

    [RelayCommand]
    private void ClearLogs() => _logService.Clear();

    [RelayCommand]
    private void OpenSettingsModal(string? tabName)
    {
        CloseAllModals();
        ActiveSettingsTab = string.IsNullOrWhiteSpace(tabName) ? "General" : tabName;
        Settings.LoadFromSettings();
        Parameters.LoadFromSettings();
        Providers.ReloadProfiles();
        McpTools.ReloadServers();
        IsSettingsModalOpen = true;
    }

    [RelayCommand]
    private void SelectSettingsTab(string? tabName)
    {
        if (!string.IsNullOrWhiteSpace(tabName))
        {
            ActiveSettingsTab = tabName;
        }
    }

    [RelayCommand]
    private void CloseSettingsModal() => IsSettingsModalOpen = false;

    [RelayCommand]
    private void OpenSetupModal()
    {
        CloseAllModals();
        IsSetupModalOpen = true;
    }

    [RelayCommand]
    private void CloseSetupModal() => IsSetupModalOpen = false;

    [RelayCommand]
    private void QuickCreateTemplateAndOpenSettings(string? templateId)
    {
        IsSetupModalOpen = false;
        Providers.CreateProfileFromTemplateCommand.Execute(templateId);
        OpenSettingsModal("Providers");
    }

    [RelayCommand]
    private void OpenAboutModal()
    {
        CloseAllModals();
        IsAboutModalOpen = true;
    }

    [RelayCommand]
    private void CloseAboutModal() => IsAboutModalOpen = false;

    [RelayCommand]
    private void OpenUpdateSettings() => OpenSettingsModal("General");

    [RelayCommand]
    private void ConfirmModalAccept()
    {
        var action = _pendingConfirmAction;
        _pendingConfirmAction = null;
        IsConfirmModalOpen = false;
        action?.Invoke();
    }

    [RelayCommand]
    private void ConfirmModalCancel()
    {
        _pendingConfirmAction = null;
        IsConfirmModalOpen = false;
    }

    [RelayCommand]
    private void CloseAllModals()
    {
        IsSettingsModalOpen = false;
        IsSetupModalOpen = false;
        IsAboutModalOpen = false;
        IsConfirmModalOpen = false;
        _pendingConfirmAction = null;
    }

    [RelayCommand]
    private void DismissToast(string? id)
    {
        var item = Toasts.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));
        if (item is not null)
        {
            Toasts.Remove(item);
        }
    }

    [RelayCommand]
    private void OpenExternalLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("Open Link Failed", ex.Message, ToastKind.Error);
        }
    }

    private void OpenConfirmModal(string title, string message, Action onConfirm)
    {
        ConfirmModalTitle = title;
        ConfirmModalMessage = message;
        _pendingConfirmAction = onConfirm;
        IsConfirmModalOpen = true;
    }

    private void OnProvidersChanged()
    {
        Chat.RefreshProvidersAndPresets();
        _ = RecheckPreflightAsync(openSetupIfNeeded: false);
    }

    private void OnUpdateCheckCompleted(AppUpdateCheckResult result)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsAppUpdateAvailable = result.UpdateAvailable;
            AppUpdateBadgeText = result.UpdateAvailable ? $"Update v{result.LatestVersion}" : string.Empty;
        });
    }

    private void SaveSettings() => _storage.SaveSettings(CurrentSettings);

    public void ShowToast(string title, string message, ToastKind kind = ToastKind.Info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var toast = new ToastNotificationItem
            {
                Title = title,
                Message = SecretMasker.Mask(message),
                Kind = kind
            };
            Toasts.Add(toast);
            while (Toasts.Count > 4)
            {
                Toasts.RemoveAt(0);
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(4200);
                Dispatcher.UIThread.Post(() => Toasts.Remove(toast));
            });
        });
    }

    private void OnLogEntryAdded(LogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (MatchesLogFilter(entry))
            {
                FilteredLogs.Add(entry);
                while (FilteredLogs.Count > 600)
                {
                    FilteredLogs.RemoveAt(0);
                }
            }
        });
    }

    private void OnLogsCleared() => Dispatcher.UIThread.Post(FilteredLogs.Clear);

    private void RebuildFilteredLogs()
    {
        FilteredLogs.Clear();
        foreach (var entry in _logService.GetEntries())
        {
            if (MatchesLogFilter(entry))
            {
                FilteredLogs.Add(entry);
            }
        }
    }

    private bool MatchesLogFilter(LogEntry entry)
    {
        if (!string.Equals(LogLevelFilter, "ALL", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.LevelTag, LogLevelFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(LogSearchQuery))
        {
            var q = LogSearchQuery.Trim();
            return entry.Message.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                   entry.Source.Contains(q, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }
}
