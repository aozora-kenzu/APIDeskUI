using System.Text;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services;

// Mengelola daftar workspace proyek, deteksi branch Git tanpa spawn proses, dan preview file instruksi proyek
public sealed class WorkspaceService
{
    private const int MaxPreviewChars = 4000;

    private static readonly string[] InstructionCandidates =
    [
        "AGENTS.md",
        "CLAUDE.md",
        Path.Combine(".github", "copilot-instructions.md")
    ];

    public WorkspaceInspectionInfo Inspect(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return new WorkspaceInspectionInfo { Exists = false };
        }

        var fullPath = Path.GetFullPath(folderPath);
        var info = new WorkspaceInspectionInfo { Exists = true };

        var gitBranch = TryReadGitBranch(fullPath);
        if (!string.IsNullOrWhiteSpace(gitBranch))
        {
            info.IsGitRepository = true;
            info.GitBranch = gitBranch;
        }

        foreach (var relative in InstructionCandidates)
        {
            var candidatePath = Path.Combine(fullPath, relative);
            if (!File.Exists(candidatePath))
            {
                continue;
            }

            info.InstructionsFilePath = candidatePath;
            info.InstructionsFileName = relative.Replace('\\', '/');
            info.InstructionsPreview = ReadPreviewSafe(candidatePath);
            break;
        }

        return info;
    }

    public WorkspaceItem AddOrUpdateWorkspace(AppSettings settings, string folderPath)
    {
        var normalized = Path.GetFullPath(folderPath.Trim());
        var existing = settings.Workspaces.FirstOrDefault(w =>
            string.Equals(w.FolderPath, normalized, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.LastOpenedAt = DateTimeOffset.UtcNow;
            settings.ActiveWorkspaceId = existing.Id;
            return existing;
        }

        var name = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
        {
            name = normalized;
        }

        var created = new WorkspaceItem
        {
            Name = name,
            FolderPath = normalized,
            LastOpenedAt = DateTimeOffset.UtcNow
        };

        settings.Workspaces.Add(created);
        settings.ActiveWorkspaceId = created.Id;
        return created;
    }

    public IReadOnlyList<WorkspaceItem> GetOrderedWorkspaces(AppSettings settings) =>
        settings.Workspaces
            .OrderByDescending(static w => w.IsPinned)
            .ThenByDescending(static w => w.LastOpenedAt)
            .ToList();

    private static string? TryReadGitBranch(string folderPath)
    {
        try
        {
            var gitDir = Path.Combine(folderPath, ".git");
            string? headPath = null;

            if (Directory.Exists(gitDir))
            {
                headPath = Path.Combine(gitDir, "HEAD");
            }
            else if (File.Exists(gitDir))
            {
                var pointer = File.ReadAllText(gitDir, Encoding.UTF8).Trim();
                if (pointer.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    var target = pointer["gitdir:".Length..].Trim();
                    var resolved = Path.IsPathRooted(target) ? target : Path.GetFullPath(Path.Combine(folderPath, target));
                    headPath = Path.Combine(resolved, "HEAD");
                }
            }

            if (string.IsNullOrWhiteSpace(headPath) || !File.Exists(headPath))
            {
                return null;
            }

            var headContent = File.ReadAllText(headPath, Encoding.UTF8).Trim();
            const string refPrefix = "ref: refs/heads/";
            if (headContent.StartsWith(refPrefix, StringComparison.Ordinal))
            {
                return headContent[refPrefix.Length..].Trim();
            }

            return headContent.Length >= 7 ? $"detached@{headContent[..7]}" : "detached";
        }
        catch
        {
            return null;
        }
    }

    private static string ReadPreviewSafe(string filePath)
    {
        try
        {
            var text = File.ReadAllText(filePath, Encoding.UTF8);
            if (text.Length <= MaxPreviewChars)
            {
                return text;
            }

            return text[..MaxPreviewChars] + Environment.NewLine + "... (truncated)";
        }
        catch
        {
            return string.Empty;
        }
    }
}
