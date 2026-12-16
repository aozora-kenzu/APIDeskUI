namespace APIDeskUI.Core.Models;

// Representasi folder proyek lokal yang dibuka bersama Coding Agent
public sealed class WorkspaceItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public bool IsPinned { get; set; }
    public DateTimeOffset LastOpenedAt { get; set; } = DateTimeOffset.UtcNow;
}

// Metadata inspeksi cepat sebuah workspace (Git branch & file instruksi proyek)
public sealed class WorkspaceInspectionInfo
{
    public bool Exists { get; set; }
    public bool IsGitRepository { get; set; }
    public string GitBranch { get; set; } = string.Empty;
    public string? InstructionsFilePath { get; set; }
    public string? InstructionsFileName { get; set; }
    public string InstructionsPreview { get; set; } = string.Empty;
}
