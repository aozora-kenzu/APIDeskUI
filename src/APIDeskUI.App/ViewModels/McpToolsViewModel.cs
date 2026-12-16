using System.Collections.ObjectModel;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Abstractions;
using APIDeskUI.Core.Services.Mcp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace APIDeskUI.App.ViewModels;

// Mengelola konfigurasi server MCP (stdio lokal dan HTTP/SSE remote) serta discovery tool aktif
public sealed partial class McpToolsViewModel : ObservableObject
{
    private readonly McpConfigService _configService;
    private readonly McpRuntimeManager _runtimeManager;
    private readonly Action<string, string, ToastKind> _notifyToast;

    public McpToolsViewModel(
        McpConfigService configService,
        McpRuntimeManager runtimeManager,
        Action<string, string, ToastKind> notifyToast)
    {
        _configService = configService;
        _runtimeManager = runtimeManager;
        _notifyToast = notifyToast;

        ReloadServers();
    }

    public ObservableCollection<McpServerConfig> Servers { get; } = [];
    public ObservableCollection<McpDiscoveredTool> DiscoveredTools { get; } = [];
    public McpServerType[] TransportOptions { get; } = Enum.GetValues<McpServerType>();

    [ObservableProperty] private McpServerConfig? _selectedServer;

    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private McpServerType _editType = McpServerType.LocalStdio;
    [ObservableProperty] private bool _editEnabled = true;
    [ObservableProperty] private string _editCommand = string.Empty;
    [ObservableProperty] private string _editArgsText = string.Empty;
    [ObservableProperty] private string _editUrl = string.Empty;
    [ObservableProperty] private string _editHeadersOrEnvText = string.Empty;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Configure stdio or HTTP/SSE MCP servers to extend Agent tools.";

    public bool IsStdioSelected => EditType == McpServerType.LocalStdio;
    public bool IsHttpSelected => EditType != McpServerType.LocalStdio;
    public bool HasSelectedServer => SelectedServer is not null;

    partial void OnEditTypeChanged(McpServerType value)
    {
        OnPropertyChanged(nameof(IsStdioSelected));
        OnPropertyChanged(nameof(IsHttpSelected));
    }

    partial void OnSelectedServerChanged(McpServerConfig? value)
    {
        OnPropertyChanged(nameof(HasSelectedServer));
        LoadServerIntoForm(value);
    }

    public void ReloadServers(string? selectName = null)
    {
        var current = selectName ?? SelectedServer?.Name;
        Servers.Clear();
        foreach (var s in _configService.LoadServers())
        {
            Servers.Add(s);
        }

        SelectedServer = Servers.FirstOrDefault(s => string.Equals(s.Name, current, StringComparison.OrdinalIgnoreCase))
            ?? Servers.FirstOrDefault();

        RefreshDisplayedTools();
    }

    private void LoadServerIntoForm(McpServerConfig? server)
    {
        if (server is null)
        {
            EditName = string.Empty;
            EditType = McpServerType.LocalStdio;
            EditEnabled = true;
            EditCommand = string.Empty;
            EditArgsText = string.Empty;
            EditUrl = string.Empty;
            EditHeadersOrEnvText = string.Empty;
            DiscoveredTools.Clear();
            return;
        }

        EditName = server.Name;
        EditType = server.Type;
        EditEnabled = server.Enabled;
        EditCommand = server.Command;
        EditArgsText = string.Join(" ", server.Args);
        EditUrl = server.Url;

        var kvSource = server.Type == McpServerType.LocalStdio ? server.Env : server.Headers;
        EditHeadersOrEnvText = string.Join(Environment.NewLine, kvSource.Select(static kv => $"{kv.Key}={kv.Value}"));
        RefreshDisplayedTools();
    }

    private void RefreshDisplayedTools()
    {
        DiscoveredTools.Clear();
        if (SelectedServer is null)
        {
            return;
        }

        foreach (var tool in _runtimeManager.GetDiscoveredToolsForServer(SelectedServer.Name))
        {
            DiscoveredTools.Add(tool);
        }
    }

    [RelayCommand]
    private void NewServer()
    {
        SelectedServer = null;
        EditName = $"mcp-{Servers.Count + 1}";
        EditType = McpServerType.LocalStdio;
        EditEnabled = true;
        EditCommand = "npx";
        EditArgsText = "-y @modelcontextprotocol/server-everything";
        EditUrl = string.Empty;
        EditHeadersOrEnvText = string.Empty;
    }

    [RelayCommand]
    private void SaveServer()
    {
        if (string.IsNullOrWhiteSpace(EditName))
        {
            _notifyToast("Validation Error", "MCP server name is required.", ToastKind.Error);
            return;
        }

        var kvMap = ParseKeyValueLines(EditHeadersOrEnvText);
        var server = new McpServerConfig
        {
            Name = EditName.Trim(),
            Type = EditType,
            Enabled = EditEnabled,
            Command = EditCommand.Trim(),
            Args = SplitArgs(EditArgsText),
            Url = EditUrl.Trim(),
            Env = EditType == McpServerType.LocalStdio ? kvMap : new(StringComparer.Ordinal),
            Headers = EditType != McpServerType.LocalStdio ? kvMap : new(StringComparer.Ordinal),
            Tools = ["*"]
        };

        _configService.UpsertServer(server);
        ReloadServers(server.Name);
        _notifyToast("MCP Server Saved", $"Saved '{server.Name}' (Env/Headers encrypted via Windows DPAPI).", ToastKind.Success);
    }

    [RelayCommand]
    private void DeleteSelectedServer()
    {
        if (SelectedServer is null)
        {
            return;
        }

        var name = SelectedServer.Name;
        _configService.RemoveServer(name);
        ReloadServers();
        _notifyToast("MCP Server Removed", $"Deleted '{name}'.", ToastKind.Warning);
    }

    [RelayCommand]
    private async Task TestAndRefreshSelectedAsync()
    {
        if (SelectedServer is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = $"Connecting to '{SelectedServer.Name}' and discovering tools...";
        try
        {
            var tools = await _runtimeManager.RefreshServerAsync(SelectedServer);
            RefreshDisplayedTools();
            StatusText = $"Connected to '{SelectedServer.Name}': {tools.Count} tool(s) discovered.";
            _notifyToast("MCP Tools Synced", StatusText, ToastKind.Success);
        }
        catch (Exception ex)
        {
            StatusText = SecretMasker.Mask(ex.Message);
            _notifyToast("MCP Connection Failed", StatusText, ToastKind.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAllServersAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = "Refreshing all enabled MCP servers...";
        try
        {
            var total = await _runtimeManager.RefreshAllEnabledServersAsync();
            RefreshDisplayedTools();
            StatusText = $"Discovered {total} MCP tool(s) across enabled servers.";
            _notifyToast("MCP Sync Complete", StatusText, ToastKind.Success);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static List<string> SplitArgs(string raw) =>
        raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static Dictionary<string, string> ParseKeyValueLines(string raw)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return map;
        }

        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            var eq = trimmed.IndexOf('=');
            var sep = eq >= 0 ? eq : trimmed.IndexOf(':');
            if (sep <= 0)
            {
                continue;
            }

            var key = trimmed[..sep].Trim();
            var val = trimmed[(sep + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(key))
            {
                map[key] = val;
            }
        }

        return map;
    }
}
