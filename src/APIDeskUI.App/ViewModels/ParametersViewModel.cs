using System.Collections.ObjectModel;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// Mengelola parameter inferensi default (Temperature, TopP, MaxTokens, ReasoningEffort, MaxAgentSteps) & preset System Prompt
public sealed partial class ParametersViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly Action<string, string, ToastKind> _notifyToast;

    public ParametersViewModel(
        AppSettings settings,
        Action saveSettings,
        Action<string, string, ToastKind> notifyToast)
    {
        _settings = settings;
        _saveSettings = saveSettings;
        _notifyToast = notifyToast;

        LoadFromSettings();
    }

    public ReasoningEffortLevel[] ReasoningEffortOptions { get; } = Enum.GetValues<ReasoningEffortLevel>();
    public ObservableCollection<SystemPromptPreset> Presets { get; } = [];

    [ObservableProperty] private SystemPromptPreset? _selectedPreset;
    [ObservableProperty] private string _systemPrompt = string.Empty;
    [ObservableProperty] private double _temperature = 0.3;
    [ObservableProperty] private double _topP = 1.0;
    [ObservableProperty] private int _maxOutputTokens = 4096;
    [ObservableProperty] private ReasoningEffortLevel _reasoningEffort = ReasoningEffortLevel.Off;
    [ObservableProperty] private int _maxAgentSteps = 25;

    [ObservableProperty] private string _newPresetName = string.Empty;

    public string TemperatureDisplay => Temperature.ToString("0.00");
    public string TopPDisplay => TopP.ToString("0.00");

    partial void OnTemperatureChanged(double value) => OnPropertyChanged(nameof(TemperatureDisplay));
    partial void OnTopPChanged(double value) => OnPropertyChanged(nameof(TopPDisplay));

    partial void OnSelectedPresetChanged(SystemPromptPreset? value)
    {
        if (value is not null)
        {
            SystemPrompt = value.Content;
        }
    }

    public void LoadFromSettings()
    {
        Presets.Clear();
        foreach (var preset in _settings.SystemPromptPresets)
        {
            Presets.Add(preset);
        }

        var p = _settings.DefaultParameters;
        Temperature = p.Temperature;
        TopP = p.TopP;
        MaxOutputTokens = p.MaxOutputTokens;
        ReasoningEffort = p.ReasoningEffort;
        MaxAgentSteps = p.MaxAgentSteps;

        SelectedPreset = Presets.FirstOrDefault(x => string.Equals(x.Id, p.SystemPromptPresetId, StringComparison.Ordinal))
            ?? Presets.FirstOrDefault();
        SystemPrompt = string.IsNullOrWhiteSpace(p.SystemPrompt)
            ? (SelectedPreset?.Content ?? string.Empty)
            : p.SystemPrompt;
    }

    [RelayCommand]
    private void SaveParameters()
    {
        _settings.DefaultParameters = new ModelParameters
        {
            SystemPromptPresetId = SelectedPreset?.Id ?? string.Empty,
            SystemPrompt = SystemPrompt,
            Temperature = Math.Clamp(Temperature, 0.0, 2.0),
            TopP = Math.Clamp(TopP, 0.05, 1.0),
            MaxOutputTokens = Math.Clamp(MaxOutputTokens, 128, 128000),
            ReasoningEffort = ReasoningEffort,
            MaxAgentSteps = Math.Clamp(MaxAgentSteps, 1, 50)
        };

        if (SelectedPreset is not null)
        {
            SelectedPreset.Content = SystemPrompt;
        }

        _settings.SystemPromptPresets = Presets.ToList();
        _saveSettings();
        _notifyToast("Parameters Saved", "Default model parameters and system prompt updated.", ToastKind.Success);
    }

    [RelayCommand]
    private void AddCustomPreset()
    {
        var name = NewPresetName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var preset = new SystemPromptPreset
        {
            Name = name,
            Content = SystemPrompt,
            IsBuiltIn = false
        };

        Presets.Add(preset);
        SelectedPreset = preset;
        NewPresetName = string.Empty;
        _settings.SystemPromptPresets = Presets.ToList();
        _saveSettings();
        _notifyToast("Preset Saved", $"Created system prompt preset '{name}'.", ToastKind.Success);
    }

    [RelayCommand]
    private void DeleteSelectedPreset()
    {
        if (SelectedPreset is null)
        {
            return;
        }

        if (SelectedPreset.IsBuiltIn)
        {
            _notifyToast("Built-in Preset", "Built-in presets cannot be deleted, but you can edit their content.", ToastKind.Warning);
            return;
        }

        var name = SelectedPreset.Name;
        Presets.Remove(SelectedPreset);
        SelectedPreset = Presets.FirstOrDefault();
        _settings.SystemPromptPresets = Presets.ToList();
        _saveSettings();
        _notifyToast("Preset Deleted", $"Removed preset '{name}'.", ToastKind.Info);
    }
}
