using System.Text;

namespace APIDeskUI.Core.Services.Providers;

// Memisahkan tag <think>...</think> secara streaming menjadi Thought vs Text meski tag terpotong antar chunk
public sealed class ThinkTagStreamSplitter
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _buffer = new();
    private bool _inThinkBlock;

    public IEnumerable<(bool IsThought, string Text)> Push(string? delta)
    {
        if (string.IsNullOrEmpty(delta))
        {
            yield break;
        }

        _buffer.Append(delta);

        while (_buffer.Length > 0)
        {
            var content = _buffer.ToString();
            var targetTag = _inThinkBlock ? CloseTag : OpenTag;
            var idx = content.IndexOf(targetTag, StringComparison.OrdinalIgnoreCase);

            if (idx >= 0)
            {
                if (idx > 0)
                {
                    yield return (_inThinkBlock, content[..idx]);
                }

                _buffer.Remove(0, idx + targetTag.Length);
                _inThinkBlock = !_inThinkBlock;
                continue;
            }

            // Tahan suffix yang mungkin merupakan awal parsial dari tag <think> / </think>
            var partialLen = ComputeTrailingPartialTagLength(content, targetTag);
            var safeLen = content.Length - partialLen;
            if (safeLen > 0)
            {
                yield return (_inThinkBlock, content[..safeLen]);
                _buffer.Remove(0, safeLen);
            }

            break;
        }
    }

    public IEnumerable<(bool IsThought, string Text)> Flush()
    {
        if (_buffer.Length == 0)
        {
            yield break;
        }

        var remaining = _buffer.ToString();
        _buffer.Clear();
        yield return (_inThinkBlock, remaining);
    }

    private static int ComputeTrailingPartialTagLength(string content, string tag)
    {
        var maxCheck = Math.Min(content.Length, tag.Length - 1);
        for (var len = maxCheck; len >= 1; len--)
        {
            var suffix = content.AsSpan(content.Length - len, len);
            var prefix = tag.AsSpan(0, len);
            if (suffix.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return len;
            }
        }

        return 0;
    }
}
