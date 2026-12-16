using System.Net;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using APIDeskUI.App.ViewModels;
using APIDeskUI.App.Views;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Abstractions;
using APIDeskUI.Core.Services.Agent;
using APIDeskUI.Core.Services.Mcp;
using APIDeskUI.Core.Services.Providers;

namespace APIDeskUI.App;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var storage = new PortableStorageService();
            storage.EnsureDirectories();

            var secretStore = new DpapiSecretStore(storage);
            var logService = new LogService(storage);
            var providerStore = new ProviderStoreService(storage, secretStore);

            // Satu HttpClient bersama dengan timeout tak terbatas (dikelola per-request melalui CancellationToken)
            var socketsHandler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10)
            };
            var sharedHttpClient = new HttpClient(socketsHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            ILlmProviderAdapter[] adapters =
            [
                new OpenAiCompatibleAdapter(sharedHttpClient),
                new AnthropicMessagesAdapter(sharedHttpClient),
                new GeminiApiAdapter(sharedHttpClient)
            ];

            var router = new ProviderRouterService(providerStore, adapters);
            var preflightService = new StartupPreflightService(providerStore);
            var workspaceService = new WorkspaceService();
            var sessionStore = new SessionStoreService(storage);
            var usageCostService = new UsageCostService(storage);

            var mcpConfigService = new McpConfigService(storage, secretStore);
            var stdioMcpClient = new StdioMcpClient(logService);
            var httpSseMcpClient = new HttpSseMcpClient(sharedHttpClient);
            var mcpRuntimeManager = new McpRuntimeManager(mcpConfigService, stdioMcpClient, httpSseMcpClient, logService);

            var builtInTools = new BuiltInToolRegistry();
            var approvalCoordinator = new ToolApprovalCoordinator();
            var orchestrator = new AgentOrchestratorService(
                router,
                builtInTools,
                approvalCoordinator,
                mcpRuntimeManager,
                usageCostService,
                logService);

            var updateService = new GitHubUpdateService();

            var mainVm = new MainWindowViewModel(
                storage,
                logService,
                providerStore,
                router,
                preflightService,
                workspaceService,
                sessionStore,
                mcpConfigService,
                mcpRuntimeManager,
                approvalCoordinator,
                orchestrator,
                usageCostService,
                updateService);

            desktop.MainWindow = new MainWindow(mainVm, storage);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
