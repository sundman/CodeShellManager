using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CodeShellManager.Services;

/// <summary>What the bottom of an agent's screen says it is doing.</summary>
public enum ScreenState
{
    /// <summary>Nothing to go on (blank screen, still starting).</summary>
    Unknown,
    /// <summary>Waiting at its input box.</summary>
    Idle,
    /// <summary>Busy: a spinner with an "Esc to cancel/interrupt" hint.</summary>
    Working,
    /// <summary>An approval prompt: a yes/no question with a numbered or Yes/No menu.</summary>
    Permission,
}

/// <summary>One classified screen: the state, plus the question line for a permission prompt.</summary>
public sealed record ScreenReading(ScreenState State, string? Message = null);

/// <summary>
/// Classifies the bottom rows of an agent CLI's screen — the rendered text xterm.js holds,
/// not the raw output stream — for agents that do not report OSC 7501 themselves (Copilot
/// CLI, Codex, Gemini). WPF-free so every rule is unit-tested (<c>ScreenStatusTests</c>).
///
/// <para>The rules are deliberately the cues these TUIs share rather than exact strings
/// from one version: a busy agent shows "Esc to cancel" / "Esc to interrupt" next to its
/// spinner, and an approval prompt is a question ("Do you want to…", "Allow …?") above a
/// menu whose first option is Yes. When a CLI changes its wording the result degrades to
/// <see cref="ScreenState.Idle"/>/<see cref="ScreenState.Unknown"/>, never to a wrong
/// "needs permission" — the menu line is required for that.</para>
/// </summary>
public static partial class ScreenStatusClassifier
{
    /// <summary>How many rows from the bottom of the screen the page sends.</summary>
    public const int RowsToRead = 14;

    /// <summary>How far above the last non-blank row the Yes option may be.</summary>
    internal const int MenuSearchRows = 10;

    /// <summary>How far above the Yes option its question may be (a command preview sits between).</summary>
    internal const int QuestionSearchRows = 8;

    /// <summary>Agents whose screen is read. Claude Code reports OSC 7501 itself.</summary>
    public static bool AppliesTo(AgentKind kind) =>
        kind is AgentKind.Copilot or AgentKind.Codex or AgentKind.Gemini;

