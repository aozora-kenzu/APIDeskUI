using System.Net;
using System.Text;

namespace APIDeskUI.Core.Tests;

// Mock HttpMessageHandler deterministik untuk menguji semua adapter API & self-updater secara 100% offline
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> _handler;

    public StubHttpMessageHandler(Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public List<(HttpMethod Method, Uri? Uri, Dictionary<string, string> Headers, string? Body)> CapturedRequests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
            : null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
        {
            headers[h.Key] = string.Join(", ", h.Value);
        }

        CapturedRequests.Add((request.Method, request.RequestUri, headers, body));
        return await _handler(request, body, cancellationToken).ConfigureAwait(false);
    }

    public static HttpResponseMessage SseResponse(string ssePayload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
        };

    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}
