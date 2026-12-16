using System.Text;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class SseStreamReaderTests
{
    [Fact]
    public async Task ReadEventsAsync_HandlesCommentsMultiLineDataAndCrLf()
    {
        var payload =
            ": ping keepalive\r\n" +
            "event: content_block_delta\r\n" +
            "data: {\"a\":1}\r\n" +
            "\r\n" +
            "data: line1\n" +
            "data: line2\n" +
            "\n" +
            "data: [DONE]";

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        var events = new List<SseEvent>();
        await foreach (var ev in SseStreamReader.ReadEventsAsync(ms))
        {
            events.Add(ev);
        }

        Assert.Equal(3, events.Count);
        Assert.Equal("content_block_delta", events[0].EventType);
        Assert.Equal("{\"a\":1}", events[0].Data);
        Assert.Equal("line1\nline2", events[1].Data);
        Assert.Equal("[DONE]", events[2].Data);
    }

    [Fact]
    public void ThinkTagStreamSplitter_SplitsChunkedThinkTagsAccurately()
    {
        var splitter = new ThinkTagStreamSplitter();
        var chunks = new[] { "Hel", "lo <th", "ink>step 1 ", "step 2</thi", "nk> world!" };

        var thoughts = new StringBuilder();
        var texts = new StringBuilder();

        foreach (var c in chunks)
        {
            foreach (var (isThought, seg) in splitter.Push(c))
            {
                if (isThought) thoughts.Append(seg);
                else texts.Append(seg);
            }
        }

        foreach (var (isThought, seg) in splitter.Flush())
        {
            if (isThought) thoughts.Append(seg);
            else texts.Append(seg);
        }

        Assert.Equal("step 1 step 2", thoughts.ToString());
        Assert.Equal("Hello  world!", texts.ToString());
    }
}
