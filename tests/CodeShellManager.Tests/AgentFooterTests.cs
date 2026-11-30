using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary>
/// <see cref="AgentFooterParser"/>. The first two screens are Copilot CLI's bottom bar as
/// captured from a real session (Interactive / Manual Approval and Allow All).
/// </summary>
public class AgentFooterTests
{
    private static readonly string[] CopilotManual =
    [
        "  If you want the editor link back, open the editor in this repo and restart the CLI session.",
        "",
        " C:\\Tfs\\PaymentAdmin [⎇ master*%]                                         Session: 39.14 AIC used",
        "",
        " ← open sidebar · Interactive · Manual Approval · / commands · tab next tab        Claude Opus 5.5 · Medium · 1M context (4%)",
    ];

    private static readonly string[] CopilotAllowAll =
    [
        "  I also don't create markdown files for planning or notes unless you ask for them.",
        "",
        " C:\\Tfs\\Svea.MyPages [⎇ bug/auth*%]                                       Session: 44.06 AIC used",
        "",
        " ← open sidebar · Interactive · Allow All · / commands · ? help · tab next tab     Claude Opus 5.5 · Medium · 1M context (4%)",
    ];

    [Fact]
    public void Manual_approval_bar_is_read_field_by_field()
    {
        var f = AgentFooterParser.Parse(CopilotManual)!;
        Assert.Equal("Interactive", f.Mode);
        Assert.Equal("Manual Approval", f.Approval);
        Assert.Equal("Claude Opus 5.5", f.Model);
        Assert.Equal("Medium", f.Effort);
        Assert.Equal("1M", f.ContextWindow);
        Assert.Equal(4, f.ContextPercent);
        Assert.Equal("39.14 AIC", f.Usage);
        Assert.False(f.IsPermissive);
        Assert.Equal("Manual Approval · Claude Opus 5.5 · 4%", f.CardLine);
    }

    [Fact]
    public void Allow_all_is_permissive_and_hints_are_skipped()
    {
        var f = AgentFooterParser.Parse(CopilotAllowAll)!;
        Assert.Equal("Allow All", f.Approval);
        Assert.Equal("Interactive", f.Mode);          // not "? help" or "tab next tab"
        Assert.Equal("44.06 AIC", f.Usage);
        Assert.True(f.IsPermissive);
    }

    [Fact]
    public void A_bar_with_only_the_right_half_still_gives_model_and_context()
    {
        var f = AgentFooterParser.Parse(["", "gpt-5.2 · High · 200k context (73%)"])!;
        Assert.Equal("gpt-5.2", f.Model);
        Assert.Equal("High", f.Effort);
        Assert.Equal("200k", f.ContextWindow);
        Assert.Equal(73, f.ContextPercent);
        Assert.Null(f.Approval);
        Assert.Equal("gpt-5.2 · 73%", f.CardLine);
    }

    [Fact]
    public void Without_a_context_segment_nothing_is_guessed()
    {
        Assert.Null(AgentFooterParser.Parse(["Interactive · Allow All · Claude Opus 5.5", "│ > │"]));
        Assert.Null(AgentFooterParser.Parse([]));
    }

    [Fact]
    public void The_bottom_most_bar_wins_over_one_in_scrollback()
    {
        string[] rows =
        [
            " Interactive · Manual Approval        Old Model · 1M context (90%)",
            "output",
            " ← open sidebar · Interactive · Allow All        Claude Opus 5.5 · 1M context (5%)",
        ];
        var f = AgentFooterParser.Parse(rows)!;
        Assert.Equal("Allow All", f.Approval);
        Assert.Equal(5, f.ContextPercent);
    }

    [Fact]
    public void An_out_of_range_percentage_is_dropped()
    {
        var f = AgentFooterParser.Parse(["Model X · 1M context (400%)"])!;
        Assert.Null(f.ContextPercent);
    }

    [Fact]
    public void Details_list_every_known_field()
    {
        var f = AgentFooterParser.Parse(CopilotManual)!;
        Assert.Equal(
            "Mode: Interactive\nApprovals: Manual Approval\nModel: Claude Opus 5.5\nEffort: Medium\n" +
            "Context: 4% of 1M\nSession usage: 39.14 AIC",
            f.Details);
    }

    [Theory]
    [InlineData("← open sidebar", true)]
    [InlineData("/ commands", true)]
    [InlineData("? help", true)]
    [InlineData("tab next tab", true)]
    [InlineData("shift+tab switch mode", true)]
    [InlineData("Interactive", false)]
    [InlineData("Manual Approval", false)]
    public void Key_hints_are_recognised(string seg, bool hint) =>
        Assert.Equal(hint, AgentFooterParser.IsHint(seg));
}
