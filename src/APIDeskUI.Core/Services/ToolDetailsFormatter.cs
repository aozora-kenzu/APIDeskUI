using System.Text;
using System.Text.Json;

namespace APIDeskUI.Core.Services;

// Memformat payload input dan output tool menjadi teks terstruktur yang bersih tanpa noise JSON mentah
public static class ToolDetailsFormatter
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new() { WriteIndented = true };

    public static string FormatInput(string? rawArgumentsJson, int maxLength = 1600)
    {
        if (string.IsNullOrWhiteSpace(rawArgumentsJson))
        {
            return string.Empty;
        }

        var trimmed = rawArgumentsJson.Trim();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var formatted = FormatInputElement(doc.RootElement);
            return TruncateClean(SecretMasker.Mask(NormalizeNewlines(formatted).Trim()), maxLength);
        }
        catch
        {
            return TruncateClean(SecretMasker.Mask(NormalizeNewlines(trimmed).Trim()), maxLength);
        }
    }

    public static string FormatOutput(string? rawOutput, int maxLength = 2800)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return string.Empty;
        }

        var trimmed = rawOutput.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var extracted = FormatOutputElement(doc.RootElement);
                return TruncateClean(SecretMasker.Mask(NormalizeNewlines(extracted).Trim()), maxLength);
            }
            catch
            {
                // Fallback ke plain text
            }
        }

        return TruncateClean(SecretMasker.Mask(NormalizeNewlines(trimmed).Trim()), maxLength);
    }

    private static string FormatInputElement(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return el.GetString() ?? string.Empty;
        }

        if (el.ValueKind != JsonValueKind.Object)
        {
            return el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                ? string.Empty
                : JsonSerializer.Serialize(el, PrettyJsonOptions);
        }

        var sb = new StringBuilder();

        if (TryGetString(el, "command", out var cmd))
        {
            sb.Append("$ ").AppendLine(cmd);
            if (TryGetString(el, "working_directory", out var cwd) || TryGetString(el, "cwd", out cwd))
            {
                sb.Append("Working Dir: ").AppendLine(cwd);
            }
            return sb.ToString();
        }

        if (TryGetString(el, "path", out var path) || TryGetString(el, "file_path", out path))
        {
            sb.Append("Path: ").AppendLine(path);
            if (el.TryGetProperty("start_line", out var sl) && sl.TryGetInt32(out var startLine))
            {
                var endText = el.TryGetProperty("end_line", out var eln) && eln.TryGetInt32(out var endLine)
                    ? endLine.ToString()
                    : "EOF";
                sb.AppendLine($"Lines: {startLine}..{endText}");
            }
            if (TryGetString(el, "pattern", out var pattern))
            {
                sb.Append("Pattern: ").AppendLine(pattern);
            }
            if (TryGetString(el, "query", out var query))
            {
                sb.Append("Query: ").AppendLine(query);
            }
            if (TryGetString(el, "old_text", out var oldText))
            {
                sb.AppendLine("--- old ---").AppendLine(TruncateClean(oldText, 300));
            }
            if (TryGetString(el, "new_text", out var newText))
            {
                sb.AppendLine("+++ new +++").AppendLine(TruncateClean(newText, 300));
            }
            return sb.ToString();
        }

        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            var val = prop.Value.ValueKind == JsonValueKind.String
                ? prop.Value.GetString()
                : prop.Value.GetRawText();

            if (!string.IsNullOrWhiteSpace(val))
            {
                sb.Append(prop.Name).Append(": ").AppendLine(TruncateClean(val, 400));
            }
        }

        return sb.Length > 0 ? sb.ToString() : JsonSerializer.Serialize(el, PrettyJsonOptions);
    }

    private static string FormatOutputElement(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return el.GetString() ?? string.Empty;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var lines = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && TryGetString(item, "text", out var text))
                {
                    lines.Add(text);
                }
                else
                {
                    lines.Add(item.ToString());
                }
            }
            return string.Join("\n", lines);
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("content", out var contentEl))
            {
                return FormatOutputElement(contentEl);
            }
            if (TryGetString(el, "output", out var output))
            {
                return output;
            }
            if (TryGetString(el, "result", out var result))
            {
                return result;
            }
            if (TryGetString(el, "message", out var msg))
            {
                return msg;
            }
        }

        return JsonSerializer.Serialize(el, PrettyJsonOptions);
    }

    private static bool TryGetString(JsonElement el, string propName, out string value)
    {
        if (el.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var s = prop.GetString();
            if (!string.IsNullOrWhiteSpace(s))
            {
                value = s;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string TruncateClean(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return text[..Math.Max(16, maxLength - 16)].TrimEnd() + "\n... (truncated)";
    }
}
