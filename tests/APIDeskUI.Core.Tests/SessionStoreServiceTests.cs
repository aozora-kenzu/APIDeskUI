using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class SessionStoreServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-sess-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveAndLoadSession_PersistsTimelineBlocksUsageAndRedactsSecrets()
    {
        var storage = new PortableStorageService(_tempRoot);
        var store = new SessionStoreService(storage);

        var session = new ChatSessionRecord
        {
            Title = "Test API Session",
            WorkspacePath = @"C:\Projects\Demo",
            ProviderProfileId = "prov-1",
            Model = "gpt-4.1",
            Mode = AgentMode.Agent,
            TotalUsage = new TokenUsageRecord { InputTokens = 1200, OutputTokens = 350, EstimatedCostUsd = 0.0125m },
            Messages =
            [
                new ChatMessageItem
                {
                    Role = ChatRole.User,
                    Content = "Inspect with key sk-proj-SecretSessionKey1234567890"
                },
                new ChatMessageItem
                {
                    Role = ChatRole.Assistant,
                    Content = "Done inspecting.",
                    Thinking = "Checking files first.",
                    WorkedDurationSeconds = 4.2,
                    TimelineBlocks =
                    [
                        new ChatTimelineBlock { Kind = ChatTimelineBlockKind.Thought, Text = "Checking files first." },
                        new ChatTimelineBlock
                        {
                            Kind = ChatTimelineBlockKind.ToolCall,
                            ToolEvent = new ChatToolEvent
                            {
                                ToolCallId = "tc-1",
                                Title = "read_file Program.cs",
                                Kind = "read",
                                Status = "completed",
                                OutputSummary = "Bearer secret-token-abc123"
                            }
                        },
                        new ChatTimelineBlock { Kind = ChatTimelineBlockKind.Text, Text = "Done inspecting." }
                    ]
                }
            ]
        };

        store.SaveSession(session);

        var loaded = store.LoadSession(session.Id);
        Assert.NotNull(loaded);
        Assert.Equal("gpt-4.1", loaded!.Model);
        Assert.Equal(1550, loaded.TotalUsage.TotalTokens);
        Assert.DoesNotContain("sk-proj-SecretSessionKey", loaded.Messages[0].Content);
        Assert.Equal(3, loaded.Messages[1].TimelineBlocks.Count);
        Assert.DoesNotContain("secret-token-abc123", loaded.Messages[1].TimelineBlocks[1].ToolEvent!.OutputSummary);

        var md = store.ExportToMarkdown(loaded);
        Assert.Contains("# Test API Session", md);
        Assert.Contains("1,200 in / 350 out", md);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
