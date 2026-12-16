namespace APIDeskUI.Core.Services.Agent;

// Menjaga seluruh akses file/direktori built-in coding tools agar tetap di dalam workspace aktif atau AllowedDirectories
// termasuk canonicalisasi reparse point (symlink / NTFS junction) pada setiap segmen path
public static class WorkspacePathGuard
{
    private const int MaxReparseResolutionDepth = 16;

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
            resolvedFullPath = roots[0].CanonicalPath;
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
                : Path.GetFullPath(Path.Combine(roots[0].RawPath, trimmed));
        }
        catch (Exception ex)
        {
            errorMessage = $"Invalid path syntax: {ex.Message}";
            return false;
        }

        if (!TryCanonicalizePath(candidate, out var canonicalCandidate, out var canonicalError))
        {
            errorMessage = $"Access denied: path '{trimmed}' failed reparse-point validation ({canonicalError}).";
            return false;
        }

        foreach (var root in roots)
        {
            if (IsPathWithinRoot(canonicalCandidate, root.CanonicalPath))
            {
                resolvedFullPath = canonicalCandidate;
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

    // Mengurai symlink dan NTFS junction pada setiap segmen path yang sudah ada di disk
    public static bool TryCanonicalizePath(string fullPath, out string canonicalPath, out string error)
    {
        canonicalPath = string.Empty;
        error = string.Empty;

        try
        {
            var currentFull = Path.GetFullPath(fullPath);
            var depth = 0;

            while (depth < MaxReparseResolutionDepth)
            {
                var root = Path.GetPathRoot(currentFull);
                if (string.IsNullOrEmpty(root))
                {
                    canonicalPath = currentFull;
                    return true;
                }

                var relative = currentFull[root.Length..];
                var segments = relative.Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);

                var rebuilt = root;
                var redirected = false;

                for (var i = 0; i < segments.Length; i++)
                {
                    rebuilt = Path.Combine(rebuilt, segments[i]);
                    var isDir = Directory.Exists(rebuilt);
                    var isFile = !isDir && File.Exists(rebuilt);

                    if (!isDir && !isFile)
                    {
                        // Segmen belum ada di disk (misalnya file/subfolder baru untuk write_file):
                        // periksa apakah path adalah reparse point putus/dangling
                        if (IsDanglingReparsePoint(rebuilt))
                        {
                            error = "unresolved or broken reparse point";
                            return false;
                        }

                        // Gabungkan sisa segmen di atas direktori induk yang sudah tercanonicalisasi
                        for (var j = i + 1; j < segments.Length; j++)
                        {
                            rebuilt = Path.Combine(rebuilt, segments[j]);
                        }
                        break;
                    }

                    var attrs = File.GetAttributes(rebuilt);
                    if (!attrs.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }

                    FileSystemInfo? targetInfo = isDir
                        ? Directory.ResolveLinkTarget(rebuilt, returnFinalTarget: true)
                        : File.ResolveLinkTarget(rebuilt, returnFinalTarget: true);

                    if (targetInfo is null)
                    {
                        // Reparse point non-link (misalnya OneDrive cloud placeholder / deduplication) tetap valid
                        continue;
                    }

                    var resolvedTarget = Path.GetFullPath(targetInfo.FullName);
                    for (var j = i + 1; j < segments.Length; j++)
                    {
                        resolvedTarget = Path.Combine(resolvedTarget, segments[j]);
                    }

                    var nextFull = Path.GetFullPath(resolvedTarget);
                    if (!string.Equals(nextFull, currentFull, StringComparison.OrdinalIgnoreCase))
                    {
                        currentFull = nextFull;
                        redirected = true;
                        depth++;
                        break;
                    }
                }

                if (!redirected)
                {
                    canonicalPath = Path.GetFullPath(rebuilt);
                    return true;
                }
            }

            error = "reparse point resolution exceeded maximum depth";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool IsDanglingReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if (!attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            var target = File.ResolveLinkTarget(path, returnFinalTarget: true)
                ?? Directory.ResolveLinkTarget(path, returnFinalTarget: true);
            return target is null || (!File.Exists(target.FullName) && !Directory.Exists(target.FullName));
        }
        catch
        {
            return false;
        }
    }

    private readonly record struct ResolvedRoot(string RawPath, string CanonicalPath);

    private static List<ResolvedRoot> BuildNormalizedRoots(string? workspacePath, IReadOnlyList<string>? allowedDirectories)
    {
        var roots = new List<ResolvedRoot>();
        AddRoot(roots, workspacePath);

        if (allowedDirectories is not null)
        {
            foreach (var dir in allowedDirectories)
            {
                AddRoot(roots, dir);
            }
        }

        return roots;
    }

    private static void AddRoot(List<ResolvedRoot> roots, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return;
        }

        try
        {
            var full = Path.GetFullPath(rawPath.Trim());
            var canonical = TryCanonicalizePath(full, out var resolved, out _) ? resolved : full;
            if (!roots.Any(r => string.Equals(r.CanonicalPath, canonical, StringComparison.OrdinalIgnoreCase)))
            {
                roots.Add(new ResolvedRoot(full, canonical));
            }
        }
        catch
        {
            // Abaikan direktori tidak valid
        }
    }
}
