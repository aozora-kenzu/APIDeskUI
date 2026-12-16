using System.Runtime.CompilerServices;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Providers;

// Router terpusat yang memilih adapter protokol yang tepat dan menginjeksi kredensial terenkripsi DPAPI secara otomatis
public sealed class ProviderRouterService
{
    private readonly Dictionary<ApiProtocol, ILlmProviderAdapter> _adapters;
    private readonly ProviderStoreService _providerStore;
    private readonly LogService? _logService;

    public ProviderRouterService(
        ProviderStoreService providerStore,
        IEnumerable<ILlmProviderAdapter> adapters,
        LogService? logService = null)
    {
        _providerStore = providerStore ?? throw new ArgumentNullException(nameof(providerStore));
        _logService = logService;
        _adapters = (adapters ?? throw new ArgumentNullException(nameof(adapters)))
            .ToDictionary(static a => a.Protocol);
    }

    public static ProviderRouterService CreateDefault(
        ProviderStoreService providerStore,
        HttpClient httpClient,
        LogService? logService = null)
    {
        ILlmProviderAdapter[] adapters =
        [
            new OpenAiCompatibleAdapter(httpClient),
            new AnthropicMessagesAdapter(httpClient),
            new GeminiApiAdapter(httpClient)
        ];

        return new ProviderRouterService(providerStore, adapters, logService);
    }

    public ILlmProviderAdapter ResolveAdapter(ApiProtocol protocol)
    {
        if (!_adapters.TryGetValue(protocol, out var adapter))
        {
            throw new NotSupportedException($"Protocol '{protocol}' is not registered.");
        }

        return adapter;
    }

    public async IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var adapter = ResolveAdapter(request.Profile.Protocol);
        var resolvedRequest = EnrichRequestCredentials(request);

        _logService?.Info(
            "Provider",
            $"Streaming {resolvedRequest.Profile.Protocol} -> {resolvedRequest.Profile.GetNormalizedBaseUrl()} (model: {resolvedRequest.ModelId}, tools: {resolvedRequest.Tools.Count})");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeoutSec = Math.Clamp(resolvedRequest.Profile.TimeoutSeconds, 10, 900);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        await foreach (var ev in adapter.StreamChatAsync(resolvedRequest, timeoutCts.Token).ConfigureAwait(false))
        {
            if (ev.Kind == LlmStreamEventKind.Error)
            {
                _logService?.Error("Provider", $"Stream error: {ev.ErrorMessage}");
            }

            yield return ev;
        }
    }

    public async Task<IReadOnlyList<ModelDescriptor>> FetchModelsAsync(
        ProviderProfile profile,
        string? apiKeyOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var adapter = ResolveAdapter(profile.Protocol);
        var apiKey = apiKeyOverride ?? _providerStore.GetApiKey(profile.Id);
        var headers = _providerStore.ResolveHeaders(profile);

        _logService?.Info("Provider", $"Fetching models from {profile.Name} ({profile.GetNormalizedBaseUrl()})...");
        var models = await adapter.FetchModelsAsync(profile, apiKey, headers, cancellationToken).ConfigureAwait(false);
        _logService?.Info("Provider", $"Fetched {models.Count} model(s) from {profile.Name}.");
        return models;
    }

    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        string? apiKeyOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var adapter = ResolveAdapter(profile.Protocol);
        var apiKey = apiKeyOverride ?? _providerStore.GetApiKey(profile.Id);
        var headers = _providerStore.ResolveHeaders(profile);

        var result = await adapter.TestConnectionAsync(profile, apiKey, headers, cancellationToken).ConfigureAwait(false);
        if (result.Success)
        {
            _logService?.Info("Provider", $"Connection test passed for {profile.Name}: {result.Message}");
        }
        else
        {
            _logService?.Warning("Provider", $"Connection test failed for {profile.Name}: {result.Message}");
        }

        return result;
    }

    private LlmRequest EnrichRequestCredentials(LlmRequest request)
    {
        var apiKey = string.IsNullOrWhiteSpace(request.ApiKey)
            ? _providerStore.GetApiKey(request.Profile.Id)
            : request.ApiKey;

        var headers = request.ResolvedHeaders.Count > 0
            ? request.ResolvedHeaders
            : _providerStore.ResolveHeaders(request.Profile);

        return new LlmRequest
        {
            Profile = request.Profile,
            ModelId = request.ModelId,
            ApiKey = apiKey,
            ResolvedHeaders = headers,
            SystemPrompt = request.SystemPrompt,
            Parameters = request.Parameters,
            Messages = request.Messages,
            Tools = request.Tools
        };
    }
}
