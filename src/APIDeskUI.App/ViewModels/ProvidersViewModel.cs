using System.Collections.ObjectModel;
using System.Globalization;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// Mengelola multi-profil Custom API (OpenAI-Compatible, Anthropic, Gemini), API key DPAPI, custom headers, fetch /models, dan pricing
public sealed partial class ProvidersViewModel : ObservableObject
{
    private readonly ProviderStoreService _providerStore;
    private readonly ProviderRouterService _router;
    private readonly Action<string, string, ToastKind> _notifyToast;
    private readonly Action _onProfilesChanged;

    public ProvidersViewModel(
        ProviderStoreService providerStore,
        ProviderRouterService router,
        Action<string, string, ToastKind> notifyToast,
        Action onProfilesChanged)
    {
        _providerStore = providerStore;
        _router = router;
        _notifyToast = notifyToast;
        _onProfilesChanged = onProfilesChanged;

        foreach (var tpl in ProviderProfileTemplates.CreateBuiltInTemplates())
        {
            Templates.Add(tpl);
        }

        ReloadProfiles();
    }

    public ObservableCollection<ProviderProfile> Profiles { get; } = [];
    public ObservableCollection<ProviderProfile> Templates { get; } = [];
    public ObservableCollection<HeaderDraftItem> DraftHeaders { get; } = [];
    public ObservableCollection<ModelDescriptor> DraftModels { get; } = [];

    public ApiProtocol[] ProtocolOptions { get; } = Enum.GetValues<ApiProtocol>();

    [ObservableProperty] private ProviderProfile? _selectedProfile;
    [ObservableProperty] private ProviderProfile? _selectedTemplate;

    // Form editor fields
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private ApiProtocol _editProtocol = ApiProtocol.OpenAiCompatible;
    [ObservableProperty] private string _editBaseUrl = string.Empty;
    [ObservableProperty] private string _editDefaultModel = string.Empty;
    [ObservableProperty] private bool _editRequiresApiKey = true;
    [ObservableProperty] private int _editTimeoutSeconds = 180;
    [ObservableProperty] private bool _editEnabled = true;

    [ObservableProperty] private string _editApiKeyInput = string.Empty;
    [ObservableProperty] private bool _hasStoredApiKey;

    [ObservableProperty] private string _editInputPriceText = "0";
    [ObservableProperty] private string _editCachedPriceText = "0";
    [ObservableProperty] private string _editOutputPriceText = "0";

    // Input tambah header & model manual
    [ObservableProperty] private string _newHeaderName = string.Empty;
    [ObservableProperty] private string _newHeaderValue = string.Empty;
    [ObservableProperty] private bool _newHeaderIsSecret;

    [ObservableProperty] private string _newManualModelId = string.Empty;
    [ObservableProperty] private string _newManualModelLabel = string.Empty;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _connectionStatusText = string.Empty;
    [ObservableProperty] private bool _connectionStatusIsError;

    public bool HasSelectedProfile => SelectedProfile is not null;

    partial void OnSelectedProfileChanged(ProviderProfile? value)
    {
        OnPropertyChanged(nameof(HasSelectedProfile));
        LoadProfileIntoForm(value);
    }

