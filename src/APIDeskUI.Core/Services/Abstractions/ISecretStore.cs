namespace APIDeskUI.Core.Services.Abstractions;

// Abstraksi penyimpanan rahasia terenkripsi lokal (Windows DPAPI CurrentUser)
public interface ISecretStore
{
    string? GetSecret(string key);
    void SetSecret(string key, string value);
    void RemoveSecret(string key);
    bool HasSecret(string key);
}
