using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace APIDeskUI.Core.Services;

// Melakukan redaksi otomatis terhadap API key, token, header secret, dan kredensial pada log UI, file log, dan sesi
public static partial class SecretMasker
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const int MinShortSecretLength = 3;
    private const int FullReplaceMinLength = 6;
    private static readonly ConcurrentDictionary<string, byte> RuntimeSecrets = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Regex> ShortSecretRegexes = new(StringComparer.Ordinal);

    // Daftarkan nilai secret runtime agar selalu ter-redaksi meski formatnya kustom
    // Nilai panjang (>= 6) di-replace penuh; nilai pendek (3..5) memakai batas token agar tidak merusak kata biasa
    public static void RegisterSecret(string? secretValue)
    {
        if (string.IsNullOrWhiteSpace(secretValue))
        {
            return;
        }

        var trimmed = secretValue.Trim();
        if (trimmed.Length < MinShortSecretLength)
        {
            return;
        }

        if (trimmed.Length >= FullReplaceMinLength)
        {
            RuntimeSecrets.TryAdd(trimmed, 0);
        }
        else
        {
            ShortSecretRegexes.TryAdd(
                trimmed,
                new Regex($@"(?<![A-Za-z0-9_]){Regex.Escape(trimmed)}(?![A-Za-z0-9_])", RegexOptions.Compiled));
        }
    }

    public static void UnregisterSecret(string? secretValue)
    {
        if (string.IsNullOrWhiteSpace(secretValue))
        {
            return;
        }

        var trimmed = secretValue.Trim();
        RuntimeSecrets.TryRemove(trimmed, out _);
        ShortSecretRegexes.TryRemove(trimmed, out _);
    }

    public static void ClearRuntimeSecrets()
    {
        RuntimeSecrets.Clear();
        ShortSecretRegexes.Clear();
    }

    public static string Mask(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var output = input;

        // Redaksi nilai secret runtime panjang (terpanjang dulu agar tidak parsial)
        if (!RuntimeSecrets.IsEmpty)
        {
            foreach (var secret in RuntimeSecrets.Keys.OrderByDescending(static k => k.Length))
            {
                if (output.Contains(secret, StringComparison.Ordinal))
                {
                    output = output.Replace(secret, RedactedPlaceholder, StringComparison.Ordinal);
                }
            }
        }

        // Redaksi nilai secret runtime pendek (3..5 karakter) secara boundary-safe
        if (!ShortSecretRegexes.IsEmpty)
        {
            foreach (var kv in ShortSecretRegexes.OrderByDescending(static pair => pair.Key.Length))
            {
                if (output.Contains(kv.Key, StringComparison.Ordinal))
                {
                    output = kv.Value.Replace(output, RedactedPlaceholder);
                }
            }
        }

        output = ApiKeyPrefixRegex().Replace(output, RedactedPlaceholder);
        output = GoogleApiKeyRegex().Replace(output, RedactedPlaceholder);
        output = GitHubTokenRegex().Replace(output, RedactedPlaceholder);
        output = BearerTokenRegex().Replace(output, "$1" + RedactedPlaceholder);
        output = HeaderSecretRegex().Replace(output, "$1" + RedactedPlaceholder);
        output = EnvSecretAssignmentRegex().Replace(output, "$1" + RedactedPlaceholder);
        output = JsonSecretFieldRegex().Replace(output, "$1" + RedactedPlaceholder + "$3");

        return output;
    }

    // Kunci API umum (OpenAI sk-, Anthropic sk-ant-, OpenRouter sk-or-, Groq gsk_, HuggingFace hf_)
    [GeneratedRegex(@"\b(?:sk-(?:ant-|proj-|or-v1-|or-)?[A-Za-z0-9_\-]{16,}|gsk_[A-Za-z0-9]{16,}|hf_[A-Za-z0-9]{16,})\b", RegexOptions.Compiled)]
    private static partial Regex ApiKeyPrefixRegex();

    // Kunci API Google / Gemini (AIza...)
    [GeneratedRegex(@"\bAIza[0-9A-Za-z\-_]{24,}\b", RegexOptions.Compiled)]
    private static partial Regex GoogleApiKeyRegex();

    // Token GitHub klasik, OAuth, Fine-Grained PAT
    [GeneratedRegex(@"\b(?:github_pat_[A-Za-z0-9_]{16,}|gh[pousr]_[A-Za-z0-9_]{12,})\b", RegexOptions.Compiled)]
    private static partial Regex GitHubTokenRegex();

    // Header Authorization Bearer / Basic
    [GeneratedRegex(@"(?i)\b(Bearer\s+|Basic\s+)([A-Za-z0-9\-._~+/]+=*)", RegexOptions.Compiled)]
    private static partial Regex BearerTokenRegex();

    // Header HTTP sensitif (x-api-key, x-goog-api-key, api-key)
    [GeneratedRegex(@"(?i)(\b(?:x-api-key|x-goog-api-key|api-key)\s*:\s*)([^\s\r\n,;""']+)", RegexOptions.Compiled)]
    private static partial Regex HeaderSecretRegex();

    // Penetapan env variable sensitif
    [GeneratedRegex(@"(?i)(\b(?:OPENAI_API_KEY|ANTHROPIC_API_KEY|GEMINI_API_KEY|GOOGLE_API_KEY|OPENROUTER_API_KEY|DEEPSEEK_API_KEY|GROQ_API_KEY|API_KEY|ACCESS_TOKEN|AUTH_TOKEN)\s*[=:]\s*)(?:""([^""\r\n]+)""|'([^'\r\n]+)'|([^\s""';,]+))", RegexOptions.Compiled)]
    private static partial Regex EnvSecretAssignmentRegex();

    // Field JSON sensitif ("token": "...", "api_key": "...", "password": "...")
    [GeneratedRegex(@"(?i)(""(?:token|access_token|refresh_token|api_key|apiKey|bearer_token|password|secret|authorization)""\s*:\s*"")([^""]{4,})("")", RegexOptions.Compiled)]
    private static partial Regex JsonSecretFieldRegex();
}
