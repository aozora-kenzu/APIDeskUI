using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services;

// Mengelola profil Custom API di data/providers.json dan memisahkan API key / secret headers ke DpapiSecretStore
public sealed class ProviderStoreService
{
    private readonly PortableStorageService _storage;
    private readonly ISecretStore _secretStore;
    private readonly object _syncRoot = new();

    public ProviderStoreService(PortableStorageService storage, ISecretStore secretStore)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
    }

    public List<ProviderProfile> LoadProfiles()
    {
        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            if (!File.Exists(_storage.ProvidersFilePath))
            {
                return [];
            }

            try
            {
                var json = File.ReadAllText(_storage.ProvidersFilePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<List<ProviderProfile>>(json, PortableStorageService.JsonOptions);
                return parsed ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveProfiles(IEnumerable<ProviderProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        lock (_syncRoot)
        {
            _storage.EnsureDirectories();

            // Pastikan tidak pernah ada nilai header secret tersimpan dalam plain text di data/providers.json
            var sanitized = profiles.Select(static p => new ProviderProfile
            {
                Id = string.IsNullOrWhiteSpace(p.Id) ? Guid.NewGuid().ToString("N") : p.Id.Trim(),
                Name = p.Name.Trim(),
                Protocol = p.Protocol,
                BaseUrl = p.GetNormalizedBaseUrl(),
                DefaultModel = p.DefaultModel.Trim(),
                RequiresApiKey = p.RequiresApiKey,
                TimeoutSeconds = Math.Clamp(p.TimeoutSeconds, 10, 900),
                Enabled = p.Enabled,
                DefaultPricing = p.DefaultPricing ?? new ModelPricing(),
                UpdatedAt = DateTimeOffset.UtcNow,
                CustomHeaders = (p.CustomHeaders ?? []).Select(static h => new CustomHeaderItem
                {
                    Id = string.IsNullOrWhiteSpace(h.Id) ? Guid.NewGuid().ToString("N") : h.Id.Trim(),
                    Name = h.Name.Trim(),
                    Value = h.IsSecret ? string.Empty : h.Value,
                    IsSecret = h.IsSecret
                }).Where(static h => !string.IsNullOrWhiteSpace(h.Name)).ToList(),
                Models = (p.Models ?? []).Where(static m => !string.IsNullOrWhiteSpace(m.Id)).ToList()
            }).ToList();

            var json = JsonSerializer.Serialize(sanitized, PortableStorageService.JsonOptions);
            PortableStorageService.WriteTextAtomic(_storage.ProvidersFilePath, json);
        }
    }

    public ProviderProfile UpsertProfile(ProviderProfile profile, string? apiKeyPlainText = null, bool updateApiKey = false)
    {
        ArgumentNullException.ThrowIfNull(profile);

        lock (_syncRoot)
        {
            if (string.IsNullOrWhiteSpace(profile.Id))
            {
                profile.Id = Guid.NewGuid().ToString("N");
            }

            // Simpan secret headers ke DPAPI sebelum membersihkan nilai plain text
            foreach (var header in profile.CustomHeaders)
            {
                if (string.IsNullOrWhiteSpace(header.Id))
                {
                    header.Id = Guid.NewGuid().ToString("N");
                }

                if (header.IsSecret && !string.IsNullOrWhiteSpace(header.Value))
                {
                    _secretStore.SetSecret(DpapiSecretStore.GetProviderHeaderSlot(profile.Id, header.Id), header.Value);
                    header.Value = string.Empty;
                }
            }

            if (updateApiKey)
            {
                var slot = DpapiSecretStore.GetProviderApiKeySlot(profile.Id);
                if (string.IsNullOrWhiteSpace(apiKeyPlainText))
                {
                    _secretStore.RemoveSecret(slot);
                }
                else
                {
                    _secretStore.SetSecret(slot, apiKeyPlainText);
                }
            }

            var profiles = LoadProfiles();
            var idx = profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
            profile.UpdatedAt = DateTimeOffset.UtcNow;

            if (idx >= 0)
            {
                profiles[idx] = profile;
            }
            else
            {
                profiles.Add(profile);
            }

            SaveProfiles(profiles);
            return profile;
        }
    }

    public void DeleteProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return;
        }

        lock (_syncRoot)
        {
            var profiles = LoadProfiles();
            var target = profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
            if (target is not null)
            {
                _secretStore.RemoveSecret(DpapiSecretStore.GetProviderApiKeySlot(target.Id));
                foreach (var header in target.CustomHeaders)
                {
                    _secretStore.RemoveSecret(DpapiSecretStore.GetProviderHeaderSlot(target.Id, header.Id));
                }

                profiles.Remove(target);
                SaveProfiles(profiles);
            }
        }
    }

    public ProviderProfile DuplicateProfile(string sourceProfileId)
    {
        lock (_syncRoot)
        {
            var profiles = LoadProfiles();
            var source = profiles.FirstOrDefault(p => string.Equals(p.Id, sourceProfileId, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Provider profile '{sourceProfileId}' not found.");

            var copy = new ProviderProfile
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = $"{source.Name} (Copy)",
                Protocol = source.Protocol,
                BaseUrl = source.BaseUrl,
                DefaultModel = source.DefaultModel,
                RequiresApiKey = source.RequiresApiKey,
                TimeoutSeconds = source.TimeoutSeconds,
                Enabled = source.Enabled,
                DefaultPricing = new ModelPricing
                {
                    InputPerMillionUsd = source.DefaultPricing.InputPerMillionUsd,
                    CachedInputPerMillionUsd = source.DefaultPricing.CachedInputPerMillionUsd,
                    OutputPerMillionUsd = source.DefaultPricing.OutputPerMillionUsd
                },
                Models = source.Models.Select(static m => new ModelDescriptor
                {
                    Id = m.Id,
                    DisplayName = m.DisplayName,
                    ContextWindow = m.ContextWindow,
                    SupportsTools = m.SupportsTools,
                    SupportsVision = m.SupportsVision,
                    IsManual = m.IsManual,
                    Pricing = new ModelPricing
                    {
                        InputPerMillionUsd = m.Pricing.InputPerMillionUsd,
                        CachedInputPerMillionUsd = m.Pricing.CachedInputPerMillionUsd,
                        OutputPerMillionUsd = m.Pricing.OutputPerMillionUsd
                    }
                }).ToList(),
                CustomHeaders = []
            };

            foreach (var h in source.CustomHeaders)
            {
                var newHeaderId = Guid.NewGuid().ToString("N");
                copy.CustomHeaders.Add(new CustomHeaderItem
                {
                    Id = newHeaderId,
                    Name = h.Name,
                    Value = h.IsSecret ? string.Empty : h.Value,
                    IsSecret = h.IsSecret
                });

                if (h.IsSecret)
                {
                    var secretVal = _secretStore.GetSecret(DpapiSecretStore.GetProviderHeaderSlot(source.Id, h.Id));
                    if (!string.IsNullOrWhiteSpace(secretVal))
                    {
                        _secretStore.SetSecret(DpapiSecretStore.GetProviderHeaderSlot(copy.Id, newHeaderId), secretVal);
                    }
                }
            }

            var existingKey = GetApiKey(source.Id);
            return UpsertProfile(copy, existingKey, updateApiKey: !string.IsNullOrWhiteSpace(existingKey));
        }
    }

    public ProviderProfile CreateFromTemplate(string templateId)
    {
        var template = ProviderProfileTemplates.CreateBuiltInTemplates()
            .FirstOrDefault(t => string.Equals(t.Id, templateId, StringComparison.OrdinalIgnoreCase))
            ?? ProviderProfileTemplates.CreateBuiltInTemplates().Last();

        return new ProviderProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = template.Name,
            Protocol = template.Protocol,
            BaseUrl = template.BaseUrl,
            DefaultModel = template.DefaultModel,
            RequiresApiKey = template.RequiresApiKey,
            TimeoutSeconds = template.TimeoutSeconds,
            Enabled = true,
            CustomHeaders = template.CustomHeaders.Select(static h => new CustomHeaderItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = h.Name,
                Value = h.Value,
                IsSecret = h.IsSecret
            }).ToList(),
            Models = template.Models.Select(static m => new ModelDescriptor
            {
                Id = m.Id,
                DisplayName = m.DisplayName,
                ContextWindow = m.ContextWindow,
                SupportsTools = m.SupportsTools,
                SupportsVision = m.SupportsVision,
                IsManual = m.IsManual,
                Pricing = new ModelPricing
                {
                    InputPerMillionUsd = m.Pricing.InputPerMillionUsd,
                    CachedInputPerMillionUsd = m.Pricing.CachedInputPerMillionUsd,
                    OutputPerMillionUsd = m.Pricing.OutputPerMillionUsd
                }
            }).ToList(),
            DefaultPricing = new ModelPricing
            {
                InputPerMillionUsd = template.DefaultPricing.InputPerMillionUsd,
                CachedInputPerMillionUsd = template.DefaultPricing.CachedInputPerMillionUsd,
                OutputPerMillionUsd = template.DefaultPricing.OutputPerMillionUsd
            }
        };
    }

    public string? GetApiKey(string profileId) =>
        string.IsNullOrWhiteSpace(profileId)
            ? null
            : _secretStore.GetSecret(DpapiSecretStore.GetProviderApiKeySlot(profileId));

    public bool HasApiKey(string profileId) =>
        !string.IsNullOrWhiteSpace(profileId) &&
        _secretStore.HasSecret(DpapiSecretStore.GetProviderApiKeySlot(profileId));

    public Dictionary<string, string> ResolveHeaders(ProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in profile.CustomHeaders)
        {
            if (string.IsNullOrWhiteSpace(header.Name))
            {
                continue;
            }

            var value = header.IsSecret
                ? _secretStore.GetSecret(DpapiSecretStore.GetProviderHeaderSlot(profile.Id, header.Id))
                : header.Value;

            if (!string.IsNullOrWhiteSpace(value))
            {
                result[header.Name.Trim()] = value.Trim();
            }
        }

        return result;
    }

    public void MergeDiscoveredModels(string profileId, IEnumerable<ModelDescriptor> discoveredModels)
    {
        ArgumentNullException.ThrowIfNull(discoveredModels);

        lock (_syncRoot)
        {
            var profiles = LoadProfiles();
            var target = profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
            if (target is null)
            {
                return;
            }

            // Pertahankan model manual dan pricing yang sudah dikonfigurasi user
            var existingById = target.Models.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
            var merged = new Dictionary<string, ModelDescriptor>(StringComparer.OrdinalIgnoreCase);

            foreach (var manual in target.Models.Where(static m => m.IsManual))
            {
                merged[manual.Id] = manual;
            }

            foreach (var disc in discoveredModels)
            {
                if (string.IsNullOrWhiteSpace(disc.Id))
                {
                    continue;
                }

                if (merged.TryGetValue(disc.Id, out var already))
                {
                    if (string.IsNullOrWhiteSpace(already.DisplayName))
                    {
                        already.DisplayName = disc.DisplayName;
                    }
                    continue;
                }

                if (existingById.TryGetValue(disc.Id, out var prev) && prev.Pricing.HasPricing)
                {
                    disc.Pricing = prev.Pricing;
                }

                merged[disc.Id] = disc;
            }

            target.Models = merged.Values
                .OrderByDescending(static m => m.IsManual)
                .ThenBy(static m => m.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (string.IsNullOrWhiteSpace(target.DefaultModel) && target.Models.Count > 0)
            {
                target.DefaultModel = target.Models[0].Id;
            }

            SaveProfiles(profiles);
        }
    }
}
