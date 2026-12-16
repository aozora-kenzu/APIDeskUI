using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Agent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// ViewModel utama workspace Chat: sidebar Projects/Chats, switcher Provider/Model, mode Agent/Chat-Only, popovers, approval gate, & streaming
public sealed partial class ChatViewModel : ObservableObject
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    private readonly AppSettings _settings;
    private readonly PortableStorageService _storage;
    private readonly ProviderStoreService _providerStore;
    private readonly SessionStoreService _sessionStore;
    private readonly WorkspaceService _workspaceService;
    private readonly AgentOrchestratorService _orchestrator;
    private readonly ToolApprovalCoordinator _approvalCoordinator;
    private readonly UsageCostService _usageCostService;
    private readonly LogService _logService;

    private readonly Action _saveSettings;
    private readonly Action<string, string, ToastKind> _notifyToast;
    private readonly Action<string, string, DesktopNotificationKind, bool> _notifyDesktop;
    private readonly Action<string, string, Action> _requestConfirmation;
    private readonly Action<string> _openSettingsTab;
    private readonly Action _openAboutModal;

    private ChatSessionRecord _activeSession = new();
    private CancellationTokenSource? _activeTurnCts;
    private WorkspaceInspectionInfo _workspaceInspection = new();

    public ChatViewModel(
        AppSettings settings,
        PortableStorageService storage,
        ProviderStoreService providerStore,
        SessionStoreService sessionStore,
        WorkspaceService workspaceService,
        AgentOrchestratorService orchestrator,
        ToolApprovalCoordinator approvalCoordinator,
        UsageCostService usageCostService,
        LogService logService,
        Action saveSettings,
        Action<string, string, ToastKind> notifyToast,
        Action<string, string, DesktopNotificationKind, bool> notifyDesktop,
        Action<string, string, Action> requestConfirmation,
        Action<string> openSettingsTab,
        Action openAboutModal)
    {
        _settings = settings;
        _storage = storage;
        _providerStore = providerStore;
        _sessionStore = sessionStore;
        _workspaceService = workspaceService;
        _orchestrator = orchestrator;
        _approvalCoordinator = approvalCoordinator;
        _usageCostService = usageCostService;
        _logService = logService;
        _saveSettings = saveSettings;
        _notifyToast = notifyToast;
        _notifyDesktop = notifyDesktop;
        _requestConfirmation = requestConfirmation;
        _openSettingsTab = openSettingsTab;
        _openAboutModal = openAboutModal;

        _approvalCoordinator.ApprovalRequested += OnToolApprovalRequested;

        ActiveMode = _settings.DefaultAgentMode;
        ApprovalPolicy = _settings.ApprovalPolicy;
        LoadSessionParameters(_settings.DefaultParameters);
    }

    public event Action? ScrollToBottomRequested;

    // Platform delegates dari MainWindow
    public Func<Task<string?>>? PickFolderDialogAsync { get; set; }
    public Func<Task<IReadOnlyList<string>>>? PickContextFilesDialogAsync { get; set; }
    public Func<Task<IReadOnlyList<string>>>? PickImageFilesDialogAsync { get; set; }
    public Func<string, string, string, Task<string?>>? SaveTextFileDialogAsync { get; set; }
    public Func<string, Task>? CopyToClipboardAsync { get; set; }

    // Koleksi UI
    public ObservableCollection<ProjectTreeGroupViewModel> ProjectGroups { get; } = [];
    public ObservableCollection<ChatSessionSummary> StandaloneSessions { get; } = [];
    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];
    public ObservableCollection<AttachedFileItemViewModel> AttachedFiles { get; } = [];
    public ObservableCollection<ProviderProfile> AvailableProviders { get; } = [];
    public ObservableCollection<ModelDescriptor> AvailableModels { get; } = [];
    public ObservableCollection<string> AllowedDirectories { get; } = [];
    public ObservableCollection<SystemPromptPreset> PromptPresets { get; } = [];

    public AgentMode[] ModeOptions { get; } = Enum.GetValues<AgentMode>();
    public ToolApprovalPolicy[] ApprovalPolicyOptions { get; } = Enum.GetValues<ToolApprovalPolicy>();
    public ReasoningEffortLevel[] ReasoningOptions { get; } = Enum.GetValues<ReasoningEffortLevel>();

    // Sidebar & Session state
    [ObservableProperty] private bool _isSidebarOpen = true;
    [ObservableProperty] private string _sidebarSearchQuery = string.Empty;
    [ObservableProperty] private string _activeSessionId = string.Empty;
    [ObservableProperty] private string _sessionTitle = "New Session";
    [ObservableProperty] private bool _isRenamingTitle;
    [ObservableProperty] private string _renameTitleDraft = string.Empty;

    // Active Workspace
    [ObservableProperty] private string _activeWorkspacePath = string.Empty;
    [ObservableProperty] private string _activeWorkspaceName = "No Workspace";
    [ObservableProperty] private string _activeGitBranch = string.Empty;
    [ObservableProperty] private bool _hasActiveWorkspace;
    [ObservableProperty] private bool _hasGitBranch;

    // Active Provider & Model
    [ObservableProperty] private ProviderProfile? _selectedProvider;
    [ObservableProperty] private ModelDescriptor? _selectedModel;
    [ObservableProperty] private string _customModelOverride = string.Empty;

    // Mode Agent / Chat-Only & Composer
    [ObservableProperty] private AgentMode _activeMode = AgentMode.Agent;
    [ObservableProperty] private ToolApprovalPolicy _approvalPolicy = ToolApprovalPolicy.AskEveryTime;
    [ObservableProperty] private string _promptInput = string.Empty;
    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private string _generatingStatusText = string.Empty;
    [ObservableProperty] private bool _isDragOver;

    // Preflight Banner
    [ObservableProperty] private bool _showPreflightBanner;
    [ObservableProperty] private string _preflightBannerText = string.Empty;

    // Interactive Tool Approval
    [ObservableProperty] private PendingApprovalViewModel? _pendingApproval;

    // Popovers
    [ObservableProperty] private bool _isAttachmentsPopoverOpen;
    [ObservableProperty] private bool _isPermissionsPopoverOpen;
    [ObservableProperty] private bool _isParametersPopoverOpen;
    [ObservableProperty] private bool _isUsagePopoverOpen;

    // Quick Session Parameters
    [ObservableProperty] private SystemPromptPreset? _sessionPromptPreset;
    [ObservableProperty] private double _sessionTemperature = 0.3;
    [ObservableProperty] private int _sessionMaxTokens = 4096;
    [ObservableProperty] private ReasoningEffortLevel _sessionReasoningEffort = ReasoningEffortLevel.Off;
    [ObservableProperty] private int _sessionMaxAgentSteps = 25;

    // Usage & Cost display
    [ObservableProperty] private TokenUsageRecord _sessionUsage = new();
    [ObservableProperty] private UsageSummaryStats _ledgerSummary = new();

    public bool HasMessages => Messages.Count > 0;
    public bool IsEmptyState => Messages.Count == 0;
    public bool HasPendingApproval => PendingApproval is not null;
    public bool HasAnyComposerPopoverOpen =>
        IsAttachmentsPopoverOpen || IsPermissionsPopoverOpen || IsParametersPopoverOpen || IsUsagePopoverOpen;

    public bool IsAgentMode => ActiveMode == AgentMode.Agent;
    public bool IsChatOnlyMode => ActiveMode == AgentMode.ChatOnly;

    public string ActiveModeLabel => ActiveMode == AgentMode.Agent ? "Agent" : "Chat-Only";
    public string PermissionButtonLabel => ApprovalPolicy switch
    {
        ToolApprovalPolicy.AutoApproveReadOnly => "Read-Only Auto",
        ToolApprovalPolicy.AutoApproveWorkspace => "Workspace Auto",
        _ => "Ask Every Time"
    };

    public string SessionUsageBadgeText
    {
        get
        {
            if (SessionUsage.TotalTokens <= 0)
            {
                return "0 tok";
            }

            var costPart = SessionUsage.EstimatedCostUsd > 0m ? $" · ${SessionUsage.EstimatedCostUsd:F4}" : string.Empty;
            return $"{FormatCompactTokens(SessionUsage.TotalTokens)} tok{costPart}";
        }
    }

    public string SessionUsageDetailDisplay =>
        $"Cached Input: {SessionUsage.CachedInputTokens:N0} · Reasoning: {SessionUsage.ReasoningTokens:N0}";

    public string TodayUsageDisplay =>
        $"{LedgerSummary.Today.InputTokens:N0} in / {LedgerSummary.Today.OutputTokens:N0} out · ${LedgerSummary.Today.EstimatedCostUsd:F4} ({LedgerSummary.RequestsToday} req)";

    public string MonthUsageDisplay =>
        $"{LedgerSummary.ThisMonth.InputTokens:N0} in / {LedgerSummary.ThisMonth.OutputTokens:N0} out · ${LedgerSummary.ThisMonth.EstimatedCostUsd:F4} ({LedgerSummary.RequestsThisMonth} req)";

    public string AllTimeUsageDisplay =>
        $"{LedgerSummary.AllTime.TotalTokens:N0} total tokens · ${LedgerSummary.AllTime.EstimatedCostUsd:F4}";

    partial void OnPendingApprovalChanged(PendingApprovalViewModel? value) => OnPropertyChanged(nameof(HasPendingApproval));

    partial void OnActiveModeChanged(AgentMode value)
    {
        OnPropertyChanged(nameof(IsAgentMode));
        OnPropertyChanged(nameof(IsChatOnlyMode));
        OnPropertyChanged(nameof(ActiveModeLabel));
        _activeSession.Mode = value;
    }

    partial void OnApprovalPolicyChanged(ToolApprovalPolicy value)
    {
        OnPropertyChanged(nameof(PermissionButtonLabel));
        _settings.ApprovalPolicy = value;
        _saveSettings();
    }

    partial void OnSidebarSearchQueryChanged(string value) => RebuildSidebarLists();

    partial void OnSelectedProviderChanged(ProviderProfile? value)
    {
        AvailableModels.Clear();
        if (value is null)
        {
            SelectedModel = null;
            return;
        }

        _settings.ActiveProviderProfileId = value.Id;
        foreach (var m in value.Models)
        {
            AvailableModels.Add(m);
        }

        var preferredModel = AvailableModels.FirstOrDefault(m => string.Equals(m.Id, _settings.ActiveModelId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableModels.FirstOrDefault(m => string.Equals(m.Id, value.DefaultModel, StringComparison.OrdinalIgnoreCase))
            ?? AvailableModels.FirstOrDefault();

        SelectedModel = preferredModel;
        CustomModelOverride = preferredModel?.Id ?? value.DefaultModel;
        _saveSettings();
    }

    partial void OnSelectedModelChanged(ModelDescriptor? value)
    {
        if (value is not null)
        {
            CustomModelOverride = value.Id;
            _settings.ActiveModelId = value.Id;
            _activeSession.Model = value.Id;
            _saveSettings();
        }
    }

    partial void OnIsAttachmentsPopoverOpenChanged(bool value) => OnPropertyChanged(nameof(HasAnyComposerPopoverOpen));
    partial void OnIsPermissionsPopoverOpenChanged(bool value) => OnPropertyChanged(nameof(HasAnyComposerPopoverOpen));
    partial void OnIsParametersPopoverOpenChanged(bool value) => OnPropertyChanged(nameof(HasAnyComposerPopoverOpen));
    partial void OnIsUsagePopoverOpenChanged(bool value) => OnPropertyChanged(nameof(HasAnyComposerPopoverOpen));

    public void Initialize()
    {
        RefreshProvidersAndPresets();
        RefreshAllowedDirectories();
        RefreshUsageSummary();

        // Pulihkan workspace aktif terakhir bila masih ada
        var savedWs = _settings.Workspaces.FirstOrDefault(w => string.Equals(w.Id, _settings.ActiveWorkspaceId, StringComparison.Ordinal));
        if (savedWs is not null && Directory.Exists(savedWs.FolderPath))
        {
            SetActiveWorkspace(savedWs.FolderPath, startNewSession: false);
        }

        RebuildSidebarLists();

        // Muat sesi terakhir atau buat sesi baru
        var recent = _sessionStore.ListSessions().FirstOrDefault();
        if (recent is not null)
        {
            LoadSessionById(recent.Id);
        }
        else
        {
            StartNewChatInternal(ActiveWorkspacePath);
        }
    }

    public void RefreshProvidersAndPresets()
    {
        var previousProviderId = SelectedProvider?.Id ?? _settings.ActiveProviderProfileId;
        AvailableProviders.Clear();
        foreach (var p in _providerStore.LoadProfiles().Where(static p => p.Enabled))
        {
            AvailableProviders.Add(p);
        }

        SelectedProvider = AvailableProviders.FirstOrDefault(p => string.Equals(p.Id, previousProviderId, StringComparison.Ordinal))
            ?? AvailableProviders.FirstOrDefault();

        PromptPresets.Clear();
        foreach (var preset in _settings.SystemPromptPresets)
        {
            PromptPresets.Add(preset);
        }

        SessionPromptPreset ??= PromptPresets.FirstOrDefault(p => string.Equals(p.Id, _settings.DefaultParameters.SystemPromptPresetId, StringComparison.Ordinal))
            ?? PromptPresets.FirstOrDefault();
    }

    public void RefreshAllowedDirectories()
    {
        AllowedDirectories.Clear();
        foreach (var dir in _settings.AdditionalDirectories)
        {
            AllowedDirectories.Add(dir);
        }
    }

    public void RefreshUsageSummary()
    {
        LedgerSummary = _usageCostService.GetSummary();
        OnPropertyChanged(nameof(SessionUsageBadgeText));
        OnPropertyChanged(nameof(SessionUsageDetailDisplay));
        OnPropertyChanged(nameof(TodayUsageDisplay));
        OnPropertyChanged(nameof(MonthUsageDisplay));
        OnPropertyChanged(nameof(AllTimeUsageDisplay));
    }

    public void UpdatePreflightStatus(PreflightCheckResult result)
    {
        ShowPreflightBanner = result.NeedsSetupModal;
        PreflightBannerText = result.SummaryMessage;
    }

    public void CloseComposerPopovers()
    {
        IsAttachmentsPopoverOpen = false;
        IsPermissionsPopoverOpen = false;
        IsParametersPopoverOpen = false;
        IsUsagePopoverOpen = false;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void CollapseAllProjects()
    {
        foreach (var group in ProjectGroups)
        {
            group.IsExpanded = false;
        }
    }

    [RelayCommand]
    private void SetAgentMode(string? modeName)
    {
        if (Enum.TryParse<AgentMode>(modeName, ignoreCase: true, out var parsed))
        {
            ActiveMode = parsed;
        }
    }

    [RelayCommand]
    private void ToggleAgentMode() =>
        ActiveMode = ActiveMode == AgentMode.Agent ? AgentMode.ChatOnly : AgentMode.Agent;

    [RelayCommand]
    private void ToggleAttachmentsPopover()
    {
        var next = !IsAttachmentsPopoverOpen;
        CloseComposerPopovers();
        IsAttachmentsPopoverOpen = next;
    }

    [RelayCommand]
    private void TogglePermissionsPopover()
    {
        var next = !IsPermissionsPopoverOpen;
        CloseComposerPopovers();
        IsPermissionsPopoverOpen = next;
    }

    [RelayCommand]
    private void ToggleParametersPopover()
    {
        var next = !IsParametersPopoverOpen;
        CloseComposerPopovers();
        IsParametersPopoverOpen = next;
    }

    [RelayCommand]
    private void ToggleUsagePopover()
    {
        var next = !IsUsagePopoverOpen;
        CloseComposerPopovers();
        if (next)
        {
            RefreshUsageSummary();
        }
        IsUsagePopoverOpen = next;
    }

    [RelayCommand]
    private void OpenProvidersSettings() => _openSettingsTab("Providers");

    [RelayCommand]
    private void OpenGeneralSettings() => _openSettingsTab("General");

    [RelayCommand]
    private void OpenAbout() => _openAboutModal();

    [RelayCommand]
    private void DismissPreflightBanner() => ShowPreflightBanner = false;

    [RelayCommand]
    private void NewStandaloneChat()
    {
        if (IsGenerating) return;
        SetActiveWorkspace(string.Empty, startNewSession: false);
        StartNewChatInternal(string.Empty);
    }

    [RelayCommand]
    private void NewProjectChat(ProjectTreeGroupViewModel? group)
    {
        if (IsGenerating || group is null) return;
        group.IsExpanded = true;
        SetActiveWorkspace(group.FolderPath, startNewSession: false);
        StartNewChatInternal(group.FolderPath);
    }

    [RelayCommand]
    private async Task AddProjectWorkspaceAsync()
    {
        if (PickFolderDialogAsync is null) return;
        var folder = await PickFolderDialogAsync();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        _workspaceService.AddOrUpdateWorkspace(_settings, folder);
        _saveSettings();
        SetActiveWorkspace(folder, startNewSession: false);
        RebuildSidebarLists();

        var grp = ProjectGroups.FirstOrDefault(g => string.Equals(g.FolderPath, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase));
        if (grp is not null)
        {
            grp.IsExpanded = true;
        }

        _notifyToast("Project Added", $"Workspace '{Path.GetFileName(folder)}' is now active.", ToastKind.Success);
    }

    [RelayCommand]
    private void RemoveProjectWorkspace(ProjectTreeGroupViewModel? group)
    {
        if (group is null) return;
        _requestConfirmation(
            "Remove Project",
            $"Remove '{group.Name}' from sidebar Projects? (Files on disk and saved chat sessions are untouched.)",
            () =>
            {
                _settings.Workspaces.RemoveAll(w => string.Equals(w.Id, group.Workspace.Id, StringComparison.Ordinal));
                if (string.Equals(_settings.ActiveWorkspaceId, group.Workspace.Id, StringComparison.Ordinal))
                {
                    _settings.ActiveWorkspaceId = string.Empty;
                    SetActiveWorkspace(string.Empty, startNewSession: false);
                }
                _saveSettings();
                RebuildSidebarLists();
            });
    }

    [RelayCommand]
    private void SelectSession(ChatSessionSummary? summary)
    {
        if (summary is null || IsGenerating) return;
        LoadSessionById(summary.Id);
    }

    [RelayCommand]
    private void DeleteSession(ChatSessionSummary? summary)
    {
        if (summary is null || IsGenerating) return;
        _requestConfirmation(
            "Delete Session",
            $"Permanently delete chat session '{summary.Title}'?",
            () =>
            {
                _sessionStore.DeleteSession(summary.Id);
                if (string.Equals(ActiveSessionId, summary.Id, StringComparison.Ordinal))
                {
                    StartNewChatInternal(ActiveWorkspacePath);
                }
                RebuildSidebarLists();
                _notifyToast("Session Deleted", $"Deleted '{summary.Title}'.", ToastKind.Info);
            });
    }

    [RelayCommand]
    private void BeginRenameTitle()
    {
        RenameTitleDraft = SessionTitle;
        IsRenamingTitle = true;
    }

    [RelayCommand]
    private void CommitRenameTitle()
    {
        var clean = RenameTitleDraft.Trim();
        if (!string.IsNullOrWhiteSpace(clean))
        {
            SessionTitle = clean;
            _activeSession.Title = clean;
            PersistActiveSession();
            RebuildSidebarLists();
        }
        IsRenamingTitle = false;
    }

    [RelayCommand]
    private void CancelRenameTitle() => IsRenamingTitle = false;

    [RelayCommand]
    private void OpenWorkspaceInExplorer()
    {
        if (!HasActiveWorkspace || !Directory.Exists(ActiveWorkspacePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = ActiveWorkspacePath, UseShellExecute = true });
        }
        catch { }
    }

    [RelayCommand]
    private void OpenTerminalInWorkspace()
    {
        if (!HasActiveWorkspace || !Directory.Exists(ActiveWorkspacePath)) return;
        try
        {
            var shell = StartupPreflightService.ResolvePowerShell7Path() ?? "powershell.exe";
            Process.Start(new ProcessStartInfo
            {
                FileName = shell,
                WorkingDirectory = ActiveWorkspacePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifyToast("Open Terminal Failed", ex.Message, ToastKind.Error);
        }
    }

    [RelayCommand]
    private async Task AttachImagesAsync()
    {
        CloseComposerPopovers();
        if (PickImageFilesDialogAsync is null) return;
        var paths = await PickImageFilesDialogAsync();
        AddAttachedPaths(paths);
    }

    [RelayCommand]
    private async Task AttachContextFilesAsync()
    {
        CloseComposerPopovers();
        if (PickContextFilesDialogAsync is null) return;
        var paths = await PickContextFilesDialogAsync();
        AddAttachedPaths(paths);
    }

    public void AddAttachedPaths(IEnumerable<string> paths)
    {
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw))
            {
                continue;
            }

            string storedPath;
            try
            {
                // Salin file lampiran ke data/attachments/ agar sesi 100% portable tanpa path eksternal
                storedPath = _storage.CopyToPortableAttachments(raw);
            }
            catch (Exception ex)
            {
                _logService.Warning("Attachment", $"Failed to copy attachment '{Path.GetFileName(raw)}' to data/attachments: {ex.Message}");
                _notifyToast("Attachment Error", $"Could not copy '{Path.GetFileName(raw)}' into portable storage.", ToastKind.Error);
                continue;
            }

            if (AttachedFiles.Any(f => string.Equals(f.FullPath, storedPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var ext = Path.GetExtension(storedPath);
            AttachedFiles.Add(new AttachedFileItemViewModel
            {
                FullPath = storedPath,
                IsImage = ImageExtensions.Contains(ext)
            });
        }
    }

    [RelayCommand]
    private void RemoveAttachment(AttachedFileItemViewModel? item)
    {
        if (item is not null)
        {
            AttachedFiles.Remove(item);
        }
    }

    [RelayCommand]
    private async Task AddAllowedDirectoryAsync()
    {
        if (PickFolderDialogAsync is null) return;
        var dir = await PickFolderDialogAsync();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        var full = Path.GetFullPath(dir);
        if (!_settings.AdditionalDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            _settings.AdditionalDirectories.Add(full);
            _saveSettings();
            RefreshAllowedDirectories();
        }
    }

    [RelayCommand]
    private void RemoveAllowedDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        _settings.AdditionalDirectories.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));
        _saveSettings();
        RefreshAllowedDirectories();
    }

    [RelayCommand]
    private void ClearUsageLedger()
    {
        _usageCostService.ClearLedger();
        RefreshUsageSummary();
        _notifyToast("Usage Cleared", "Reset local usage & cost ledger.", ToastKind.Info);
    }

    [RelayCommand]
    private async Task ExportSessionMarkdownAsync()
    {
        if (Messages.Count == 0)
        {
            _notifyToast("Nothing to Export", "Start a conversation before exporting.", ToastKind.Warning);
            return;
        }

        SyncMessagesToActiveSession();
        var markdown = _sessionStore.ExportToMarkdown(_activeSession);

        if (SaveTextFileDialogAsync is not null)
        {
            var saved = await SaveTextFileDialogAsync($"{SanitizeExportName(SessionTitle)}.md", "Markdown (*.md)", markdown);
            if (!string.IsNullOrWhiteSpace(saved))
            {
                _notifyToast("Exported", $"Saved conversation to {Path.GetFileName(saved)}.", ToastKind.Success);
            }
        }
        else
        {
            var path = _sessionStore.ExportToMarkdownFile(_activeSession);
            _notifyToast("Exported", $"Saved to {path}.", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task CopyMessageTextAsync(ChatMessageViewModel? msg)
    {
        if (msg is null || CopyToClipboardAsync is null) return;
        await CopyToClipboardAsync(msg.Content);
        _notifyToast("Copied", "Message content copied to clipboard.", ToastKind.Info);
    }

    [RelayCommand]
    private void ApproveToolOnce()
    {
        if (PendingApproval is null) return;
        var id = PendingApproval.Prompt.RequestId;
        PendingApproval = null;
        _approvalCoordinator.TryComplete(id, ToolApprovalDecision.AllowOnce);
    }

    [RelayCommand]
    private void ApproveToolForSession()
    {
        if (PendingApproval is null) return;
        var id = PendingApproval.Prompt.RequestId;
        PendingApproval = null;
        _approvalCoordinator.TryComplete(id, ToolApprovalDecision.AllowAlwaysForSession);
    }

    [RelayCommand]
    private void DenyToolExecution()
    {
        if (PendingApproval is null) return;
        var id = PendingApproval.Prompt.RequestId;
        PendingApproval = null;
        _approvalCoordinator.TryComplete(id, ToolApprovalDecision.Deny);
    }

    [RelayCommand]
    private void StopGeneration()
    {
        _approvalCoordinator.CancelAllPending();
        PendingApproval = null;
        _activeTurnCts?.Cancel();
    }

    [RelayCommand]
    private async Task SendPromptAsync()
    {
        if (IsGenerating)
        {
            return;
        }

        var prompt = PromptInput.Trim();
        if (string.IsNullOrWhiteSpace(prompt) && AttachedFiles.Count == 0)
        {
            return;
        }

        if (SelectedProvider is null)
        {
            _notifyToast("No Provider Configured", "Configure a Custom API profile in Settings -> Providers & Models first.", ToastKind.Warning);
            _openSettingsTab("Providers");
            return;
        }

        var modelId = !string.IsNullOrWhiteSpace(CustomModelOverride)
            ? CustomModelOverride.Trim()
            : SelectedModel?.Id ?? SelectedProvider.DefaultModel;

        if (string.IsNullOrWhiteSpace(modelId))
        {
            _notifyToast("No Model Selected", "Enter or fetch a model ID for the active provider.", ToastKind.Warning);
            return;
        }

        if (SelectedProvider.RequiresApiKey && !_providerStore.HasApiKey(SelectedProvider.Id))
        {
            _notifyToast("API Key Missing", $"Add an API key for '{SelectedProvider.Name}' in Settings -> Providers & Models.", ToastKind.Warning);
            _openSettingsTab("Providers");
            return;
        }

        CloseComposerPopovers();

        var attachedPaths = AttachedFiles.Select(static f => f.FullPath).ToList();
        var llmAttachments = BuildLlmAttachments(attachedPaths);

        // Auto-title pada pesan pertama sesi
        if (Messages.Count == 0 && !string.IsNullOrWhiteSpace(prompt))
        {
            var firstLine = prompt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "New Session";
            SessionTitle = firstLine.Length > 48 ? firstLine[..48].Trim() + "..." : firstLine;
            _activeSession.Title = SessionTitle;
        }

        var userVm = new ChatMessageViewModel
        {
            Role = ChatRole.User,
            Content = prompt,
            Timestamp = DateTimeOffset.UtcNow
        };
        foreach (var p in attachedPaths)
        {
            userVm.AttachedFiles.Add(p);
        }
        userVm.DisplaySegments.Add(new ChatDisplaySegmentViewModel { Kind = ChatSegmentDisplayKind.Text, Text = prompt });

        Messages.Add(userVm);
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(IsEmptyState));

        PromptInput = string.Empty;
        AttachedFiles.Clear();

        var assistantVm = new ChatMessageViewModel
        {
            Role = ChatRole.Assistant,
            Timestamp = DateTimeOffset.UtcNow,
            IsStreaming = true
        };
        Messages.Add(assistantVm);
        ScrollToBottomRequested?.Invoke();

        // Bangun riwayat percakapan untuk adapter LLM
        var history = BuildConversationHistoryForLlm(llmAttachments);

        IsGenerating = true;
        GeneratingStatusText = ActiveMode == AgentMode.Agent ? "Starting agent turn..." : "Streaming response...";
        _activeTurnCts?.Dispose();
        _activeTurnCts = new CancellationTokenSource();

        try
        {
            var turnRequest = new AgentTurnRequest
            {
                SessionId = ActiveSessionId,
                Profile = SelectedProvider,
                ModelId = modelId,
                Mode = ActiveMode,
                ApprovalPolicy = ApprovalPolicy,
                Parameters = BuildCurrentTurnParameters(),
                WorkspacePath = ActiveWorkspacePath,
                AllowedDirectories = _settings.AdditionalDirectories.ToList(),
                WorkspaceInstructionsPreview = _workspaceInspection.InstructionsPreview,
                ConversationHistory = history
            };

            var callbacks = new AgentTurnCallbacks
            {
                OnTextDelta = delta => Dispatcher.UIThread.Post(() =>
                {
                    assistantVm.AppendTextDelta(delta);
                    ScrollToBottomRequested?.Invoke();
                }),
                OnThoughtDelta = delta => Dispatcher.UIThread.Post(() =>
                {
                    assistantVm.AppendThoughtDelta(delta);
                    ScrollToBottomRequested?.Invoke();
                }),
                OnToolStarted = toolEv => Dispatcher.UIThread.Post(() =>
                {
                    assistantVm.AddOrUpdateToolCall(toolEv);
                    ScrollToBottomRequested?.Invoke();
                }),
                OnToolUpdated = toolEv => Dispatcher.UIThread.Post(() =>
                {
                    assistantVm.AddOrUpdateToolCall(toolEv);
                }),
                OnUsageUpdated = usage => Dispatcher.UIThread.Post(() =>
                {
                    assistantVm.Usage = usage.Clone();
                }),
                OnStatusChanged = status => Dispatcher.UIThread.Post(() =>
                {
                    GeneratingStatusText = status;
                })
            };

            var result = await _orchestrator.RunTurnAsync(turnRequest, callbacks, _activeTurnCts.Token);

            assistantVm.IsStreaming = false;
            assistantVm.WorkedDurationSeconds = result.DurationSeconds;
            assistantVm.Usage = result.TotalUsage.TotalTokens > 0 ? result.TotalUsage.Clone() : assistantVm.Usage;

            if (!result.Success)
            {
                assistantVm.IsError = !result.WasCancelled;
                var msgText = result.WasCancelled
                    ? "\n\n*(Generation stopped by user.)*"
                    : $"\n\n**Error:** {result.ErrorMessage}";
                assistantVm.AppendTextDelta(msgText);

                if (!result.WasCancelled)
                {
                    _notifyDesktop("APIDeskUI Error", result.ErrorMessage ?? "Request failed.", DesktopNotificationKind.Error, false);
                }
            }
            else
            {
                _notifyDesktop(
                    "APIDeskUI Completed",
                    $"{SessionTitle} finished in {ActivityTreeBuilder.FormatDuration(result.DurationSeconds)}.",
                    DesktopNotificationKind.Completed,
                    false);
            }

            if (result.TotalUsage.TotalTokens > 0)
            {
                SessionUsage.Add(result.TotalUsage);
                _activeSession.TotalUsage = SessionUsage.Clone();
                RefreshUsageSummary();
            }

            PersistActiveSession();
            RebuildSidebarLists();
            ScrollToBottomRequested?.Invoke();
        }
        finally
        {
            PendingApproval = null;
            IsGenerating = false;
            GeneratingStatusText = string.Empty;
        }
    }

    private void OnToolApprovalRequested(ToolApprovalPrompt prompt)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PendingApproval = new PendingApprovalViewModel { Prompt = prompt };
            ScrollToBottomRequested?.Invoke();
            _notifyDesktop(
                "Approval Required",
                $"Agent wants to run {prompt.DisplayTitle}",
                DesktopNotificationKind.ApprovalRequired,
                false);
        });
    }

    private void StartNewChatInternal(string workspacePath)
    {
        _approvalCoordinator.ResetSessionApprovals();
        _activeSession = new ChatSessionRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "New Session",
            WorkspacePath = workspacePath,
            ProviderProfileId = SelectedProvider?.Id ?? string.Empty,
            Model = CustomModelOverride,
            Mode = ActiveMode
        };

        ActiveSessionId = _activeSession.Id;
        SessionTitle = _activeSession.Title;
        SessionUsage = new TokenUsageRecord();
        Messages.Clear();
        AttachedFiles.Clear();
        LoadSessionParameters(_settings.DefaultParameters);
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(SessionUsageBadgeText));
    }

    private void LoadSessionById(string sessionId)
    {
        var loaded = _sessionStore.LoadSession(sessionId);
        if (loaded is null)
        {
            return;
        }

        _approvalCoordinator.ResetSessionApprovals();
        _activeSession = loaded;
        ActiveSessionId = loaded.Id;
        SessionTitle = loaded.Title;
        ActiveMode = loaded.Mode;
        SessionUsage = loaded.TotalUsage?.Clone() ?? new TokenUsageRecord();

        if (!string.IsNullOrWhiteSpace(loaded.WorkspacePath) && Directory.Exists(loaded.WorkspacePath))
        {
            SetActiveWorkspace(loaded.WorkspacePath, startNewSession: false);
        }
        else if (string.IsNullOrWhiteSpace(loaded.WorkspacePath))
        {
            SetActiveWorkspace(string.Empty, startNewSession: false);
        }

        if (!string.IsNullOrWhiteSpace(loaded.ProviderProfileId))
        {
            var matched = AvailableProviders.FirstOrDefault(p => string.Equals(p.Id, loaded.ProviderProfileId, StringComparison.Ordinal));
            if (matched is not null)
            {
                SelectedProvider = matched;
            }
        }

        if (!string.IsNullOrWhiteSpace(loaded.Model))
        {
            CustomModelOverride = loaded.Model;
            var modelMatch = AvailableModels.FirstOrDefault(m => string.Equals(m.Id, loaded.Model, StringComparison.OrdinalIgnoreCase));
            if (modelMatch is not null)
            {
                SelectedModel = modelMatch;
            }
        }

        LoadSessionParameters(loaded.ParametersOverride ?? _settings.DefaultParameters);

        Messages.Clear();
        foreach (var msg in loaded.Messages)
        {
            Messages.Add(ChatMessageViewModel.FromModel(msg));
        }

        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(IsEmptyState));
        OnPropertyChanged(nameof(SessionUsageBadgeText));
        ScrollToBottomRequested?.Invoke();
    }

    private void SetActiveWorkspace(string folderPath, bool startNewSession)
    {
        ActiveWorkspacePath = folderPath;
        HasActiveWorkspace = !string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath);

        if (HasActiveWorkspace)
        {
            ActiveWorkspaceName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            _workspaceInspection = _workspaceService.Inspect(folderPath);
            ActiveGitBranch = _workspaceInspection.GitBranch;
            HasGitBranch = _workspaceInspection.IsGitRepository && !string.IsNullOrWhiteSpace(ActiveGitBranch);
        }
        else
        {
            ActiveWorkspaceName = "No Workspace";
            _workspaceInspection = new WorkspaceInspectionInfo();
            ActiveGitBranch = string.Empty;
            HasGitBranch = false;
        }

        foreach (var grp in ProjectGroups)
        {
            grp.IsActive = HasActiveWorkspace && string.Equals(grp.FolderPath, ActiveWorkspacePath, StringComparison.OrdinalIgnoreCase);
        }

        if (startNewSession)
        {
            StartNewChatInternal(folderPath);
        }
    }

    private void RebuildSidebarLists()
    {
        var expandedByPath = ProjectGroups.ToDictionary(g => g.FolderPath, g => g.IsExpanded, StringComparer.OrdinalIgnoreCase);
        var query = SidebarSearchQuery.Trim();
        var isSearching = !string.IsNullOrWhiteSpace(query);

        var allSessions = _sessionStore.ListSessions();

        ProjectGroups.Clear();
        var workspaces = _workspaceService.GetOrderedWorkspaces(_settings);
        var workspacePaths = new HashSet<string>(workspaces.Select(static w => w.FolderPath), StringComparer.OrdinalIgnoreCase);

        foreach (var ws in workspaces)
        {
            var wsSessions = allSessions
                .Where(s => string.Equals(s.WorkspacePath, ws.FolderPath, StringComparison.OrdinalIgnoreCase))
                .Where(s => !isSearching || s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || ws.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (isSearching && wsSessions.Count == 0 && !ws.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Default collapsed saat startup; otomatis expand saat sedang mencari atau sebelumnya sudah dibuka user
            var wasExpanded = expandedByPath.TryGetValue(ws.FolderPath, out var prev) && prev;
            var group = new ProjectTreeGroupViewModel
            {
                Workspace = ws,
                IsExpanded = isSearching || wasExpanded,
                IsActive = string.Equals(ws.FolderPath, ActiveWorkspacePath, StringComparison.OrdinalIgnoreCase)
            };

            foreach (var sess in wsSessions)
            {
                group.Sessions.Add(sess);
            }

            ProjectGroups.Add(group);
        }

        StandaloneSessions.Clear();
        foreach (var sess in allSessions)
        {
            var isInKnownWorkspace = !string.IsNullOrWhiteSpace(sess.WorkspacePath) && workspacePaths.Contains(sess.WorkspacePath);
            if (isInKnownWorkspace)
            {
                continue;
            }

            if (isSearching && !sess.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            StandaloneSessions.Add(sess);
        }
    }

    private void LoadSessionParameters(ModelParameters source)
    {
        SessionTemperature = source.Temperature;
        SessionMaxTokens = source.MaxOutputTokens;
        SessionReasoningEffort = source.ReasoningEffort;
        SessionMaxAgentSteps = source.MaxAgentSteps;
        SessionPromptPreset = PromptPresets.FirstOrDefault(p => string.Equals(p.Id, source.SystemPromptPresetId, StringComparison.Ordinal))
            ?? PromptPresets.FirstOrDefault();
    }

    private ModelParameters BuildCurrentTurnParameters() => new()
    {
        SystemPromptPresetId = SessionPromptPreset?.Id ?? _settings.DefaultParameters.SystemPromptPresetId,
        SystemPrompt = SessionPromptPreset?.Content ?? _settings.DefaultParameters.SystemPrompt,
        Temperature = Math.Clamp(SessionTemperature, 0.0, 2.0),
        TopP = _settings.DefaultParameters.TopP,
        MaxOutputTokens = Math.Clamp(SessionMaxTokens, 128, 128000),
        ReasoningEffort = SessionReasoningEffort,
        MaxAgentSteps = Math.Clamp(SessionMaxAgentSteps, 1, 50)
    };

    private List<LlmMessage> BuildConversationHistoryForLlm(List<LlmAttachment> latestAttachments)
    {
        var list = new List<LlmMessage>();
        // Ambil semua pesan kecuali placeholder assistant yang sedang streaming di akhir
        for (var i = 0; i < Messages.Count - 1; i++)
        {
            var m = Messages[i];
            if (string.IsNullOrWhiteSpace(m.Content) && m.AttachedFiles.Count == 0)
            {
                continue;
            }

            var isLatestUser = i == Messages.Count - 2 && m.Role == ChatRole.User;
            list.Add(new LlmMessage
            {
                Role = m.Role == ChatRole.User ? "user" : "assistant",
                Content = m.Content,
                Attachments = isLatestUser ? latestAttachments : []
            });
        }

        return list;
    }

    private List<LlmAttachment> BuildLlmAttachments(IEnumerable<string> paths)
    {
        var result = new List<LlmAttachment>();
        foreach (var storedPath in paths)
        {
            var resolvedPath = _storage.ResolvePortableAttachmentPath(storedPath);
            if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            {
                continue;
            }

            var displayName = PortableStorageService.GetDisplayNameForAttachment(storedPath);
            var ext = Path.GetExtension(resolvedPath).ToLowerInvariant();
            var isImage = ImageExtensions.Contains(ext);
            try
            {
                if (isImage)
                {
                    var bytes = File.ReadAllBytes(resolvedPath);
                    if (bytes.Length <= 10 * 1024 * 1024)
                    {
                        var mime = ext switch
                        {
                            ".png" => "image/png",
                            ".webp" => "image/webp",
                            ".gif" => "image/gif",
                            ".bmp" => "image/bmp",
                            _ => "image/jpeg"
                        };

                        result.Add(new LlmAttachment
                        {
                            FilePath = resolvedPath,
                            FileName = displayName,
                            MimeType = mime,
                            IsImage = true,
                            Base64Data = Convert.ToBase64String(bytes)
                        });
                    }
                }
                else
                {
                    var text = File.ReadAllText(resolvedPath, Encoding.UTF8);
                    if (text.Length > 16_000)
                    {
                        text = text[..16_000] + "\n... (truncated)";
                    }

                    result.Add(new LlmAttachment
                    {
                        FilePath = resolvedPath,
                        FileName = displayName,
                        MimeType = "text/plain",
                        IsImage = false,
                        TextExcerpt = text
                    });
                }
            }
            catch (Exception ex)
            {
                _logService.Warning("Attachment", $"Failed to read attachment '{displayName}': {ex.Message}");
            }
        }

        return result;
    }

    private void SyncMessagesToActiveSession()
    {
        _activeSession.Title = SessionTitle;
        _activeSession.WorkspacePath = ActiveWorkspacePath;
        _activeSession.ProviderProfileId = SelectedProvider?.Id ?? string.Empty;
        _activeSession.Model = CustomModelOverride;
        _activeSession.Mode = ActiveMode;
        _activeSession.ParametersOverride = BuildCurrentTurnParameters();
        _activeSession.TotalUsage = SessionUsage.Clone();
        _activeSession.Messages = Messages.Select(static m => m.ToModel()).ToList();
    }

    private void PersistActiveSession()
    {
        SyncMessagesToActiveSession();
        if (_activeSession.Messages.Count > 0)
        {
            _sessionStore.SaveSession(_activeSession);
        }
    }

    private static string FormatCompactTokens(long tokens)
    {
        if (tokens >= 1_000_000) return $"{tokens / 1_000_000.0:0.0}M";
        if (tokens >= 1_000) return $"{tokens / 1_000.0:0.0}k";
        return tokens.ToString();
    }

    private static string SanitizeExportName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "apideskui-chat" : cleaned;
    }
}
