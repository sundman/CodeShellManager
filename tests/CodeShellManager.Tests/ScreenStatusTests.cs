using System.Collections.Generic;
using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary>
/// <see cref="ScreenStatusClassifier"/> and <see cref="ScreenStatusTracker"/>. The screens
/// below are modelled on the layouts of Copilot CLI, Codex and Gemini CLI (input box,
/// spinner line with an Esc hint, numbered approval menu). They are representative, not
/// byte-for-byte captures — when a real capture disagrees, add it here as a new case.
/// </summary>
public class ScreenStatusTests
{
    private static readonly string[] CopilotIdle =
    [
        "● I updated the test and it passes now.",
        "",
        " ~/src/app [⎇ main]                                   claude-sonnet-4.5 (1x)",
        "╭──────────────────────────────────────────────────────────────────────────╮",
        "│ >  Enter @ to mention files or / for commands                            │",
        "╰──────────────────────────────────────────────────────────────────────────╯",
        " Ctrl+c Exit · Ctrl+r Expand recent",
    ];

    private static readonly string[] CopilotWorking =
    [
        "● Running the test suite",
        "",
        "◎ Thinking (Esc to cancel · 2.1k tokens)",
        "",
        " ~/src/app [⎇ main]                                   claude-sonnet-4.5 (1x)",
        "╭──────────────────────────────────────────────────────────────────────────╮",
        "│ >                                                                        │",
        "╰──────────────────────────────────────────────────────────────────────────╯",
    ];

    private static readonly string[] CopilotApproval =
    [
        "╭──────────────────────────────────────────────────────────────────────────╮",
        "│ Run shell command                                                        │",
        "│                                                                          │",
        "│ ╭──────────────────────────────────────────────────────────────────────╮ │",
        "│ │ dotnet test tests/CodeShellManager.Tests                             │ │",
        "│ ╰──────────────────────────────────────────────────────────────────────╯ │",
        "│                                                                          │",
        "│ Do you want to run this command?                                         │",
        "│                                                                          │",
        "│ ❯ 1. Yes                                                                 │",
        "│   2. Yes, and approve `dotnet` for the rest of the running session       │",
        "│   3. No, and tell Copilot what to do differently (Esc)                   │",
        "╰──────────────────────────────────────────────────────────────────────────╯",
        " Confirm with number keys or ↑↓ keys and Enter, Cancel with Esc",
    ];

    private static readonly string[] CopilotFolderTrust =
    [
        "Confirm folder trust",
        "",
        "  C:\\src\\app",
        "",
        "Do you trust the files in this folder?",
        "",
        "❯ 1. Yes",
        "  2. Yes, and remember this folder for future sessions",
        "  3. No (Esc)",
    ];

    private static readonly string[] CodexApproval =
    [
        "Would you like to run the following command?",
        "",
        "  $ npm test",
        "",
        "› 1. Yes, proceed",
        "  2. Yes, and don't ask again for this command",
        "  3. No, and tell Codex what to do differently",
    ];

    private static readonly string[] CodexWorking =
    [
        "• Working (12s • Esc to interrupt)",
        "",
        "› Ask Codex to do anything",
    ];

    private static readonly string[] GeminiApproval =
    [
        "? Shell npm run build",
        "",
        "Allow execution of: 'npm'?",
        "",
        "● 1. Yes, allow once",
        "  2. Yes, allow always ...",
        "  3. No, suggest changes (esc)",
    ];

    [Fact]
    public void Copilot_input_box_is_idle() =>
        Assert.Equal(ScreenState.Idle, ScreenStatusClassifier.Classify(CopilotIdle).State);

    [Fact]
    public void Copilot_spinner_is_working() =>
        Assert.Equal(ScreenState.Working, ScreenStatusClassifier.Classify(CopilotWorking).State);

    [Fact]
    public void Copilot_command_approval_is_permission_with_the_question()
    {
        var r = ScreenStatusClassifier.Classify(CopilotApproval);
        Assert.Equal(ScreenState.Permission, r.State);
        Assert.Equal("Do you want to run this command?", r.Message);
    }

    [Fact]
    public void Copilot_folder_trust_is_permission() =>
        Assert.Equal(ScreenState.Permission, ScreenStatusClassifier.Classify(CopilotFolderTrust).State);

    [Fact]
    public void Codex_screens_classify()
    {
        Assert.Equal(ScreenState.Permission, ScreenStatusClassifier.Classify(CodexApproval).State);
        Assert.Equal(ScreenState.Working, ScreenStatusClassifier.Classify(CodexWorking).State);
    }

