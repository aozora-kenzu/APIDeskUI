using System.Diagnostics;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// Mengelola pengaturan umum, notifikasi native Windows, dan pengecekan + self-update SHA-256 APIDeskUI
public sealed partial class SettingsViewModel : ObservableObject
{
    private const string RepoOwner = "aozora-kenzu";
    private const string RepoName = "APIDeskUI";

    private readonly AppSettings _settings;
    private readonly PortableStorageService _storage;
    private readonly GitHubUpdateService _updateService;
    private readonly Action _saveSettings;
    private readonly Action<string, string, ToastKind> _notifyToast;
    private readonly Action<string, string, DesktopNotificationKind, bool> _dispatchDesktopNotification;
    private readonly Action<AppUpdateCheckResult> _onUpdateResultChanged;
    private readonly Action _requestAppExit;
    private readonly Action? _onAnimationSettingsChanged;

    private AppUpdateCheckResult? _latestUpdateResult;
    private bool _isLoadingSettings;

    public SettingsViewModel(
        AppSettings settings,
        PortableStorageService storage,
        GitHubUpdateService updateService,
        Action saveSettings,
        Action<string, string, ToastKind> notifyToast,
        Action<string, string, DesktopNotificationKind, bool> dispatchDesktopNotification,
        Action<AppUpdateCheckResult> onUpdateResultChanged,
        Action requestAppExit,
        Action? onAnimationSettingsChanged = null)
    {
        _settings = settings;
        _storage = storage;
        _updateService = updateService;
        _saveSettings = saveSettings;
        _notifyToast = notifyToast;
        _dispatchDesktopNotification = dispatchDesktopNotification;
        _onUpdateResultChanged = onUpdateResultChanged;
        _requestAppExit = requestAppExit;
        _onAnimationSettingsChanged = onAnimationSettingsChanged;

        ReleaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
        LoadFromSettings();
    }

    public AgentMode[] AgentModeOptions { get; } = Enum.GetValues<AgentMode>();
    public ToolApprovalPolicy[] ApprovalPolicyOptions { get; } = Enum.GetValues<ToolApprovalPolicy>();

    [ObservableProperty] private AgentMode _defaultAgentMode = AgentMode.Agent;
    [ObservableProperty] private ToolApprovalPolicy _approvalPolicy = ToolApprovalPolicy.AskEveryTime;
    [ObservableProperty] private bool _showSetupModalOnStartup = true;
    [ObservableProperty] private bool _enableDesktopNotifications = true;
    [ObservableProperty] private bool _enableNotificationSound = true;
    [ObservableProperty] private bool _notifyOnlyWhenUnfocused = true;
    [ObservableProperty] private bool _autoCheckUpdatesOnStartup = true;
    [ObservableProperty] private bool _forceSmoothAnimations = true;
    [ObservableProperty] private bool _reducedMotion;

    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private bool _isApplyingUpdate;
    [ObservableProperty] private bool _canSelfUpdate;
    [ObservableProperty] private string _updateStatusMessage = $"Current version: v{AppVersionInfo.CurrentVersion}";
    [ObservableProperty] private string _releaseUrl = string.Empty;

    public string CurrentVersionDisplay => $"v{AppVersionInfo.CurrentVersion}";
    public string AppDirectoryPath => _storage.BaseDirectory;
    public string DataDirectoryPath => _storage.DataDirectory;
    public string AnimationStatusDisplay => UiAnimationPolicy.DescribeEffectiveMode(
        ForceSmoothAnimations,
        ReducedMotion,
        UiAnimationPolicy.IsWindowsClientAreaAnimationEnabled());

    public void RefreshAnimationStatus() => OnPropertyChanged(nameof(AnimationStatusDisplay));

    partial void OnForceSmoothAnimationsChanged(bool value)
    {
        if (_isLoadingSettings)
        {
            OnPropertyChanged(nameof(AnimationStatusDisplay));
            return;
        }

        _isLoadingSettings = true;
        try
        {
            if (value && ReducedMotion)
            {
                ReducedMotion = false;
            }

            UiAnimationPolicy.ApplyForceSmoothToggle(_settings, value);
        }
        finally
        {
            _isLoadingSettings = false;
        }

        _saveSettings();
        OnPropertyChanged(nameof(AnimationStatusDisplay));
        _onAnimationSettingsChanged?.Invoke();
    }

