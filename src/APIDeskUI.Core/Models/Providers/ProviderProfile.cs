namespace APIDeskUI.Core.Models.Providers;

// Protokol Custom API yang didukung APIDeskUI
public enum ApiProtocol
{
    OpenAiCompatible = 0,
    AnthropicMessages = 1,
    GoogleGemini = 2
}

// Header HTTP kustom per profil provider (nilai secret disimpan di DpapiSecretStore)
public sealed class CustomHeaderItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public bool IsSecret { get; set; }
}

// Tarif estimasi biaya per 1 juta token (USD)
public sealed class ModelPricing
{
    public decimal InputPerMillionUsd { get; set; }
    public decimal CachedInputPerMillionUsd { get; set; }
    public decimal OutputPerMillionUsd { get; set; }

    public bool HasPricing =>
        InputPerMillionUsd > 0m || CachedInputPerMillionUsd > 0m || OutputPerMillionUsd > 0m;
}

// Metadata satu model pada profil provider (hasil auto-fetch /models atau input manual)
public sealed class ModelDescriptor
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int ContextWindow { get; set; } = 128000;
    public bool SupportsTools { get; set; } = true;
    public bool SupportsVision { get; set; } = true;
    public bool IsManual { get; set; }
    public ModelPricing Pricing { get; set; } = new();

    public string EffectiveLabel => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;
}

// Definisi satu profil endpoint Custom API (non-rahasia disimpan di data/providers.json)
public sealed class ProviderProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Custom OpenAI-Compatible";
    public ApiProtocol Protocol { get; set; } = ApiProtocol.OpenAiCompatible;
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string DefaultModel { get; set; } = string.Empty;
    public bool RequiresApiKey { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 180;
    public bool Enabled { get; set; } = true;
    public List<CustomHeaderItem> CustomHeaders { get; set; } = [];
    public List<ModelDescriptor> Models { get; set; } = [];
    public ModelPricing DefaultPricing { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string GetNormalizedBaseUrl() => BaseUrl.Trim().TrimEnd('/');
}

// Template siap pakai untuk membuat profil provider baru dengan cepat
public static class ProviderProfileTemplates
{
    public static IReadOnlyList<ProviderProfile> CreateBuiltInTemplates() =>
    [
        new ProviderProfile
        {
            Id = "template-openrouter",
            Name = "OpenRouter",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "https://openrouter.ai/api/v1",
            DefaultModel = "anthropic/claude-sonnet-4",
            RequiresApiKey = true,
            CustomHeaders =
            [
                new CustomHeaderItem { Name = "HTTP-Referer", Value = "https://botsec.dev", IsSecret = false },
                new CustomHeaderItem { Name = "X-Title", Value = "APIDeskUI", IsSecret = false }
            ],
            Models =
            [
                new ModelDescriptor { Id = "anthropic/claude-sonnet-4", DisplayName = "Claude Sonnet 4", IsManual = true },
                new ModelDescriptor { Id = "openai/gpt-4.1", DisplayName = "GPT-4.1", IsManual = true },
                new ModelDescriptor { Id = "deepseek/deepseek-r1", DisplayName = "DeepSeek R1", IsManual = true }
            ]
        },
        new ProviderProfile
        {
            Id = "template-deepseek",
            Name = "DeepSeek API",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "https://api.deepseek.com/v1",
            DefaultModel = "deepseek-chat",
            RequiresApiKey = true,
            Models =
            [
                new ModelDescriptor
                {
                    Id = "deepseek-chat",
                    DisplayName = "DeepSeek Chat",
                    IsManual = true,
                    Pricing = new ModelPricing { InputPerMillionUsd = 0.27m, CachedInputPerMillionUsd = 0.07m, OutputPerMillionUsd = 1.10m }
                },
                new ModelDescriptor
                {
                    Id = "deepseek-reasoner",
                    DisplayName = "DeepSeek Reasoner (R1)",
                    IsManual = true,
                    Pricing = new ModelPricing { InputPerMillionUsd = 0.55m, CachedInputPerMillionUsd = 0.14m, OutputPerMillionUsd = 2.19m }
                }
            ]
        },
        new ProviderProfile
        {
            Id = "template-groq",
            Name = "Groq",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "https://api.groq.com/openai/v1",
            DefaultModel = "llama-3.3-70b-versatile",
            RequiresApiKey = true,
            Models =
            [
                new ModelDescriptor { Id = "llama-3.3-70b-versatile", DisplayName = "Llama 3.3 70B", IsManual = true }
            ]
        },
        new ProviderProfile
        {
            Id = "template-ollama",
            Name = "Ollama (Local)",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "http://localhost:11434/v1",
            DefaultModel = "qwen2.5-coder:14b",
            RequiresApiKey = false,
            TimeoutSeconds = 300,
            Models =
            [
                new ModelDescriptor { Id = "qwen2.5-coder:14b", DisplayName = "Qwen 2.5 Coder 14B", IsManual = true }
            ]
        },
        new ProviderProfile
        {
            Id = "template-lmstudio",
            Name = "LM Studio (Local)",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "http://localhost:1234/v1",
            DefaultModel = "local-model",
            RequiresApiKey = false,
            TimeoutSeconds = 300,
            Models =
            [
                new ModelDescriptor { Id = "local-model", DisplayName = "Local Model", IsManual = true }
            ]
        },
        new ProviderProfile
        {
            Id = "template-anthropic",
            Name = "Anthropic Messages",
            Protocol = ApiProtocol.AnthropicMessages,
            BaseUrl = "https://api.anthropic.com/v1",
            DefaultModel = "claude-sonnet-4-20250514",
            RequiresApiKey = true,
            Models =
            [
                new ModelDescriptor
                {
                    Id = "claude-sonnet-4-20250514",
                    DisplayName = "Claude Sonnet 4",
                    IsManual = true,
                    Pricing = new ModelPricing { InputPerMillionUsd = 3.00m, CachedInputPerMillionUsd = 0.30m, OutputPerMillionUsd = 15.00m }
                }
            ]
        },
        new ProviderProfile
        {
            Id = "template-gemini",
            Name = "Google Gemini API",
            Protocol = ApiProtocol.GoogleGemini,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
            DefaultModel = "gemini-2.5-pro",
            RequiresApiKey = true,
            Models =
            [
                new ModelDescriptor
                {
                    Id = "gemini-2.5-pro",
                    DisplayName = "Gemini 2.5 Pro",
                    IsManual = true,
                    Pricing = new ModelPricing { InputPerMillionUsd = 1.25m, CachedInputPerMillionUsd = 0.31m, OutputPerMillionUsd = 10.00m }
                },
                new ModelDescriptor
                {
                    Id = "gemini-2.5-flash",
                    DisplayName = "Gemini 2.5 Flash",
                    IsManual = true,
                    Pricing = new ModelPricing { InputPerMillionUsd = 0.15m, CachedInputPerMillionUsd = 0.0375m, OutputPerMillionUsd = 0.60m }
                }
            ]
        },
        new ProviderProfile
        {
            Id = "template-custom",
            Name = "Custom Endpoint",
            Protocol = ApiProtocol.OpenAiCompatible,
            BaseUrl = "https://api.example.com/v1",
            DefaultModel = "custom-model",
            RequiresApiKey = true
        }
    ];
}
