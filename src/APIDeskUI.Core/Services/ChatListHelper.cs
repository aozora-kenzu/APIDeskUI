using System.Text.RegularExpressions;

namespace APIDeskUI.Core.Services;

// Mengelola kelanjutan daftar bernomor (1. 2. 3.) dan daftar bullet (- / * / •) otomatis saat Shift+Enter ditekan
public static partial class ChatListHelper
{
    [GeneratedRegex(@"^([ \t]*)(\d+)\.([ \t]+)(.*)$", RegexOptions.Compiled)]
    private static partial Regex OrderedListLineRegex();

    [GeneratedRegex(@"^([ \t]*)([-*•])([ \t]+)(.*)$", RegexOptions.Compiled)]
    private static partial Regex UnorderedListLineRegex();

    public static bool TryContinueList(
        string? text,
        int caretIndex,
        out string updatedText,
        out int updatedCaretIndex)
    {
        var source = text ?? string.Empty;
        var safeCaret = Math.Clamp(caretIndex, 0, source.Length);

        updatedText = source;
        updatedCaretIndex = safeCaret;

        var lineStart = source.LastIndexOf('\n', Math.Max(0, safeCaret - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        if (safeCaret == 0)
        {
            lineStart = 0;
        }

        var rawSegment = source[lineStart..safeCaret];
        var currentLineBeforeCaret = rawSegment.TrimEnd('\r');

        var ordMatch = OrderedListLineRegex().Match(currentLineBeforeCaret);
        if (ordMatch.Success)
        {
            var indent = ordMatch.Groups[1].Value;
            var numberStr = ordMatch.Groups[2].Value;
            var space = ordMatch.Groups[3].Value;
            var body = ordMatch.Groups[4].Value;

            if (string.IsNullOrWhiteSpace(body))
            {
                updatedText = source[..lineStart] + source[safeCaret..];
                updatedCaretIndex = lineStart;
                return true;
            }

            var nextNumber = int.TryParse(numberStr, out var currentNum) ? currentNum + 1 : 1;
            var insertion = "\n" + indent + nextNumber + "." + space;
            updatedText = source[..safeCaret] + insertion + source[safeCaret..];
            updatedCaretIndex = safeCaret + insertion.Length;
            return true;
        }

        var unordMatch = UnorderedListLineRegex().Match(currentLineBeforeCaret);
        if (unordMatch.Success)
        {
            var indent = unordMatch.Groups[1].Value;
            var marker = unordMatch.Groups[2].Value;
            var space = unordMatch.Groups[3].Value;
            var body = unordMatch.Groups[4].Value;

            if (string.IsNullOrWhiteSpace(body))
            {
                updatedText = source[..lineStart] + source[safeCaret..];
                updatedCaretIndex = lineStart;
                return true;
            }

            var insertion = "\n" + indent + marker + space;
            updatedText = source[..safeCaret] + insertion + source[safeCaret..];
            updatedCaretIndex = safeCaret + insertion.Length;
            return true;
        }

        return false;
    }
}
