namespace APIDeskUI.Core.Services.Agent;

// Menjaga seluruh akses file/direktori built-in coding tools agar tetap di dalam workspace aktif atau AllowedDirectories
public static class WorkspacePathGuard
{
    public static bool TryResolveSafePath(
        string? requestedPath,
        string? workspacePath,
        IReadOnlyList<string>? allowedDirectories,
        out string resolvedFullPath,
        out string errorMessage)
    {
        resolvedFullPath = string.Empty;
        errorMessage = string.Empty;

        var roots = BuildNormalizedRoots(workspacePath, allowedDirectories);
        if (roots.Count == 0)
        {
            errorMessage = "No active workspace or allowed directory is configured for file operations.";
            return false;
        }

        var trimmed = (requestedPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed == ".")
        {
            resolvedFullPath = roots[0];
            return true;
        }

        if (trimmed.Contains('\0'))
        {
            errorMessage = "Path contains invalid null character.";
            return false;
        }

        string candidate;
        try
        {
            candidate = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(roots[0], trimmed));
        }
        catch (Exception ex)
        {
            errorMessage = $"Invalid path syntax: {ex.Message}";
            return false;
        }

        foreach (var root in roots)
        {
            if (IsPathWithinRoot(candidate, root))
            {
                resolvedFullPath = candidate;
                return true;
            }
        }

        errorMessage = $"Access denied: path '{trimmed}' resolves outside the active workspace and allowed directories.";
        return false;
    }

    public static bool IsPathWithinRoot(string fullCandidatePath, string fullRootPath)
    {
        var normCandidate = Path.GetFullPath(fullCandidatePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normRoot = Path.GetFullPath(fullRootPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(normCandidate, normRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var rootWithSep = normRoot + Path.DirectorySeparatorChar;
        return normCandidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> BuildNormalizedRoots(string? workspacePath, IReadOnlyList<string>? allowedDirectories)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(workspacePath))
        {
            try { roots.Add(Path.GetFullPath(workspacePath.Trim())); } catch { }
        }

        if (allowedDirectories is not null)
        {
            foreach (var dir in allowedDirectories)
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                try
                {
                    var full = Path.GetFullPath(dir.Trim());
                    if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    {
                        roots.Add(full);
                    }
                }
                catch
                {
                    // Abaikan direktori tidak valid
                }
            }
        }

        return roots;
    }
}
