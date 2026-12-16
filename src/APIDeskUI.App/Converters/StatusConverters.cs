using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using APIDeskUI.App.ViewModels;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services;

namespace APIDeskUI.App.Converters;

// Kumpulan value converter untuk status preflight, mode agent, protokol API, log level, dan chat bubble
public static class StatusConverters
{
    public static readonly IValueConverter PreflightStatusBrush =
        new FuncValueConverter<StartupPreflightStatus, IBrush>(state => state switch
        {
            StartupPreflightStatus.Ready => Brush("#3fb950"),
            StartupPreflightStatus.ReadyWithWarnings => Brush("#e3b341"),
            StartupPreflightStatus.ApiKeyMissing => Brush("#d29922"),
            StartupPreflightStatus.ProviderMissing => Brush("#f85149"),
            _ => Brush("#8b949e")
        });

    public static readonly IValueConverter ProtocolBrush =
        new FuncValueConverter<ApiProtocol, IBrush>(proto => proto switch
        {
            ApiProtocol.OpenAiCompatible => Brush("#58a6ff"),
            ApiProtocol.AnthropicMessages => Brush("#bc8cff"),
            ApiProtocol.GoogleGemini => Brush("#3fb950"),
            _ => Brush("#8b949e")
        });

    public static readonly IValueConverter AgentModeBrush =
        new FuncValueConverter<AgentMode, IBrush>(mode => mode switch
        {
            AgentMode.Agent => Brush("#58a6ff"),
            AgentMode.ChatOnly => Brush("#3fb950"),
            _ => Brush("#8b949e")
        });

    public static readonly IValueConverter LogLevelBrush =
        new FuncValueConverter<AppLogLevel, IBrush>(level => level switch
        {
            AppLogLevel.Error => Brush("#f85149"),
            AppLogLevel.Warning => Brush("#e3b341"),
            AppLogLevel.Debug => Brush("#7d8590"),
            _ => Brush("#58a6ff")
        });

    public static readonly IValueConverter ChatRoleBadgeBrush =
        new FuncValueConverter<ChatRole, IBrush>(role => role switch
        {
            ChatRole.User => Brush("#2f81f7"),
            ChatRole.Assistant => Brush("#bc8cff"),
            _ => Brush("#d29922")
        });

    public static readonly IValueConverter ChatRoleCardBrush =
        new FuncValueConverter<ChatRole, IBrush>(role => role switch
        {
            ChatRole.User => Brush("#161b22"),
            ChatRole.Assistant => Brush("#0d1117"),
            _ => Brush("#010409")
        });

    public static readonly IValueConverter ChatRoleLabel =
        new FuncValueConverter<ChatRole, string>(role => role switch
        {
            ChatRole.User => "YOU",
            ChatRole.Assistant => "ASSISTANT",
            _ => "SYSTEM"
        });

    public static readonly IValueConverter ToolStatusBrush =
        new FuncValueConverter<string?, IBrush>(status => (status ?? string.Empty).ToLowerInvariant() switch
        {
            "completed" or "done" or "succeeded" => Brush("#3fb950"),
            "failed" or "error" or "denied" or "cancelled" => Brush("#f85149"),
            "in_progress" or "running" => Brush("#58a6ff"),
            _ => Brush("#d29922")
        });

    public static readonly IValueConverter NonEmptyStringToBool =
        new FuncValueConverter<string?, bool>(s => !string.IsNullOrWhiteSpace(s));

    public static readonly IValueConverter IntGreaterThanZeroToBool =
        new FuncValueConverter<int, bool>(n => n > 0);

    public static readonly IValueConverter MaximizeGlyphConverter =
        new FuncValueConverter<bool, string>(isMax => isMax ? "❐" : "□");

    public static readonly IValueConverter ToastKindBrush =
        new FuncValueConverter<ToastKind, IBrush>(kind => kind switch
        {
            ToastKind.Success => Brush("#3fb950"),
            ToastKind.Warning => Brush("#d29922"),
            ToastKind.Error => Brush("#f85149"),
            _ => Brush("#58a6ff")
        });

    public static readonly IValueConverter RiskCategoryBrush =
        new FuncValueConverter<ToolRiskCategory, IBrush>(risk => risk switch
        {
            ToolRiskCategory.ReadOnly => Brush("#3fb950"),
            ToolRiskCategory.WorkspaceWrite => Brush("#d29922"),
            ToolRiskCategory.ShellExecution => Brush("#f85149"),
            ToolRiskCategory.ExternalMcp => Brush("#bc8cff"),
            _ => Brush("#8b949e")
        });

    public static readonly IValueConverter BoolToChevron =
        new FuncValueConverter<bool, string>(expanded => expanded ? "▾" : "▸");

    public static readonly IValueConverter AttachmentDisplayName =
        new FuncValueConverter<string?, string>(path => PortableStorageService.GetDisplayNameForAttachment(path ?? string.Empty));

    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static SolidColorBrush Brush(string hex) =>
        BrushCache.GetOrAdd(hex, static h => new SolidColorBrush(Color.Parse(h)));
}

// Membandingkan nilai enum/string dengan parameter di XAML (mis. tab aktif Settings)
public sealed class EqualsParameterConverter : IValueConverter
{
    public static readonly EqualsParameterConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null)
        {
            return false;
        }

        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