    [Fact]
    public void Gemini_approval_classifies()
    {
        var r = ScreenStatusClassifier.Classify(GeminiApproval);
        Assert.Equal(ScreenState.Permission, r.State);
        Assert.Equal("Allow execution of: 'npm'?", r.Message);
    }

    [Fact]
    public void A_blank_screen_is_unknown() =>
        Assert.Equal(ScreenState.Unknown, ScreenStatusClassifier.Classify(["", "   ", ""]).State);

    [Fact]
    public void A_reply_that_starts_with_yes_is_not_a_prompt()
    {
        // Prose: "Yes" without a pointer or number, under a question the agent asked.
        string[] rows =
        [
            "Do you want to keep the old API?",
            "Yes, I kept it and added an overload.",
            "",
            "│ >                                                                        │",
        ];
        Assert.Equal(ScreenState.Idle, ScreenStatusClassifier.Classify(rows).State);
    }

    [Fact]
    public void A_menu_without_a_question_is_not_permission()
    {
        string[] rows = ["Pick a model:", "❯ 1. Yes-model-large", "  2. other", ""];
        // "Yes-model" still starts with Yes\b, but there is no question above it.
        Assert.NotEqual(ScreenState.Permission, ScreenStatusClassifier.Classify(rows).State);
    }

    [Fact]
    public void An_old_prompt_in_scrollback_does_not_count()
    {
        var rows = new List<string>(CopilotApproval[7..10]); // question + menu…
        for (int i = 0; i < 12; i++) rows.Add("output line " + i); // …scrolled well up
        rows.AddRange(CopilotIdle[^4..]);
        Assert.Equal(ScreenState.Idle, ScreenStatusClassifier.Classify(rows).State);
    }

    [Fact]
    public void Tidy_strips_borders()
    {
        Assert.Equal("Do you want to run this command?",
            ScreenStatusClassifier.Tidy("│ Do you want to run this command?        │"));
    }

    // ── Tracker ───────────────────────────────────────────────────────────

    [Fact]
    public void First_idle_is_idle_not_done()
    {
        var t = new ScreenStatusTracker();
        var r = t.Feed(CopilotIdle, settled: true);
        Assert.Equal(ProgramState.Idle, r!.State);
    }

    [Fact]
    public void Working_then_settled_idle_is_done_once()
    {
        var t = new ScreenStatusTracker();
        Assert.Equal(ProgramState.Working, t.Feed(CopilotWorking, settled: false)!.State);
        Assert.Null(t.Feed(CopilotWorking, settled: false));               // no repeat
        Assert.Equal(ProgramState.Done, t.Feed(CopilotIdle, settled: true)!.State);
        Assert.Null(t.Feed(CopilotIdle, settled: true));                   // no second done
    }

    [Fact]
    public void Idle_while_output_still_flows_is_ignored()
    {
        // The spinner vanished for a frame between tool calls: not a finished turn.
        var t = new ScreenStatusTracker();
        t.Feed(CopilotWorking, settled: false);
        Assert.Null(t.Feed(CopilotIdle, settled: false));
        Assert.Equal(ScreenState.Working, t.Reported);
    }

    [Fact]
    public void Permission_applies_at_once_with_its_message()
    {
        var t = new ScreenStatusTracker();
        t.Feed(CopilotWorking, settled: false);
        var r = t.Feed(CopilotApproval, settled: false)!;
        Assert.Equal(ProgramState.Blocked, r.State);
        Assert.Equal(BlockedKind.Permission, r.Kind);
        Assert.Equal("Do you want to run this command?", r.Message);
        Assert.Null(t.Feed(CopilotApproval, settled: true));               // same prompt
    }

    [Fact]
    public void Approved_prompt_goes_back_to_working()
    {
        var t = new ScreenStatusTracker();
        t.Feed(CopilotApproval, settled: true);
        Assert.Equal(ProgramState.Working, t.Feed(CopilotWorking, settled: false)!.State);
    }

    [Fact]
    public void Reset_starts_over()
    {
        var t = new ScreenStatusTracker();
        t.Feed(CopilotWorking, settled: false);
        t.Reset();
        Assert.Equal(ProgramState.Idle, t.Feed(CopilotIdle, settled: true)!.State);
    }

    [Theory]
    [InlineData(AgentKind.Copilot, true)]
    [InlineData(AgentKind.Codex, true)]
    [InlineData(AgentKind.Gemini, true)]
    [InlineData(AgentKind.Claude, false)]   // reports OSC 7501 itself
    [InlineData(AgentKind.None, false)]     // a shell: no screen guessing
    public void Applies_to_agents_without_osc_7501(AgentKind kind, bool expected) =>
        Assert.Equal(expected, ScreenStatusClassifier.AppliesTo(kind));
}
