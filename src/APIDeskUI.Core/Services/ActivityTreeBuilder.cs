namespace APIDeskUI.Core.Services;

// Hasil klasifikasi satu langkah tool call agar tampil ringkas di Activity Tree
public readonly record struct ToolActionDisplay(string Verb, string Target, string Category);

// Menyusun label aksi singkat, ringkasan grup ("Explored files, ran commands"), dan durasi kerja ("Worked for 1m 4s")
public static class ActivityTreeBuilder
{
    public static string FormatDuration(double totalSeconds)
    {
        if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 1.0)
        {
            return "< 1s";
        }

        var total = (int)Math.Round(totalSeconds);
        if (total < 60)
        {
            return $"{Math.Max(1, total)}s";
        }

        var hours = total / 3600;
        var minutes = (total % 3600) / 60;
        var seconds = total % 60;

        if (hours > 0)
        {
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        }

        return seconds > 0 ? $"{minutes}m {seconds}s" : $"{minutes}m";
    }

    public static ToolActionDisplay ClassifyToolAction(string? title, string? kind)
    {
        var cleanTitle = (title ?? string.Empty).Trim();
        var cleanKind = (kind ?? string.Empty).Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(cleanTitle))
        {
            return new ToolActionDisplay("Used", string.IsNullOrEmpty(cleanKind) ? "Tool" : cleanKind, "other");
        }

        if (StartsWithOrdinalIgnoreCase(cleanTitle, "read_file ", out var rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "list_directory ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Viewing ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Reading ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Listing ", out rest) ||
            cleanKind is "read" or "view" or "list")
        {
            var rawTarget = string.IsNullOrWhiteSpace(rest) ? cleanTitle : rest;
            return new ToolActionDisplay("Analyzed", ShortenPathTarget(rawTarget), "explored");
        }

        if (StartsWithOrdinalIgnoreCase(cleanTitle, "search_files ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Searching ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Finding ", out rest) ||
            cleanKind is "search" or "grep" or "glob")
        {
            var rawTarget = string.IsNullOrWhiteSpace(rest) ? cleanTitle : rest;
            return new ToolActionDisplay("Searched", rawTarget.Trim(), "explored");
        }

        if (StartsWithOrdinalIgnoreCase(cleanTitle, "edit_file ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "write_file ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Editing ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Writing ", out rest) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Creating ", out rest) ||
            cleanKind is "edit" or "write")
        {
            var rawTarget = string.IsNullOrWhiteSpace(rest) ? cleanTitle : ShortenPathTarget(rest);
            return new ToolActionDisplay("Edited", rawTarget, "edited");
        }

        if (cleanKind is "execute" or "shell" or "command" or "powershell" ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "run_command ", out _) ||
            StartsWithOrdinalIgnoreCase(cleanTitle, "Running ", out _))
        {
            string target;
            if (StartsWithOrdinalIgnoreCase(cleanTitle, "run_command ", out var cmd1) && !string.IsNullOrWhiteSpace(cmd1))
                target = cmd1.Trim();
            else if (StartsWithOrdinalIgnoreCase(cleanTitle, "Running ", out var cmd2) && !string.IsNullOrWhiteSpace(cmd2))
                target = cmd2.Trim();
            else
                target = cleanTitle;

            return new ToolActionDisplay("Ran", target, "ran");
        }

        return new ToolActionDisplay("Used", cleanTitle, "other");
    }

    public static string BuildGroupSummary(IEnumerable<string> categories, int stepCount)
    {
        var explored = 0;
        var edited = 0;
        var ran = 0;

        foreach (var cat in categories)
        {
            switch (cat)
            {
                case "explored": explored++; break;
                case "edited": edited++; break;
                case "ran": ran++; break;
            }
        }

        var parts = new List<string>(3);
        if (explored > 0) parts.Add(explored == 1 ? "Explored file" : "Explored files");
        if (edited > 0) parts.Add(edited == 1 ? "Edited file" : "Edited files");
        if (ran > 0) parts.Add(ran == 1 ? "Ran command" : "Ran commands");

        if (parts.Count == 0)
        {
            return stepCount == 1 ? "1 agent step" : $"{stepCount} agent steps";
        }

        for (var i = 1; i < parts.Count; i++)
        {
            parts[i] = char.ToLowerInvariant(parts[i][0]) + parts[i][1..];
        }

        return string.Join(", ", parts);
    }

    private static string ShortenPathTarget(string rawTarget)
    {
        var trimmed = rawTarget.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return trimmed;
        }

        if (trimmed.Contains('\\') || trimmed.Contains('/'))
        {
            var normalized = trimmed.TrimEnd('\\', '/');
            var fileName = Path.GetFileName(normalized);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }

        return trimmed;
    }

    private static bool StartsWithOrdinalIgnoreCase(string source, string prefix, out string remainder)
    {
        if (source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            remainder = source[prefix.Length..];
            return true;
        }

        remainder = string.Empty;
        return false;
    }
}
