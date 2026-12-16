using System.Runtime.CompilerServices;
using System.Text;

namespace APIDeskUI.Core.Services.Providers;

// Satu event Server-Sent Events (SSE) terstruktur
public sealed record SseEvent(string? EventType, string Data);

// Pembaca SSE deterministik yang tahan terhadap pemotongan chunk, komentar ": ping", multi-line data, dan CRLF/LF
public static class SseStreamReader
{
    public static async IAsyncEnumerable<SseEvent> ReadEventsAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);

        string? currentEvent = null;
        var dataBuilder = new StringBuilder();
        var hasData = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            // Baris kosong menandakan akhir satu frame SSE
            if (line.Length == 0)
            {
                if (hasData)
                {
                    yield return new SseEvent(currentEvent, dataBuilder.ToString());
                    currentEvent = null;
                    dataBuilder.Clear();
                    hasData = false;
                }
                else
                {
                    currentEvent = null;
                }

                continue;
            }

            // Komentar SSE seperti ": ping" atau ": OPENROUTER PROCESSING"
            if (line[0] == ':')
            {
                continue;
            }

            var colonIdx = line.IndexOf(':');
            string field;
            string value;
            if (colonIdx < 0)
            {
                field = line;
                value = string.Empty;
            }
            else
            {
                field = line[..colonIdx];
                var start = colonIdx + 1;
                if (start < line.Length && line[start] == ' ')
                {
                    start++;
                }
                value = line[start..];
            }

            if (string.Equals(field, "event", StringComparison.OrdinalIgnoreCase))
            {
                currentEvent = value.Trim();
            }
            else if (string.Equals(field, "data", StringComparison.OrdinalIgnoreCase))
            {
                if (hasData)
                {
                    dataBuilder.Append('\n');
                }
                dataBuilder.Append(value);
                hasData = true;
            }
        }

        // Flush sisa buffer jika server menutup stream tanpa baris kosong penutup
        if (hasData)
        {
            yield return new SseEvent(currentEvent, dataBuilder.ToString());
        }
    }
}
