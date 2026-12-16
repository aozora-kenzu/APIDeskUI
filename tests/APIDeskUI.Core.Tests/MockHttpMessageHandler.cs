using System.Net;
using System.Text;

namespace APIDeskUI.Core.Tests;

// Mock HttpMessageHandler deterministik untuk menguji seluruh adapter & updater secara 100% offline
internal sealed class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> _handler;

    public List<(HttpMethod Method, Uri? RequestUri, Dictionary<string, string> Headers, string? Body)> RecordedRequests { get; } = [];

    public MockHttpMessageHandler(Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = null;
        if (request.Content is not null)
        {
            body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
        {
            headers[h.Key] = string.Join(", ", h.Value);
        }

        RecordedRequests.Add((request.Method, request.RequestUri, headers, body));
        return await _handler(request, body, cancellationToken).ConfigureAwait(false);
    }

    public static HttpResponseMessage SseResponse(string sseText, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(sseText, Encoding.UTF8, "text/event-stream")
        };

    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}
