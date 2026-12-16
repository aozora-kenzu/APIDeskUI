using System.Collections.ObjectModel;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

public enum ToastKind
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed class ToastNotificationItem
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public ToastKind Kind { get; init; } = ToastKind.Info;

    public string IconName => Kind switch
    {
        ToastKind.Success => "check-circle",
        ToastKind.Warning => "alert",
        ToastKind.Error => "x",
        _ => "info"
    };
}

// Satu lampiran file/gambar yang disematkan pada composer
public sealed class AttachedFileItemViewModel
{
    public string FullPath { get; init; } = string.Empty;
    public string FileName => PortableStorageService.GetDisplayNameForAttachment(FullPath);
    public bool IsImage { get; init; }
    public string IconName => IsImage ? "sparkles" : "file";
}

// Item editable untuk Custom HTTP Header di Settings -> Providers & Models
public sealed partial class HeaderDraftItem : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _value = string.Empty;
    [ObservableProperty] private bool _isSecret;
    [ObservableProperty] private bool _hasStoredSecret;
}

// Satu langkah tool di dalam Activity Tree
public sealed partial class ChatToolCallViewModel : ObservableObject
{
    public string ToolCallId { get; init; } = string.Empty;

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _kind = string.Empty;
    [ObservableProperty] private string _status = "pending";
    [ObservableProperty] private string _inputSummary = string.Empty;
    [ObservableProperty] private string _outputSummary = string.Empty;
    [ObservableProperty] private bool _isDetailsExpanded;

    public ToolActionDisplay ActionDisplay => ActivityTreeBuilder.ClassifyToolAction(Title, Kind);
    public string ActionVerb => ActionDisplay.Verb;
    public string ActionTarget => ActionDisplay.Target;
    public string ActionCategory => ActionDisplay.Category;
    public bool IsRunning => Status is "pending" or "running" or "in_progress";
    public bool HasDetails => !string.IsNullOrWhiteSpace(InputSummary) || !string.IsNullOrWhiteSpace(OutputSummary);

    partial void OnTitleChanged(string value)
    {
        OnPropertyChanged(nameof(ActionVerb));
        OnPropertyChanged(nameof(ActionTarget));
        OnPropertyChanged(nameof(ActionCategory));
    }

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(IsRunning));
    partial void OnInputSummaryChanged(string value) => OnPropertyChanged(nameof(HasDetails));
    partial void OnOutputSummaryChanged(string value) => OnPropertyChanged(nameof(HasDetails));

    [RelayCommand]
    private void ToggleDetails() => IsDetailsExpanded = !IsDetailsExpanded;

    public static ChatToolCallViewModel FromModel(ChatToolEvent model) => new()
    {
        ToolCallId = model.ToolCallId,
        Title = model.Title,
        Kind = model.Kind,
        Status = model.Status,
        InputSummary = model.InputSummary,
        OutputSummary = model.OutputSummary
    };

    public ChatToolEvent ToModel() => new()
    {
        ToolCallId = ToolCallId,
        Title = Title,
        Kind = Kind,
        Status = Status,
        InputSummary = InputSummary,
        OutputSummary = OutputSummary
    };
}

public enum ChatSegmentDisplayKind
{
    Text = 0,
    Thought = 1,
    ToolGroup = 2
}

// Segmen tampilan kronologis dalam satu gelembung respons (Teks Markdown, Collapsible Reasoning, atau Grup Activity Tree)
public sealed partial class ChatDisplaySegmentViewModel : ObservableObject
{
    public ChatSegmentDisplayKind Kind { get; init; }

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private bool _isExpanded;

    public ObservableCollection<ChatToolCallViewModel> Tools { get; } = [];

    public bool IsText => Kind == ChatSegmentDisplayKind.Text;
    public bool IsThought => Kind == ChatSegmentDisplayKind.Thought;
    public bool IsToolGroup => Kind == ChatSegmentDisplayKind.ToolGroup;

    public string GroupSummaryText =>
        ActivityTreeBuilder.BuildGroupSummary(Tools.Select(static t => t.ActionCategory), Tools.Count);

    public string StepCountLabel => Tools.Count == 1 ? "1 step" : $"{Tools.Count} steps";
    public bool AnyToolRunning => Tools.Any(static t => t.IsRunning);

