using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class ProviderRouterServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-router-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Router_InjectsDpapiCredentialsAndDispatchesAcrossProtocols()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);

        var profile = store.CreateFromTemplate("template-custom");
        profile.BaseUrl = "https://gateway.example.test/v1";
        profile.CustomHeaders.Add(new CustomHeaderItem
        {
            Name = "X-Gateway-Secret",
            Value = "gw-secret-value-998877",
            IsSecret = true
        });
        store.UpsertProfile(profile, "sk-custom-router-key-1234567890", updateApiKey: true);

        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.SseResponse(
                "data: {\"choices\":[{\"delta\":{\"content\":\"Routed OK\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")));

        var router = ProviderRouterService.CreateDefault(store, new HttpClient(handler));

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in router.StreamChatAsync(new LlmRequest
        {
            Profile = profile,
            ModelId = "custom-model",
            Messages = [new LlmMessage { Role = "user", Content = "Ping" }]
        }))
        {
            events.Add(ev);
        }

        var req = Assert.Single(handler.CapturedRequests);
        Assert.Equal("Bearer sk-custom-router-key-1234567890", req.Headers["Authorization"]);
        Assert.Equal("gw-secret-value-998877", req.Headers["X-Gateway-Secret"]);
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Routed OK");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
