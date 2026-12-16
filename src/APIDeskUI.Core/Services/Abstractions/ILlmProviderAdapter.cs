using APIDeskUI.Core.Models.Providers;

namespace APIDeskUI.Core.Services.Abstractions;

// Kontrak adapter protokol Custom LLM API yang menormalisasi streaming & model discovery
public interface ILlmProviderAdapter
{
    ApiProtocol Protocol { get; }

    IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
        LlmRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModelDescriptor>> FetchModelsAsync(
        ProviderProfile profile,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders,
        CancellationToken cancellationToken = default);

    Task<ProviderConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders,
        CancellationToken cancellationToken = default);
}