    public void NotifyGroupMetricsChanged()
    {
        OnPropertyChanged(nameof(GroupSummaryText));
        OnPropertyChanged(nameof(StepCountLabel));
        OnPropertyChanged(nameof(AnyToolRunning));
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

// ViewModel satu pesan chat pada timeline
public sealed partial class ChatMessageViewModel : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public ChatRole Role { get; init; } = ChatRole.User;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private string _thinking = string.Empty;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private double _workedDurationSeconds;
    [ObservableProperty] private TokenUsageRecord? _usage;

    public ObservableCollection<string> AttachedFiles { get; } = [];
    public ObservableCollection<ChatToolCallViewModel> ToolCalls { get; } = [];
    public ObservableCollection<ChatDisplaySegmentViewModel> DisplaySegments { get; } = [];

    public bool IsUser => Role == ChatRole.User;
    public bool IsAssistant => Role == ChatRole.Assistant;
    public bool HasAttachments => AttachedFiles.Count > 0;
    public string FormattedTime => Timestamp.ToLocalTime().ToString("HH:mm");

    public bool ShowWorkedFooter => IsAssistant && !IsStreaming && (WorkedDurationSeconds >= 0.5 || ToolCalls.Count > 0 || Usage is { TotalTokens: > 0 });

    public string WorkedFooterText
    {
        get
        {
            var parts = new List<string>();
            if (WorkedDurationSeconds >= 0.5 || ToolCalls.Count > 0)
            {
                parts.Add($"Worked for {ActivityTreeBuilder.FormatDuration(WorkedDurationSeconds)}");
            }
            if (Usage is { TotalTokens: > 0 })
            {
                var costStr = Usage.EstimatedCostUsd > 0m ? $" · ${Usage.EstimatedCostUsd:F4}" : string.Empty;
                parts.Add($"{Usage.InputTokens:N0} in / {Usage.OutputTokens:N0} out{costStr}");
            }
            return string.Join("  ·  ", parts);
        }
    }

    partial void OnIsStreamingChanged(bool value)
    {
        foreach (var seg in DisplaySegments)
        {
            seg.IsStreaming = value;
        }
        OnPropertyChanged(nameof(ShowWorkedFooter));
        OnPropertyChanged(nameof(WorkedFooterText));
    }

    partial void OnWorkedDurationSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(ShowWorkedFooter));
        OnPropertyChanged(nameof(WorkedFooterText));
    }

    partial void OnUsageChanged(TokenUsageRecord? value)
    {
        OnPropertyChanged(nameof(ShowWorkedFooter));
        OnPropertyChanged(nameof(WorkedFooterText));
    }

    public void AppendTextDelta(string delta)
    {
        Content += delta;
        if (DisplaySegments.Count > 0 && DisplaySegments[^1].Kind == ChatSegmentDisplayKind.Text)
        {
            DisplaySegments[^1].Text += delta;
        }
        else
        {
            DisplaySegments.Add(new ChatDisplaySegmentViewModel
            {
                Kind = ChatSegmentDisplayKind.Text,
                Text = delta,
                IsStreaming = IsStreaming
            });
        }
    }

    public void AppendThoughtDelta(string delta)
    {
        Thinking += delta;
        if (DisplaySegments.Count > 0 && DisplaySegments[^1].Kind == ChatSegmentDisplayKind.Thought)
        {
            DisplaySegments[^1].Text += delta;
        }
        else
        {
            DisplaySegments.Add(new ChatDisplaySegmentViewModel
            {
                Kind = ChatSegmentDisplayKind.Thought,
                Text = delta,
                IsExpanded = false,
                IsStreaming = IsStreaming
            });
        }
    }

    public ChatToolCallViewModel AddOrUpdateToolCall(ChatToolEvent model)
    {
        var existing = ToolCalls.FirstOrDefault(t => string.Equals(t.ToolCallId, model.ToolCallId, StringComparison.Ordinal));
        if (existing is not null)
        {
            existing.Title = model.Title;
            existing.Kind = model.Kind;
            existing.Status = model.Status;
            existing.InputSummary = model.InputSummary;
            existing.OutputSummary = model.OutputSummary;

            foreach (var seg in DisplaySegments.Where(static s => s.IsToolGroup))
            {
                if (seg.Tools.Contains(existing))
                {
                    seg.NotifyGroupMetricsChanged();
                    break;
                }
            }

            return existing;
        }

        var vm = ChatToolCallViewModel.FromModel(model);
        ToolCalls.Add(vm);

        if (DisplaySegments.Count > 0 && DisplaySegments[^1].Kind == ChatSegmentDisplayKind.ToolGroup)
        {
            DisplaySegments[^1].Tools.Add(vm);
            DisplaySegments[^1].NotifyGroupMetricsChanged();
        }
        else
        {
            var group = new ChatDisplaySegmentViewModel
            {
                Kind = ChatSegmentDisplayKind.ToolGroup,
                IsExpanded = false
            };
            group.Tools.Add(vm);
            group.NotifyGroupMetricsChanged();
            DisplaySegments.Add(group);
        }

        return vm;
    }

    public static ChatMessageViewModel FromModel(ChatMessageItem item)
    {
        var vm = new ChatMessageViewModel
        {
            Id = item.Id,
            Role = item.Role,
            Content = item.Content,
            Thinking = item.Thinking,
            Timestamp = item.Timestamp,
            WorkedDurationSeconds = item.WorkedDurationSeconds,
            Usage = item.Usage?.Clone(),
            IsError = item.IsError,
            IsStreaming = false
        };

        foreach (var file in item.AttachedFiles)
        {
            vm.AttachedFiles.Add(file);
        }

        if (item.TimelineBlocks is { Count: > 0 })
        {
            foreach (var block in item.TimelineBlocks)
            {
                if (block.Kind == ChatTimelineBlockKind.Thought && !string.IsNullOrEmpty(block.Text))
                {
                    vm.DisplaySegments.Add(new ChatDisplaySegmentViewModel
                    {
                        Kind = ChatSegmentDisplayKind.Thought,
                        Text = block.Text,
                        IsExpanded = false
                    });
                }
                else if (block.Kind == ChatTimelineBlockKind.ToolCall && block.ToolEvent is not null)
                {
                    vm.AddOrUpdateToolCall(block.ToolEvent);
                }
                else if (block.Kind == ChatTimelineBlockKind.Text && !string.IsNullOrEmpty(block.Text))
                {
                    vm.DisplaySegments.Add(new ChatDisplaySegmentViewModel
                    {
                        Kind = ChatSegmentDisplayKind.Text,
                        Text = block.Text
                    });
                }
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(item.Thinking))
            {
                vm.DisplaySegments.Add(new ChatDisplaySegmentViewModel
                {
                    Kind = ChatSegmentDisplayKind.Thought,
                    Text = item.Thinking
                });
            }

            foreach (var te in item.ToolEvents)
            {
                vm.AddOrUpdateToolCall(te);
            }

            if (!string.IsNullOrEmpty(item.Content))
            {
                vm.DisplaySegments.Add(new ChatDisplaySegmentViewModel
                {
                    Kind = ChatSegmentDisplayKind.Text,
                    Text = item.Content
                });
            }
        }

        return vm;
    }

    public ChatMessageItem ToModel()
    {
        var timeline = new List<ChatTimelineBlock>();
        foreach (var seg in DisplaySegments)
        {
            if (seg.Kind == ChatSegmentDisplayKind.Text)
            {
                timeline.Add(new ChatTimelineBlock { Kind = ChatTimelineBlockKind.Text, Text = seg.Text });
            }
            else if (seg.Kind == ChatSegmentDisplayKind.Thought)
            {
                timeline.Add(new ChatTimelineBlock { Kind = ChatTimelineBlockKind.Thought, Text = seg.Text });
            }
            else if (seg.Kind == ChatSegmentDisplayKind.ToolGroup)
            {
                foreach (var tool in seg.Tools)
                {
                    timeline.Add(new ChatTimelineBlock
                    {
                        Kind = ChatTimelineBlockKind.ToolCall,
                        ToolEvent = tool.ToModel()
                    });
                }
            }
        }

        return new ChatMessageItem
        {
            Id = Id,
            Role = Role,
            Content = Content,
            Thinking = Thinking,
            Timestamp = Timestamp,
            AttachedFiles = [.. AttachedFiles],
            ToolEvents = ToolCalls.Select(static t => t.ToModel()).ToList(),
            TimelineBlocks = timeline,
            Usage = Usage?.Clone(),
            WorkedDurationSeconds = WorkedDurationSeconds,
            IsError = IsError
        };
    }
}