    public static ScreenReading Classify(IReadOnlyList<string> rows)
    {
        // Bottom-most question above a Yes option wins: that is the prompt on screen now.
        int lastNonBlank = -1;
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(rows[i])) { lastNonBlank = i; break; }
        }
        if (lastNonBlank < 0) return new ScreenReading(ScreenState.Unknown);

        // A menu sits at the bottom, above at most a short footer; a "1. Yes" further up is
        // scrollback, not the prompt in front of the user.
        int yesRow = -1;
        for (int i = lastNonBlank; i >= Math.Max(0, lastNonBlank - MenuSearchRows); i--)
        {
            if (s_yesOption.IsMatch(rows[i])) { yesRow = i; break; }
        }
        if (yesRow >= 0)
        {
            for (int i = yesRow - 1; i >= Math.Max(0, yesRow - QuestionSearchRows); i--)
            {
                string line = rows[i];
                if (s_question.IsMatch(line))
                    return new ScreenReading(ScreenState.Permission, Tidy(line));
            }
        }

        for (int i = lastNonBlank; i >= 0; i--)
        {
            if (s_working.IsMatch(rows[i])) return new ScreenReading(ScreenState.Working);
        }

        return new ScreenReading(ScreenState.Idle);
    }

    /// <summary>Strips box-drawing borders and squeezes the line for a badge or toast.</summary>
    internal static string Tidy(string line)
    {
        string s = s_border.Replace(line, " ");
        s = s_spaces.Replace(s, " ").Trim();
        return s.Length > 100 ? s[..100] + "…" : s;
    }

    // "Esc to cancel" (Copilot, Gemini), "Esc to interrupt" (Codex, Claude), "esc to stop".
    [GeneratedRegex(@"\besc\b\s*(to\s+)?(cancel|interrupt|stop)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WorkingRegex();
    private static readonly Regex s_working = WorkingRegex();

    // The first option of an approval menu: "❯ 1. Yes", "1) Yes, allow once", "› Yes, proceed",
    // "[y] Yes". Anchored at the start of the line and needing a pointer or a number, so a
    // reply that starts "Yes, I can…" does not count.
    [GeneratedRegex(@"^[\s│|┃║]*(?:[❯›>▶●○◯•*]\s*(?:1[.)]\s*)?|1[.)]\s*|\[y\]\s*)Yes\b", RegexOptions.IgnoreCase)]
    private static partial Regex YesOptionRegex();
    private static readonly Regex s_yesOption = YesOptionRegex();

    // The question the menu answers.
    [GeneratedRegex(@"(do you want to|would you like to|allow\b.*\?|approve\b.*\?|do you trust|permission to|proceed\?|continue\?)", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionRegex();
    private static readonly Regex s_question = QuestionRegex();

    [GeneratedRegex(@"[│┃║╭╮╰╯─━═┌┐└┘├┤]+")]
    private static partial Regex BorderRegex();
    private static readonly Regex s_border = BorderRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex SpacesRegex();
    private static readonly Regex s_spaces = SpacesRegex();
}

/// <summary>
/// Turns a stream of screen snapshots into OSC 7501-shaped reports, so a screen-read
/// session drives the same dots, working indicator, badge and close warning as a program
/// that reports its own state. Emits a report only when the state changes.
///
/// <para><b>Idle needs a settled screen.</b> Between tool calls a spinner can vanish for a
/// frame; taken at face value that is a spurious "Finished" badge and toast per tool call.
/// The page marks a snapshot <c>settled</c> when the terminal has had no output for a
/// while — a working agent's spinner never lets that happen — and only a settled snapshot
/// may move the state to idle/done. Working and permission apply at once.</para>
/// </summary>
public sealed class ScreenStatusTracker
{
    private ScreenState _reported = ScreenState.Unknown;
    private string? _reportedMessage;

    /// <summary>The last state turned into a report.</summary>
    public ScreenState Reported => _reported;

    /// <summary>The report to apply for this snapshot, or null when nothing changed.</summary>
    public ProgramStatusReport? Feed(IReadOnlyList<string> rows, bool settled)
    {
        var reading = ScreenStatusClassifier.Classify(rows);
        switch (reading.State)
        {
            case ScreenState.Unknown:
                return null;

            case ScreenState.Idle:
                if (!settled || _reported == ScreenState.Idle) return null;
                bool wasBusy = _reported is ScreenState.Working or ScreenState.Permission;
                _reported = ScreenState.Idle;
                _reportedMessage = null;
                // Busy → idle is a finished turn: done badges it until the user looks.
                // Idle on first sight (a fresh start) is just idle.
                return new ProgramStatusReport(wasBusy ? ProgramState.Done : ProgramState.Idle);

            case ScreenState.Working:
                if (_reported == ScreenState.Working) return null;
                _reported = ScreenState.Working;
                _reportedMessage = null;
                return new ProgramStatusReport(ProgramState.Working);

            case ScreenState.Permission:
                if (_reported == ScreenState.Permission && _reportedMessage == reading.Message) return null;
                _reported = ScreenState.Permission;
                _reportedMessage = reading.Message;
                return new ProgramStatusReport(ProgramState.Blocked, BlockedKind.Permission,
                    Message: string.IsNullOrEmpty(reading.Message) ? null : reading.Message);

            default:
                return null;
        }
    }

    /// <summary>The process exited or restarted: the next snapshot starts from scratch.</summary>
    public void Reset()
    {
        _reported = ScreenState.Unknown;
        _reportedMessage = null;
    }
}