    partial void OnReducedMotionChanged(bool value)
    {
        if (_isLoadingSettings)
        {
            OnPropertyChanged(nameof(AnimationStatusDisplay));
            return;
        }

        _isLoadingSettings = true;
        try
        {
            if (value && ForceSmoothAnimations)
            {
                ForceSmoothAnimations = false;
            }

            UiAnimationPolicy.ApplyReducedMotionToggle(_settings, value);
        }
        finally
        {
            _isLoadingSettings = false;
        }

        _saveSettings();
        OnPropertyChanged(nameof(AnimationStatusDisplay));
        _onAnimationSettingsChanged?.Invoke();
    }

    public void LoadFromSettings()
    {
        _isLoadingSettings = true;
        try
        {
            UiAnimationPolicy.NormalizeSettings(_settings);
            DefaultAgentMode = _settings.DefaultAgentMode;
            ApprovalPolicy = _settings.ApprovalPolicy;
            ShowSetupModalOnStartup = _settings.ShowSetupModalOnStartup;
            EnableDesktopNotifications = _settings.EnableDesktopNotifications;
            EnableNotificationSound = _settings.EnableNotificationSound;
            NotifyOnlyWhenUnfocused = _settings.NotifyOnlyWhenUnfocused;
            AutoCheckUpdatesOnStartup = _settings.AutoCheckUpdatesOnStartup;
            ForceSmoothAnimations = _settings.ForceSmoothAnimations;
            ReducedMotion = _settings.ReducedMotion;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        OnPropertyChanged(nameof(AnimationStatusDisplay));
    }

    [RelayCommand]
    private void SaveGeneralSettings()
    {
        SaveGeneralSettingsSilent();
        _onAnimationSettingsChanged?.Invoke();
        _notifyToast("Settings Saved", "General preferences saved to data/settings.json.", ToastKind.Success);
    }

    [RelayCommand]
    private void TestNotification()
    {
        SaveGeneralSettingsSilent();
        _dispatchDesktopNotification(
            "APIDeskUI Notification Test",
            "Native Windows notification and embedded WAV chime are working.",
            DesktopNotificationKind.Completed,
            true);
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            _storage.EnsureDirectories();
            Process.Start(new ProcessStartInfo
            {
                FileName = _storage.DataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifyToast("Open Folder Failed", ex.Message, ToastKind.Error);
        }
    }

    [RelayCommand]
    public async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || IsApplyingUpdate)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdateStatusMessage = "Checking GitHub Releases...";
        try
        {
            var result = await _updateService.CheckForUpdatesAsync(AppVersionInfo.CurrentVersion);
            _latestUpdateResult = result;
            CanSelfUpdate = result.CanSelfUpdate;
            UpdateStatusMessage = result.Message;
            if (!string.IsNullOrWhiteSpace(result.ReleaseUrl))
            {
                ReleaseUrl = result.ReleaseUrl;
            }

            _onUpdateResultChanged(result);
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private async Task UpdateAndRestartAsync()
    {
        if (_latestUpdateResult is null || !_latestUpdateResult.CanSelfUpdate || IsApplyingUpdate)
        {
            return;
        }

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
        {
            _notifyToast("Self-Update Unavailable", "Could not locate running executable path.", ToastKind.Error);
            return;
        }

        IsApplyingUpdate = true;
        try
        {
            var updatesDir = Path.Combine(_storage.DataDirectory, "updates");
            var progress = new Progress<string>(msg => UpdateStatusMessage = msg);
            var staged = await _updateService.DownloadAndVerifyUpdateAsync(_latestUpdateResult, updatesDir, progress);

            UpdateStatusMessage = "Applying update and restarting...";
            // Lepaskan single-instance mutex sebelum meluncurkan updater agar proses baru tidak terblokir
            Program.ReleaseSingleInstanceLock();
            GitHubUpdateService.LaunchSelfReplaceUpdater(updatesDir, Environment.ProcessId, currentExe, staged);
            _requestAppExit();
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = $"Update failed: {ex.Message}";
            _notifyToast("Update Failed", ex.Message, ToastKind.Error);
        }
        finally
        {
            IsApplyingUpdate = false;
        }
    }

    private void SaveGeneralSettingsSilent()
    {
        _settings.DefaultAgentMode = DefaultAgentMode;
        _settings.ApprovalPolicy = ApprovalPolicy;
        _settings.ShowSetupModalOnStartup = ShowSetupModalOnStartup;
        _settings.EnableDesktopNotifications = EnableDesktopNotifications;
        _settings.EnableNotificationSound = EnableNotificationSound;
        _settings.NotifyOnlyWhenUnfocused = NotifyOnlyWhenUnfocused;
        _settings.AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup;
        _settings.ForceSmoothAnimations = ForceSmoothAnimations;
        _settings.ReducedMotion = ReducedMotion;
        UiAnimationPolicy.NormalizeSettings(_settings);
        _saveSettings();
    }
}