// Permintaan izin eksekusi tool yang tampil interaktif di area Chat
public sealed class PendingApprovalViewModel
{
    public required ToolApprovalPrompt Prompt { get; init; }
    public string ToolName => Prompt.ToolName;
    public string DisplayTitle => Prompt.DisplayTitle;
    public string InputSummary => Prompt.InputSummary;
    public ToolRiskCategory RiskCategory => Prompt.RiskCategory;
    public string RiskLabel => Prompt.RiskCategory switch
    {
        ToolRiskCategory.ReadOnly => "READ-ONLY",
        ToolRiskCategory.WorkspaceWrite => "FILE WRITE",
        ToolRiskCategory.ShellExecution => "SHELL COMMAND",
        ToolRiskCategory.ExternalMcp => "MCP TOOL",
        _ => "TOOL"
    };
}

// Grup proyek pada sidebar (default collapsed saat startup sesuai standar GCopilotUI v1.0.4)
public sealed partial class ProjectTreeGroupViewModel : ObservableObject
{
    public required WorkspaceItem Workspace { get; init; }
    public string Name => Workspace.Name;
    public string FolderPath => Workspace.FolderPath;

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isActive;

    public ObservableCollection<ChatSessionSummary> Sessions { get; } = [];
    public int SessionCount => Sessions.Count;

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;
}
