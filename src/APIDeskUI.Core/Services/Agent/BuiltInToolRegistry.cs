using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Agent;

// Menyediakan 6 built-in coding tools terproteksi WorkspacePathGuard untuk mode Agent
public sealed class BuiltInToolRegistry
{
    private readonly Dictionary<string, IAgentTool> _tools;

    public BuiltInToolRegistry(Func<string?>? powerShellResolver = null)
    {
        IAgentTool[] list =
        [
            new ReadFileTool(),
            new WriteFileTool(),
            new EditFileTool(),
            new ListDirectoryTool(),
            new SearchFilesTool(),
            new RunCommandTool(powerShellResolver ?? StartupPreflightService.ResolvePowerShell7Path)
        ];

        _tools = list.ToDictionary(static t => t.Definition.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<ToolDefinition> GetDefinitions() =>
        _tools.Values.Select(static t => t.Definition).ToList();

    public bool TryGetTool(string name, out IAgentTool tool) =>
        _tools.TryGetValue(name, out tool!);

    internal static string GetStringArg(JsonElement args, string propName, string fallback = "")
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty(propName, out var el) &&
            el.ValueKind == JsonValueKind.String)
        {
            return el.GetString() ?? fallback;
        }

        return fallback;
    }

    internal static int GetIntArg(JsonElement args, string propName, int fallback)
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty(propName, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val))
            {
                return val;
            }
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var parsed))
            {
                return parsed;
            }
        }

        return fallback;
    }

    internal static bool GetBoolArg(JsonElement args, string propName, bool fallback)
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty(propName, out var el))
        {
            if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return el.GetBoolean();
            }
        }

        return fallback;
    }

    internal static string BuildUnifiedDiff(string displayPath, string before, string after)
    {
        var oldLines = NormalizeLines(before);
        var newLines = NormalizeLines(after);

        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{displayPath}");
        sb.AppendLine($"+++ b/{displayPath}");

        var prefix = 0;
        var minLen = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < (minLen - prefix) &&
               string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var oldStart = Math.Max(0, prefix - 2);
        var oldEnd = Math.Min(oldLines.Length, oldLines.Length - suffix + 2);
        var newStart = Math.Max(0, prefix - 2);
        var newEnd = Math.Min(newLines.Length, newLines.Length - suffix + 2);

        sb.AppendLine($"@@ -{oldStart + 1},{Math.Max(0, oldEnd - oldStart)} +{newStart + 1},{Math.Max(0, newEnd - newStart)} @@");

        for (var i = oldStart; i < prefix; i++)
        {
            sb.Append(' ').AppendLine(oldLines[i]);
        }

        for (var i = prefix; i < oldLines.Length - suffix; i++)
        {
            sb.Append('-').AppendLine(oldLines[i]);
        }

        for (var i = prefix; i < newLines.Length - suffix; i++)
        {
            sb.Append('+').AppendLine(newLines[i]);
        }

        var tailStartOld = oldLines.Length - suffix;
        var tailLimit = Math.Min(oldLines.Length, tailStartOld + 2);
        for (var i = tailStartOld; i < tailLimit; i++)
        {
            sb.Append(' ').AppendLine(oldLines[i]);
        }

        return sb.ToString().TrimEnd();
    }

    private static string[] NormalizeLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    // ==================== 1. read_file ====================
    private sealed class ReadFileTool : IAgentTool
    {
        private const int MaxCharsOutput = 32_000;

        public ToolDefinition Definition { get; } = new()
        {
            Name = "read_file",
            Description = "Read a UTF-8 text file inside the workspace with optional 1-based start_line and end_line.",
            RiskCategory = ToolRiskCategory.ReadOnly,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Relative or absolute path inside the workspace." },
                "start_line": { "type": "integer", "description": "Optional 1-based start line (default 1)." },
                "end_line": { "type": "integer", "description": "Optional 1-based end line (default start_line + 299)." }
              },
              "required": ["path"]
            }
            """
        };

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var rawPath = GetStringArg(args, "path");
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail("Parameter 'path' is required."));
            }

            if (!WorkspacePathGuard.TryResolveSafePath(rawPath, request.WorkspacePath, request.AllowedDirectories, out var fullPath, out var err))
            {
                return Task.FromResult(ToolExecutionResult.Fail(err));
            }

            if (!File.Exists(fullPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail($"File not found: {rawPath}"));
            }

            try
            {
                var lines = File.ReadAllLines(fullPath, Encoding.UTF8);
                var startLine = Math.Max(1, GetIntArg(args, "start_line", 1));
                var defaultEnd = startLine + 299;
                var endLine = Math.Clamp(GetIntArg(args, "end_line", defaultEnd), startLine, Math.Max(startLine, lines.Length));

                var sb = new StringBuilder();
                sb.AppendLine($"File: {rawPath} (lines {startLine}-{Math.Min(endLine, lines.Length)} of {lines.Length})");
                sb.AppendLine("---");

                for (var i = startLine; i <= Math.Min(endLine, lines.Length); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var formatted = $"{i}: {lines[i - 1]}";
                    if (sb.Length + formatted.Length + 2 > MaxCharsOutput)
                    {
                        sb.AppendLine("... (output truncated at safe character limit)");
                        break;
                    }
                    sb.AppendLine(formatted);
                }

                return Task.FromResult(ToolExecutionResult.Ok(sb.ToString().TrimEnd(), $"read_file {rawPath}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(ToolExecutionResult.Fail($"Failed to read file: {ex.Message}"));
            }
        }
    }

    // ==================== 2. write_file ====================
    private sealed class WriteFileTool : IAgentTool
    {
        public ToolDefinition Definition { get; } = new()
        {
            Name = "write_file",
            Description = "Create a new file or overwrite an existing file inside the workspace. Creates parent directories as needed.",
            RiskCategory = ToolRiskCategory.WorkspaceWrite,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Relative or absolute path inside the workspace." },
                "content": { "type": "string", "description": "Full UTF-8 text content to write." }
              },
              "required": ["path", "content"]
            }
            """
        };

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var rawPath = GetStringArg(args, "path");
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail("Parameter 'path' is required."));
            }

            if (!WorkspacePathGuard.TryResolveSafePath(rawPath, request.WorkspacePath, request.AllowedDirectories, out var fullPath, out var err))
            {
                return Task.FromResult(ToolExecutionResult.Fail(err));
            }

            var content = GetStringArg(args, "content");
            try
            {
                var existed = File.Exists(fullPath);
                PortableStorageService.WriteTextAtomic(fullPath, content);
                var bytes = Encoding.UTF8.GetByteCount(content);
                var action = existed ? "Overwrote" : "Created";
                return Task.FromResult(ToolExecutionResult.Ok($"{action} {rawPath} ({bytes:N0} bytes).", $"write_file {rawPath}"));
            }
            catch (Exception ex)
            {
                return Task.FromResult(ToolExecutionResult.Fail($"Failed to write file: {ex.Message}"));
            }
        }
    }

    // ==================== 3. edit_file ====================
    private sealed class EditFileTool : IAgentTool
    {
        public ToolDefinition Definition { get; } = new()
        {
            Name = "edit_file",
            Description = "Deterministically replace one exact occurrence of old_text with new_text in a workspace file and return a unified diff.",
            RiskCategory = ToolRiskCategory.WorkspaceWrite,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Relative or absolute path inside the workspace." },
                "old_text": { "type": "string", "description": "Exact existing text to replace (must occur exactly once)." },
                "new_text": { "type": "string", "description": "Replacement text." }
              },
              "required": ["path", "old_text", "new_text"]
            }
            """
        };

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var rawPath = GetStringArg(args, "path");
            var oldText = GetStringArg(args, "old_text");
            var newText = GetStringArg(args, "new_text");

            if (string.IsNullOrWhiteSpace(rawPath) || string.IsNullOrEmpty(oldText))
            {
                return Task.FromResult(ToolExecutionResult.Fail("Parameters 'path' and 'old_text' are required."));
            }

            if (!WorkspacePathGuard.TryResolveSafePath(rawPath, request.WorkspacePath, request.AllowedDirectories, out var fullPath, out var err))
            {
                return Task.FromResult(ToolExecutionResult.Fail(err));
            }

            if (!File.Exists(fullPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail($"File not found: {rawPath}"));
            }

            try
            {
                var original = File.ReadAllText(fullPath, Encoding.UTF8);
                var count = CountOccurrences(original, oldText);
                string updated;

                if (count == 1)
                {
                    var idx = original.IndexOf(oldText, StringComparison.Ordinal);
                    updated = string.Concat(original.AsSpan(0, idx), newText, original.AsSpan(idx + oldText.Length));
                }
                else
                {
                    // Fallback normalisasi CRLF -> LF jika file menggunakan CRLF sementara LLM mengirim LF
                    var normOrig = original.Replace("\r\n", "\n", StringComparison.Ordinal);
                    var normOld = oldText.Replace("\r\n", "\n", StringComparison.Ordinal);
                    var normNew = newText.Replace("\r\n", "\n", StringComparison.Ordinal);
                    var normCount = CountOccurrences(normOrig, normOld);

                    if (normCount == 0)
                    {
                        return Task.FromResult(ToolExecutionResult.Fail($"old_text was not found in '{rawPath}'."));
                    }
                    if (normCount > 1)
                    {
                        return Task.FromResult(ToolExecutionResult.Fail($"old_text matched {normCount} times in '{rawPath}'; provide more surrounding context so it matches uniquely."));
                    }

                    var idx = normOrig.IndexOf(normOld, StringComparison.Ordinal);
                    var normUpdated = string.Concat(normOrig.AsSpan(0, idx), normNew, normOrig.AsSpan(idx + normOld.Length));
                    updated = original.Contains("\r\n", StringComparison.Ordinal)
                        ? normUpdated.Replace("\n", "\r\n", StringComparison.Ordinal)
                        : normUpdated;
                }

                PortableStorageService.WriteTextAtomic(fullPath, updated);
                var diff = BuildUnifiedDiff(rawPath.Replace('\\', '/'), original, updated);
                return Task.FromResult(ToolExecutionResult.Ok(diff, $"edit_file {rawPath}", diff));
            }
            catch (Exception ex)
            {
                return Task.FromResult(ToolExecutionResult.Fail($"Failed to edit file: {ex.Message}"));
            }
        }

        private static int CountOccurrences(string source, string pattern)
        {
            var count = 0;
            var pos = 0;
            while ((pos = source.IndexOf(pattern, pos, StringComparison.Ordinal)) >= 0)
            {
                count++;
                pos += pattern.Length;
            }
            return count;
        }
    }

    // ==================== 4. list_directory ====================
    private sealed class ListDirectoryTool : IAgentTool
    {
        private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "bin", "obj", "node_modules", ".vs", "dist"
        };

        public ToolDefinition Definition { get; } = new()
        {
            Name = "list_directory",
            Description = "List files and folders inside a workspace directory (automatically ignores .git, bin, obj, node_modules).",
            RiskCategory = ToolRiskCategory.ReadOnly,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Relative or absolute directory path (default '.')." },
                "max_depth": { "type": "integer", "description": "Maximum recursion depth 1..6 (default 3)." },
                "max_entries": { "type": "integer", "description": "Maximum entries to return (default 200)." }
              }
            }
            """
        };

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var rawPath = GetStringArg(args, "path", ".");
            var maxDepth = Math.Clamp(GetIntArg(args, "max_depth", 3), 1, 6);
            var maxEntries = Math.Clamp(GetIntArg(args, "max_entries", 200), 10, 500);

            if (!WorkspacePathGuard.TryResolveSafePath(rawPath, request.WorkspacePath, request.AllowedDirectories, out var fullPath, out var err))
            {
                return Task.FromResult(ToolExecutionResult.Fail(err));
            }

            if (!Directory.Exists(fullPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail($"Directory not found: {rawPath}"));
            }

            var entries = new List<string>();
            var truncated = false;

            void Walk(string currentDir, int depth)
            {
                if (depth > maxDepth || truncated)
                {
                    return;
                }

                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateFileSystemEntries(currentDir)
                        .OrderBy(static p => Directory.Exists(p) ? 0 : 1)
                        .ThenBy(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
                }
                catch
                {
                    return;
                }

                foreach (var child in children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(child);
                    var isDir = Directory.Exists(child);
                    if (isDir && IgnoredFolders.Contains(name))
                    {
                        continue;
                    }

                    if (entries.Count >= maxEntries)
                    {
                        truncated = true;
                        return;
                    }

                    var rel = Path.GetRelativePath(fullPath, child).Replace('\\', '/');
                    entries.Add(isDir ? rel + "/" : rel);

                    if (isDir && depth < maxDepth)
                    {
                        Walk(child, depth + 1);
                    }
                }
            }

            Walk(fullPath, 1);

            var sb = new StringBuilder();
            sb.AppendLine($"Directory: {rawPath} ({entries.Count} entries{(truncated ? ", truncated" : "")})");
            foreach (var item in entries)
            {
                sb.AppendLine(item);
            }

            return Task.FromResult(ToolExecutionResult.Ok(sb.ToString().TrimEnd(), $"list_directory {rawPath}"));
        }
    }

    // ==================== 5. search_files ====================
    private sealed class SearchFilesTool : IAgentTool
    {
        private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "bin", "obj", "node_modules", ".vs", "dist"
        };

        public ToolDefinition Definition { get; } = new()
        {
            Name = "search_files",
            Description = "Search files by filename glob pattern and/or text/regex query inside the workspace.",
            RiskCategory = ToolRiskCategory.ReadOnly,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Root directory inside workspace (default '.')." },
                "pattern": { "type": "string", "description": "Optional filename glob filter, e.g. '*.cs' or '*ViewModel*'." },
                "query": { "type": "string", "description": "Optional text or regex pattern to search inside file contents." },
                "is_regex": { "type": "boolean", "description": "Treat query as regex (default false)." },
                "max_results": { "type": "integer", "description": "Maximum matches (default 60)." }
              }
            }
            """
        };

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var rawPath = GetStringArg(args, "path", ".");
            var globPattern = GetStringArg(args, "pattern");
            var query = GetStringArg(args, "query");
            var isRegex = GetBoolArg(args, "is_regex", false);
            var maxResults = Math.Clamp(GetIntArg(args, "max_results", 60), 1, 200);

            if (string.IsNullOrWhiteSpace(globPattern) && string.IsNullOrWhiteSpace(query))
            {
                return Task.FromResult(ToolExecutionResult.Fail("Provide at least 'pattern' or 'query'."));
            }

            if (!WorkspacePathGuard.TryResolveSafePath(rawPath, request.WorkspacePath, request.AllowedDirectories, out var fullPath, out var err))
            {
                return Task.FromResult(ToolExecutionResult.Fail(err));
            }

            if (!Directory.Exists(fullPath))
            {
                return Task.FromResult(ToolExecutionResult.Fail($"Directory not found: {rawPath}"));
            }

            Regex? globRegex = null;
            if (!string.IsNullOrWhiteSpace(globPattern))
            {
                var regexStr = "^" + Regex.Escape(globPattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                globRegex = new Regex(regexStr, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            }

            Regex? contentRegex = null;
            if (!string.IsNullOrWhiteSpace(query) && isRegex)
            {
                try
                {
                    contentRegex = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(ToolExecutionResult.Fail($"Invalid regex pattern: {ex.Message}"));
                }
            }

            var matches = new List<string>();

            foreach (var file in EnumerateSafeFiles(fullPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (matches.Count >= maxResults)
                {
                    break;
                }

                var rel = Path.GetRelativePath(fullPath, file).Replace('\\', '/');
                var fileName = Path.GetFileName(file);
                if (globRegex is not null && !globRegex.IsMatch(fileName) && !globRegex.IsMatch(rel))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(query))
                {
                    matches.Add(rel);
                    continue;
                }

                // Lewati file biner atau terlalu besar (> 2 MB)
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length > 2 * 1024 * 1024)
                    {
                        continue;
                    }

                    var lines = File.ReadAllLines(file, Encoding.UTF8);
                    for (var i = 0; i < lines.Length && matches.Count < maxResults; i++)
                    {
                        var line = lines[i];
                        var hit = contentRegex is not null
                            ? contentRegex.IsMatch(line)
                            : line.Contains(query, StringComparison.OrdinalIgnoreCase);

                        if (hit)
                        {
                            var snippet = line.Trim();
                            if (snippet.Length > 180)
                            {
                                snippet = snippet[..180] + "...";
                            }
                            matches.Add($"{rel}:{i + 1}: {snippet}");
                        }
                    }
                }
                catch
                {
                    // Lewati file yang tidak bisa dibaca
                }
            }

            var summaryTitle = !string.IsNullOrWhiteSpace(query) ? $"search_files \"{query}\"" : $"search_files {globPattern}";
            var output = matches.Count == 0
                ? "No matches found."
                : string.Join(Environment.NewLine, matches);

            return Task.FromResult(ToolExecutionResult.Ok(output, summaryTitle));
        }

        private static IEnumerable<string> EnumerateSafeFiles(string rootDir)
        {
            var stack = new Stack<string>();
            stack.Push(rootDir);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                IEnumerable<string> subDirs;
                IEnumerable<string> files;

                try
                {
                    subDirs = Directory.EnumerateDirectories(current);
                    files = Directory.EnumerateFiles(current);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    yield return file;
                }

                foreach (var dir in subDirs)
                {
                    var name = Path.GetFileName(dir);
                    if (!IgnoredFolders.Contains(name))
                    {
                        stack.Push(dir);
                    }
                }
            }
        }
    }

    // ==================== 6. run_command ====================
    private sealed class RunCommandTool : IAgentTool
    {
        private readonly Func<string?> _powerShellResolver;

        public RunCommandTool(Func<string?> powerShellResolver)
        {
            _powerShellResolver = powerShellResolver;
        }

        public ToolDefinition Definition { get; } = new()
        {
            Name = "run_command",
            Description = "Execute a PowerShell command in the workspace working directory with timeout and process-tree cancellation.",
            RiskCategory = ToolRiskCategory.ShellExecution,
            Source = "built-in",
            ParametersSchemaJson = """
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "PowerShell command to execute." },
                "working_directory": { "type": "string", "description": "Optional relative or absolute directory inside the workspace." },
                "timeout_seconds": { "type": "integer", "description": "Timeout in seconds 5..300 (default 60)." }
              },
              "required": ["command"]
            }
            """
        };

        public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var args = request.ParseArguments();
            var command = GetStringArg(args, "command");
            if (string.IsNullOrWhiteSpace(command))
            {
                return ToolExecutionResult.Fail("Parameter 'command' is required.");
            }

            var rawCwd = GetStringArg(args, "working_directory", ".");
            if (!WorkspacePathGuard.TryResolveSafePath(rawCwd, request.WorkspacePath, request.AllowedDirectories, out var workingDir, out var err))
            {
                return ToolExecutionResult.Fail(err);
            }

            if (!Directory.Exists(workingDir))
            {
                return ToolExecutionResult.Fail($"Working directory not found: {workingDir}");
            }

            var timeoutSec = Math.Clamp(GetIntArg(args, "timeout_seconds", 60), 5, 300);
            var shellExe = _powerShellResolver() ?? "powershell.exe";
            var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = shellExe,
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedCommand}",
                    WorkingDirectory = workingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null && stdout.Length < 48_000)
                {
                    stdout.AppendLine(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null && stderr.Length < 24_000)
                {
                    stderr.AppendLine(e.Data);
                }
            };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                // Pastikan semua async event output selesai dibaca
                process.WaitForExit();
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                var reason = cancellationToken.IsCancellationRequested
                    ? "Command cancelled by user."
                    : $"Command timed out after {timeoutSec}s.";
                return ToolExecutionResult.Fail(reason, displayTitle: $"run_command {ShortCommand(command)}");
            }
            catch (Exception ex)
            {
                TryKillProcessTree(process);
                return ToolExecutionResult.Fail($"Failed to execute command: {ex.Message}", displayTitle: $"run_command {ShortCommand(command)}");
            }

            var exitCode = process.ExitCode;
            var outText = SecretMasker.Mask(stdout.ToString().Trim());
            var errText = SecretMasker.Mask(stderr.ToString().Trim());

            var combined = new StringBuilder();
            combined.AppendLine($"Exit Code: {exitCode}");
            if (!string.IsNullOrWhiteSpace(outText))
            {
                combined.AppendLine(outText);
            }

            // Jangan bungkus stderr sebagai alert merah [STDERR] jika perintah keluar sukses (exit code 0)
            if (!string.IsNullOrWhiteSpace(errText))
            {
                if (exitCode == 0)
                {
                    combined.AppendLine(errText);
                }
                else
                {
                    combined.AppendLine("--- stderr ---");
                    combined.AppendLine(errText);
                }
            }

            var finalText = combined.ToString().Trim();
            var title = $"run_command {ShortCommand(command)}";

            return exitCode == 0
                ? ToolExecutionResult.Ok(finalText, title)
                : ToolExecutionResult.Fail($"Command exited with code {exitCode}.", finalText, title);
        }

        private static string ShortCommand(string command)
        {
            var firstLine = command.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? command;
            return firstLine.Length > 64 ? firstLine[..64] + "..." : firstLine;
        }

        private static void TryKillProcessTree(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Abaikan jika proses sudah keluar
            }
        }
    }
}
