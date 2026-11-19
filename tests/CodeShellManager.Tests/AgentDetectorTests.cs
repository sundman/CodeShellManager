using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

public class AgentDetectorTests
{
    [Theory]
    [InlineData("claude", AgentKind.Claude)]
    [InlineData("claude --continue", AgentKind.Claude)]
    [InlineData("CLAUDE", AgentKind.Claude)]
    [InlineData("copilot", AgentKind.Copilot)]
    [InlineData("copilot --continue", AgentKind.Copilot)]
    [InlineData("copilot.cmd", AgentKind.Copilot)]
    [InlineData(@"C:\Users\me\AppData\Roaming\npm\copilot.cmd", AgentKind.Copilot)]
    [InlineData(@"""C:\Program Files\GitHub Copilot\copilot.exe"" --allow-all-tools", AgentKind.Copilot)]
    [InlineData("/usr/local/bin/copilot", AgentKind.Copilot)]
    [InlineData("codex", AgentKind.Codex)]
    [InlineData("gemini", AgentKind.Gemini)]
    public void Recognises_agent_programs(string command, AgentKind expected) =>
        Assert.Equal(expected, AgentDetector.Detect(command));

    [Theory]
    [InlineData("gh copilot suggest")]   // the retired gh extension — not an agent session
    [InlineData("pwsh")]
    [InlineData("cmd")]
    [InlineData("claudette")]
    [InlineData("copilot-language-server")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Everything_else_is_none(string? command)
    {
        Assert.Equal(AgentKind.None, AgentDetector.Detect(command));
        Assert.False(AgentDetector.IsAgent(command));
    }

    [Fact]
    public void Labels_are_lowercase_program_names()
    {
        Assert.Equal("copilot", AgentDetector.Label(AgentKind.Copilot));
        Assert.Equal("claude", AgentDetector.Label(AgentKind.Claude));
        Assert.Equal("", AgentDetector.Label(AgentKind.None));
        Assert.Equal("Copilot", AgentDetector.DisplayName(AgentKind.Copilot));
    }

    [Fact]
    public void Claude_agrees_with_the_stricter_claude_check_on_plain_commands()
    {
        foreach (var c in new[] { "claude", "claude --resume abc", "pwsh", "copilot" })
            Assert.Equal(ClaudeSessionService.IsClaudeCommand(c), AgentDetector.Detect(c) == AgentKind.Claude);
    }
}
