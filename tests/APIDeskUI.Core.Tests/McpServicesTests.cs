using System.Text.Json.Nodes;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Abstractions;
using APIDeskUI.Core.Services.Mcp;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class McpServicesTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-mcp-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void McpConfigService_CrudAndQualifiedNameSanitization()
    {
        var storage = new PortableStorageService(_tempRoot);
        var configService = new McpConfigService(storage);

        configService.UpsertServer(new McpServerConfig
        {
            Name = "Local Tools",
            Type = McpServerType.LocalStdio,
            Command = "node",
            Args = ["server.js"],
            Enabled = true
        });
        configService.UpsertServer(new McpServerConfig
        {
            Name = "RemoteAPI",
            Type = McpServerType.Http,
            Url = "https://mcp.example.test/rpc",
            Enabled = true
        });

        var loaded = configService.LoadServers();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("mcp__local_tools__list_files", McpConfigService.BuildQualifiedToolName("Local Tools", "list_files"));

        configService.RemoveServer("RemoteAPI");
        Assert.Single(configService.LoadServers());
    }

    [Fact]
    public async Task StdioMcpClient_JsonRpcFramingSkipsNotificationsAndParsesTools()
    {
        // Simulasikan stream stdout server MCP: 1 baris non-JSON banner + 1 notifikasi + respons init + respons tools/list
        var serverStdout = string.Join("\n",
            "MCP server starting...",
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{\"level\":\"info\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2024-11-05\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"get_weather\",\"description\":\"Fetch weather\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"city\":{\"type\":\"string\"}}}}]}}");

        using var stdinWriter = new StringWriter();
        using var stdoutReader = new StringReader(serverStdout);

        await StdioMcpClient.SendInitializeAsync(stdinWriter, stdoutReader, CancellationToken.None);
        var resultEl = await StdioMcpClient.SendRpcRequestAsync(stdinWriter, stdoutReader, 2, "tools/list", new JsonObject(), CancellationToken.None);

        var server = new McpServerConfig { Name = "WeatherSrv", Type = McpServerType.LocalStdio };
        var tools = StdioMcpClient.ParseToolsListResult(server, resultEl);

        var single = Assert.Single(tools);
        Assert.Equal("get_weather", single.OriginalName);
        Assert.Equal("mcp__weathersrv__get_weather", single.QualifiedName);
        Assert.Contains("\"method\":\"initialize\"", stdinWriter.ToString());
        Assert.Contains("\"method\":\"notifications/initialized\"", stdinWriter.ToString());
    }

    [Fact]
    public async Task HttpSseMcpClient_HandlesStreamableHttpJsonAndSseResponses()
    {
        var handler = new StubHttpMessageHandler((req, body, _) =>
        {
            if (body!.Contains("\"method\":\"initialize\""))
            {
                var resp = StubHttpMessageHandler.JsonResponse("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2024-11-05\"}}");
                resp.Headers.Add("Mcp-Session-Id", "sess-mcp-42");
                return Task.FromResult(resp);
            }

            if (body.Contains("\"method\":\"tools/list\""))
            {
                Assert.Equal("sess-mcp-42", req.Headers.GetValues("Mcp-Session-Id").First());
                var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"search_docs\",\"description\":\"Search docs\"}]}}\n\n";
                return Task.FromResult(StubHttpMessageHandler.SseResponse(sse));
            }

            if (body.Contains("\"method\":\"tools/call\""))
            {
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(
                    "{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"Doc match #1\"}]}}"));
            }

            return Task.FromResult(StubHttpMessageHandler.JsonResponse("{}"));
        });

        var client = new HttpSseMcpClient(new HttpClient(handler));
        var server = new McpServerConfig
        {
            Name = "DocsMCP",
            Type = McpServerType.Sse,
            Url = "https://mcp.example.test/sse",
            Headers = new Dictionary<string, string> { ["X-Custom"] = "1" }
        };

        var tools = await client.ListToolsAsync(server);
        var tool = Assert.Single(tools);
        Assert.Equal("mcp__docsmcp__search_docs", tool.QualifiedName);

        var callRes = await client.CallToolAsync(server, "search_docs", "{\"q\":\"avalonia\"}");
        Assert.True(callRes.Success);
        Assert.Equal("Doc match #1", callRes.Output);
    }

    [Fact]
    public async Task McpRuntimeManager_AggregatesAndDispatchesTools()
    {
        var storage = new PortableStorageService(_tempRoot);
        var configService = new McpConfigService(storage);
        configService.UpsertServer(new McpServerConfig
        {
            Name = "FakeStdio",
            Type = McpServerType.LocalStdio,
            Command = "fake",
            Enabled = true
        });

        var fakeClient = new FakeMcpClient();
        var manager = new McpRuntimeManager(configService, fakeClient, fakeClient);

        var count = await manager.RefreshAllEnabledServersAsync();
        Assert.Equal(1, count);
        Assert.True(manager.IsMcpTool("mcp__fakestdio__ping"));

        var defs = manager.GetActiveToolDefinitions();
        Assert.Single(defs);
        Assert.Equal(ToolRiskCategory.ExternalMcp, defs[0].RiskCategory);

        var res = await manager.ExecuteToolAsync("mcp__fakestdio__ping", "{}");
        Assert.True(res.Success);
        Assert.Equal("pong!", res.Output);
    }

    private sealed class FakeMcpClient : IMcpRuntimeClient
    {
        public Task<IReadOnlyList<McpDiscoveredTool>> ListToolsAsync(McpServerConfig server, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<McpDiscoveredTool>>(
            [
                new McpDiscoveredTool
                {
                    ServerName = server.Name,
                    OriginalName = "ping",
                    QualifiedName = McpConfigService.BuildQualifiedToolName(server.Name, "ping"),
                    Description = "Ping tool"
                }
            ]);

        public Task<ToolExecutionResult> CallToolAsync(McpServerConfig server, string originalToolName, string argumentsJson, CancellationToken ct = default) =>
            Task.FromResult(ToolExecutionResult.Ok("pong!", $"{server.Name}:{originalToolName}"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
