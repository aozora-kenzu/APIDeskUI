using APIDeskUI.Core.Services;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class ActivityTreeAndFormatterTests
{
    [Fact]
    public void ActivityTreeBuilder_ClassifiesToolsFormatsDurationAndSummarizesGroups()
    {
        Assert.Equal("< 1s", ActivityTreeBuilder.FormatDuration(0.3));
        Assert.Equal("42s", ActivityTreeBuilder.FormatDuration(42.2));
        Assert.Equal("1m 15s", ActivityTreeBuilder.FormatDuration(75));

        var a1 = ActivityTreeBuilder.ClassifyToolAction("read_file src/App.cs", "read");
        Assert.Equal("Analyzed", a1.Verb);
        Assert.Equal("App.cs", a1.Target);
        Assert.Equal("explored", a1.Category);

        var a2 = ActivityTreeBuilder.ClassifyToolAction("edit_file src/Program.cs", "edit");
        Assert.Equal("Edited", a2.Verb);
        Assert.Equal("Program.cs", a2.Target);

        var a3 = ActivityTreeBuilder.ClassifyToolAction("run_command dotnet test", "execute");
        Assert.Equal("Ran", a3.Verb);
        Assert.Equal("dotnet test", a3.Target);

        var summary = ActivityTreeBuilder.BuildGroupSummary(["explored", "explored", "edited", "ran"], 4);
        Assert.Equal("Explored files, edited file, ran command", summary);
    }

    [Fact]
    public void ToolDetailsFormatter_FormatsInputsOutputsAndRedactsSecrets()
    {
        var cmdInput = ToolDetailsFormatter.FormatInput("{\"command\":\"dotnet test\",\"working_directory\":\"C:/Proj\"}");
        Assert.Contains("$ dotnet test", cmdInput);
        Assert.Contains("Working Dir: C:/Proj", cmdInput);

        var fileInput = ToolDetailsFormatter.FormatInput("{\"path\":\"src/Main.cs\",\"start_line\":1,\"end_line\":50}");
        Assert.Contains("Path: src/Main.cs", fileInput);
        Assert.Contains("Lines: 1..50", fileInput);

        var mcpOutput = ToolDetailsFormatter.FormatOutput("{\"content\":[{\"type\":\"text\",\"text\":\"Token is sk-proj-SecretToolOut1234567890\"}]}");
        Assert.DoesNotContain("sk-proj-SecretToolOut", mcpOutput);
        Assert.Contains("[REDACTED]", mcpOutput);
    }
}