    public void ReloadProfiles(string? selectId = null)
    {
        var currentId = selectId ?? SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var p in _providerStore.LoadProfiles())
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => string.Equals(p.Id, currentId, StringComparison.Ordinal))
            ?? Profiles.FirstOrDefault();
    }

    private void LoadProfileIntoForm(ProviderProfile? profile)
    {
        DraftHeaders.Clear();
        DraftModels.Clear();
        ConnectionStatusText = string.Empty;
        ConnectionStatusIsError = false;
        EditApiKeyInput = string.Empty;

        if (profile is null)
        {
            EditName = string.Empty;
            EditProtocol = ApiProtocol.OpenAiCompatible;
            EditBaseUrl = string.Empty;
            EditDefaultModel = string.Empty;
            EditRequiresApiKey = true;
            EditTimeoutSeconds = 180;
            EditEnabled = true;
            HasStoredApiKey = false;
            EditInputPriceText = "0";
            EditCachedPriceText = "0";
            EditOutputPriceText = "0";
            return;
        }

        EditName = profile.Name;
        EditProtocol = profile.Protocol;
        EditBaseUrl = profile.BaseUrl;
        EditDefaultModel = profile.DefaultModel;
        EditRequiresApiKey = profile.RequiresApiKey;
        EditTimeoutSeconds = profile.TimeoutSeconds;
        EditEnabled = profile.Enabled;
        HasStoredApiKey = _providerStore.HasApiKey(profile.Id);

        EditInputPriceText = profile.DefaultPricing.InputPerMillionUsd.ToString("0.####", CultureInfo.InvariantCulture);
        EditCachedPriceText = profile.DefaultPricing.CachedInputPerMillionUsd.ToString("0.####", CultureInfo.InvariantCulture);
        EditOutputPriceText = profile.DefaultPricing.OutputPerMillionUsd.ToString("0.####", CultureInfo.InvariantCulture);

        foreach (var h in profile.CustomHeaders)
        {
            DraftHeaders.Add(new HeaderDraftItem
            {
                Id = h.Id,
                Name = h.Name,
                Value = h.IsSecret ? string.Empty : h.Value,
                IsSecret = h.IsSecret,
                HasStoredSecret = h.IsSecret
            });
        }

        foreach (var m in profile.Models)
        {
            DraftModels.Add(m);
        }
    }

    [RelayCommand]
    private void CreateProfileFromTemplate(string? templateId)
    {
        var id = string.IsNullOrWhiteSpace(templateId)
            ? (SelectedTemplate?.Id ?? "template-custom")
            : templateId;

        var created = _providerStore.CreateFromTemplate(id);
        _providerStore.UpsertProfile(created);
        ReloadProfiles(created.Id);
        _onProfilesChanged();
        _notifyToast("Provider Added", $"Created profile '{created.Name}'. Configure API key if required and save.", ToastKind.Success);
    }

    [RelayCommand]
    private void DuplicateSelectedProfile()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var copy = _providerStore.DuplicateProfile(SelectedProfile.Id);
        ReloadProfiles(copy.Id);
        _onProfilesChanged();
        _notifyToast("Profile Duplicated", $"Created '{copy.Name}'.", ToastKind.Info);
    }

    [RelayCommand]
    private void DeleteSelectedProfile()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var name = SelectedProfile.Name;
        _providerStore.DeleteProfile(SelectedProfile.Id);
        ReloadProfiles();
        _onProfilesChanged();
        _notifyToast("Profile Deleted", $"Removed provider '{name}' and purged its DPAPI secrets.", ToastKind.Warning);
    }

    [RelayCommand]
    private void ClearStoredApiKey()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        _providerStore.UpsertProfile(SelectedProfile, apiKeyPlainText: null, updateApiKey: true);
        HasStoredApiKey = false;
        EditApiKeyInput = string.Empty;
        _onProfilesChanged();
        _notifyToast("API Key Cleared", $"Removed encrypted API key for '{SelectedProfile.Name}'.", ToastKind.Info);
    }

    [RelayCommand]
    private void AddDraftHeader()
    {
        if (string.IsNullOrWhiteSpace(NewHeaderName))
        {
            return;
        }

        DraftHeaders.Add(new HeaderDraftItem
        {
            Name = NewHeaderName.Trim(),
            Value = NewHeaderValue.Trim(),
            IsSecret = NewHeaderIsSecret
        });

        NewHeaderName = string.Empty;
        NewHeaderValue = string.Empty;
        NewHeaderIsSecret = false;
    }

    [RelayCommand]
    private void RemoveDraftHeader(HeaderDraftItem? item)
    {
        if (item is not null)
        {
            DraftHeaders.Remove(item);
        }
    }

    [RelayCommand]
    private void AddManualModel()
    {
        var id = NewManualModelId.Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        if (DraftModels.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            _notifyToast("Model Exists", $"Model '{id}' is already in the list.", ToastKind.Warning);
            return;
        }

        var label = string.IsNullOrWhiteSpace(NewManualModelLabel) ? id : NewManualModelLabel.Trim();
        DraftModels.Insert(0, new ModelDescriptor
        {
            Id = id,
            DisplayName = label,
            IsManual = true
        });

        if (string.IsNullOrWhiteSpace(EditDefaultModel))
        {
            EditDefaultModel = id;
        }

        NewManualModelId = string.Empty;
        NewManualModelLabel = string.Empty;
    }

    [RelayCommand]
    private void RemoveDraftModel(ModelDescriptor? model)
    {
        if (model is not null)
        {
            DraftModels.Remove(model);
        }
    }

    [RelayCommand]
    private void SaveSelectedProfile()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(EditName) || string.IsNullOrWhiteSpace(EditBaseUrl))
        {
            _notifyToast("Validation Error", "Profile Name and Base URL are required.", ToastKind.Error);
            return;
        }

        var updated = BuildProfileFromForm(SelectedProfile.Id);
        var shouldUpdateKey = !string.IsNullOrWhiteSpace(EditApiKeyInput);
        _providerStore.UpsertProfile(updated, shouldUpdateKey ? EditApiKeyInput : null, updateApiKey: shouldUpdateKey);

        EditApiKeyInput = string.Empty;
        ReloadProfiles(updated.Id);
        _onProfilesChanged();
        _notifyToast("Profile Saved", $"Saved '{updated.Name}' to portable data/providers.json.", ToastKind.Success);
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (SelectedProfile is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        ConnectionStatusIsError = false;
        ConnectionStatusText = "Testing endpoint connection...";

        try
        {
            var probe = BuildProfileFromForm(SelectedProfile.Id);
            var keyOverride = string.IsNullOrWhiteSpace(EditApiKeyInput) ? null : EditApiKeyInput.Trim();
            var result = await _router.TestConnectionAsync(probe, keyOverride);

            ConnectionStatusIsError = !result.Success;
            ConnectionStatusText = result.Message;
            _notifyToast(
                result.Success ? "Connection OK" : "Connection Failed",
                result.Message,
                result.Success ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex)
        {
            ConnectionStatusIsError = true;
            ConnectionStatusText = SecretMasker.Mask(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task FetchModelsAsync()
    {
        if (SelectedProfile is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        ConnectionStatusIsError = false;
        ConnectionStatusText = "Fetching /models catalog...";

        try
        {
            // Simpan perubahan URL/header terlebih dahulu agar konsisten
            var probe = BuildProfileFromForm(SelectedProfile.Id);
            var keyOverride = string.IsNullOrWhiteSpace(EditApiKeyInput) ? null : EditApiKeyInput.Trim();
            if (!string.IsNullOrWhiteSpace(keyOverride))
            {
                _providerStore.UpsertProfile(probe, keyOverride, updateApiKey: true);
                EditApiKeyInput = string.Empty;
            }
            else
            {
                _providerStore.UpsertProfile(probe);
            }

            var discovered = await _router.FetchModelsAsync(probe, keyOverride);
            _providerStore.MergeDiscoveredModels(probe.Id, discovered);
            ReloadProfiles(probe.Id);
            _onProfilesChanged();

            ConnectionStatusIsError = false;
            ConnectionStatusText = $"Synced {discovered.Count} model(s) from endpoint.";
            _notifyToast("Models Synced", $"Discovered {discovered.Count} model(s) for '{probe.Name}'.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            ConnectionStatusIsError = true;
            ConnectionStatusText = SecretMasker.Mask(ex.Message);
            _notifyToast("Fetch Models Failed", ConnectionStatusText, ToastKind.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private ProviderProfile BuildProfileFromForm(string id)
    {
        decimal.TryParse(EditInputPriceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var inPrice);
        decimal.TryParse(EditCachedPriceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var cachePrice);
        decimal.TryParse(EditOutputPriceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var outPrice);

        return new ProviderProfile
        {
            Id = id,
            Name = EditName.Trim(),
            Protocol = EditProtocol,
            BaseUrl = EditBaseUrl.Trim().TrimEnd('/'),
            DefaultModel = EditDefaultModel.Trim(),
            RequiresApiKey = EditRequiresApiKey,
            TimeoutSeconds = Math.Clamp(EditTimeoutSeconds, 10, 900),
            Enabled = EditEnabled,
            DefaultPricing = new ModelPricing
            {
                InputPerMillionUsd = Math.Max(0m, inPrice),
                CachedInputPerMillionUsd = Math.Max(0m, cachePrice),
                OutputPerMillionUsd = Math.Max(0m, outPrice)
            },
            CustomHeaders = DraftHeaders.Select(static h => new CustomHeaderItem
            {
                Id = h.Id,
                Name = h.Name.Trim(),
                Value = h.Value.Trim(),
                IsSecret = h.IsSecret
            }).Where(static h => !string.IsNullOrWhiteSpace(h.Name)).ToList(),
            Models = DraftModels.ToList()
        };
    }
}
