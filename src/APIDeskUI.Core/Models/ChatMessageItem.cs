using APIDeskUI.Core.Models.Usage;

namespace APIDeskUI.Core.Models;

// Peran pengirim pesan pada riwayat percakapan
public enum ChatRole
{
    User = 0,
    Assistant = 1,
    System = 2
}

// Ringkasan eksekusi satu tool dalam pesan asisten
public sealed class ChatToolEvent
{
    public string ToolCallId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string InputSummary { get; set; } = string.Empty;
    public string OutputSummary { get; set; } = string.Empty;
}

// Jenis segmen kronologis di dalam satu gelembung respons asisten
public enum ChatTimelineBlockKind
{
    Text = 0,
    ToolCall = 1,
    Thought = 2
}

// Satu segmen kronologis (teks narasi, penalaran, atau aktivitas tool)
public sealed class ChatTimelineBlock
{
    public ChatTimelineBlockKind Kind { get; set; } = ChatTimelineBlockKind.Text;
    public string Text { get; set; } = string.Empty;
    public ChatToolEvent? ToolEvent { get; set; }
}

// Satu pesan dalam sesi percakapan APIDeskUI
public sealed class ChatMessageItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ChatRole Role { get; set; } = ChatRole.User;
    public string Content { get; set; } = string.Empty;
    public string Thinking { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public List<string> AttachedFiles { get; set; } = [];
    public List<ChatToolEvent> ToolEvents { get; set; } = [];
    public List<ChatTimelineBlock> TimelineBlocks { get; set; } = [];
    public TokenUsageRecord? Usage { get; set; }
    public double WorkedDurationSeconds { get; set; }
    public bool IsError { get; set; }
}
