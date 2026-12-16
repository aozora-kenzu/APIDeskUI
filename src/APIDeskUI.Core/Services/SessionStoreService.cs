using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Mengelola persistensi sesi percakapan lokal di data/sessions/ serta fitur export ke Markdown
public sealed class SessionStoreService
{
    private readonly PortableStorageService _storage;
    private readonly object _syncRoot = new();

    public SessionStoreService(PortableStorageService storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public List<ChatSessionSummary> ListSessions(string? workspacePathFilter = null)
    {
        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            var summaries = new List<ChatSessionSummary>();

            foreach (var file in Directory.EnumerateFiles(_storage.SessionsDirectory, "*.json"))
            {
                try
                {
                    var json = File.ReadAllText(file, Encoding.UTF8);
                    var record = JsonSerializer.Deserialize<ChatSessionRecord>(json, PortableStorageService.JsonOptions);
                    if (record is null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(workspacePathFilter) &&
                        !string.Equals(record.WorkspacePath, workspacePathFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    summaries.Add(new ChatSessionSummary
                    {
                        Id = record.Id,
                        Title = SecretMasker.Mask(record.Title),
                        WorkspacePath = record.WorkspacePath,
                        Model = record.Model,
                        Mode = record.Mode,
                        UpdatedAt = record.UpdatedAt,
                        MessageCount = record.Messages.Count
                    });
                }
                catch
                {
                    // Lewati file sesi yang tidak valid
                }
            }

            return summaries.OrderByDescending(static s => s.UpdatedAt).ToList();
        }
    }

    public ChatSessionRecord? LoadSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        lock (_syncRoot)
        {
            var path = GetSessionFilePath(sessionId);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                var record = JsonSerializer.Deserialize<ChatSessionRecord>(json, PortableStorageService.JsonOptions);
                return record is null ? null : SanitizeSessionRecord(record);
            }
            catch
            {
                return null;
            }
        }
    }

    public void SaveSession(ChatSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            session.UpdatedAt = DateTimeOffset.UtcNow;

            var sanitizedSession = SanitizeSessionRecord(session);
            var json = JsonSerializer.Serialize(sanitizedSession, PortableStorageService.JsonOptions);
            PortableStorageService.WriteTextAtomic(GetSessionFilePath(session.Id), json);
        }
    }

    private static ChatSessionRecord SanitizeSessionRecord(ChatSessionRecord session) => new()
    {
        Id = session.Id,
        Title = SecretMasker.Mask(session.Title),
        WorkspacePath = session.WorkspacePath,
        ProviderProfileId = session.ProviderProfileId,
        Model = session.Model,
        Mode = session.Mode,
        ParametersOverride = session.ParametersOverride?.Clone(),
        TotalUsage = session.TotalUsage?.Clone() ?? new Models.Usage.TokenUsageRecord(),
        CreatedAt = session.CreatedAt,
        UpdatedAt = session.UpdatedAt,
        Messages = (session.Messages ?? []).Select(static m => new ChatMessageItem
        {
            Id = m.Id,
            Role = m.Role,
            Content = SecretMasker.Mask(m.Content),
            Thinking = SecretMasker.Mask(m.Thinking),
            Timestamp = m.Timestamp,
            AttachedFiles = [.. (m.AttachedFiles ?? [])],
            ToolEvents = (m.ToolEvents ?? []).Select(SanitizeToolEvent).ToList(),
            TimelineBlocks = (m.TimelineBlocks ?? []).Select(static b => new ChatTimelineBlock
            {
                Kind = b.Kind,
                Text = SecretMasker.Mask(b.Text),
                ToolEvent = b.ToolEvent is null ? null : SanitizeToolEvent(b.ToolEvent)
            }).ToList(),
            Usage = m.Usage?.Clone(),
            WorkedDurationSeconds = m.WorkedDurationSeconds,
            IsError = m.IsError
        }).ToList()
    };

    private static ChatToolEvent SanitizeToolEvent(ChatToolEvent t) => new()
    {
        ToolCallId = t.ToolCallId,
        Title = SecretMasker.Mask(t.Title),
        Kind = t.Kind,
        Status = t.Status,
        InputSummary = SecretMasker.Mask(t.InputSummary),
        OutputSummary = SecretMasker.Mask(t.OutputSummary)
    };

    public void DeleteSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_syncRoot)
        {
            var path = GetSessionFilePath(sessionId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    public string ExportToMarkdown(ChatSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var sb = new StringBuilder();
        sb.AppendLine($"# {SecretMasker.Mask(session.Title)}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(session.WorkspacePath))
        {
            sb.AppendLine($"- **Workspace:** `{session.WorkspacePath}`");
        }
        sb.AppendLine($"- **Mode:** `{session.Mode}`");
        sb.AppendLine($"- **Updated:** {session.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        if (!string.IsNullOrWhiteSpace(session.Model))
        {
            sb.AppendLine($"- **Model:** `{session.Model}`");
        }
        if (session.TotalUsage.TotalTokens > 0)
        {
            sb.AppendLine($"- **Tokens:** {session.TotalUsage.InputTokens:N0} in / {session.TotalUsage.OutputTokens:N0} out (${session.TotalUsage.EstimatedCostUsd:F4})");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();

        foreach (var msg in session.Messages)
        {
            var roleHeading = msg.Role switch
            {
                ChatRole.User => "User",
                ChatRole.Assistant => "Assistant",
                _ => "System"
            };

            sb.AppendLine($"## {roleHeading} ({msg.Timestamp.ToLocalTime():HH:mm:ss})");
            sb.AppendLine();

            if (msg.AttachedFiles.Count > 0)
            {
                sb.AppendLine("**Attached files:** " + string.Join(", ", msg.AttachedFiles.Select(f => $"`{PortableStorageService.GetDisplayNameForAttachment(f)}`")));
                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(msg.Thinking))
            {
                sb.AppendLine("<details><summary>Reasoning</summary>");
                sb.AppendLine();
                sb.AppendLine(SecretMasker.Mask(msg.Thinking));
                sb.AppendLine();
                sb.AppendLine("</details>");
                sb.AppendLine();
            }

            if (msg.ToolEvents.Count > 0)
            {
                foreach (var tool in msg.ToolEvents)
                {
                    sb.AppendLine($"> **Tool:** `{SecretMasker.Mask(tool.Title)}` ({tool.Status})");
                }
                sb.AppendLine();
            }

            sb.AppendLine(SecretMasker.Mask(msg.Content));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public string ExportToMarkdownFile(ChatSessionRecord session, string? outputPath = null)
    {
        _storage.EnsureDirectories();
        var safeTitle = SanitizeFileName(SecretMasker.Mask(session.Title));
        var targetPath = string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(_storage.ExportsDirectory, $"{safeTitle}-{DateTime.Now:yyyyMMdd-HHmmss}.md")
            : outputPath;

        var markdown = ExportToMarkdown(session);
        PortableStorageService.WriteTextAtomic(targetPath, markdown);
        return targetPath;
    }

    private string GetSessionFilePath(string sessionId)
    {
        var safeId = SanitizeFileName(sessionId);
        return Path.Combine(_storage.SessionsDirectory, $"{safeId}.json");
    }

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static string SanitizeFileName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "session";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray())
            .Trim('.', ' ');

        if (string.IsNullOrWhiteSpace(cleaned) || ReservedWindowsNames.Contains(cleaned))
        {
            return "session";
        }

        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }
}
