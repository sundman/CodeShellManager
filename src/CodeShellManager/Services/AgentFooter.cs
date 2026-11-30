using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CodeShellManager.Services;

/// <summary>
/// What an agent CLI's bottom status bar says: mode, approval policy, model, reasoning
/// effort, context window and how full it is, and the session's usage. Any part the bar does
/// not show is null.
/// </summary>
public sealed record AgentFooter(
    string? Mode,
    string? Approval,
    string? Model,
    string? Effort,
    string? ContextWindow,
    int? ContextPercent,
    string? Usage)
{
    /// <summary>
    /// True when the agent runs tools without asking ("Allow All", autopilot / yolo modes) —
    /// worth a warning colour on the card.
    /// </summary>
    public bool IsPermissive =>
        (Approval ?? "").Contains("allow all", StringComparison.OrdinalIgnoreCase)
        || (Approval ?? "").Contains("yolo", StringComparison.OrdinalIgnoreCase)
        || (Mode ?? "").Contains("autopilot", StringComparison.OrdinalIgnoreCase);

    /// <summary>One line for the sidebar card: <c>Allow All · Claude Opus 5.5 · 4%</c>.</summary>
    public string CardLine
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(Approval)) parts.Add(Approval);
            else if (!string.IsNullOrEmpty(Mode)) parts.Add(Mode);
            if (!string.IsNullOrEmpty(Model)) parts.Add(Model);
            if (ContextPercent is int p) parts.Add($"{p}%");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Every field, one per line, for the card's tooltip.</summary>
    public string Details
    {
        get
        {
            var lines = new List<string>(7);
            if (!string.IsNullOrEmpty(Mode)) lines.Add($"Mode: {Mode}");
            if (!string.IsNullOrEmpty(Approval)) lines.Add($"Approvals: {Approval}");
            if (!string.IsNullOrEmpty(Model)) lines.Add($"Model: {Model}");
            if (!string.IsNullOrEmpty(Effort)) lines.Add($"Effort: {Effort}");
            if (ContextPercent is int p)
                lines.Add(string.IsNullOrEmpty(ContextWindow) ? $"Context: {p}% used" : $"Context: {p}% of {ContextWindow}");
            if (!string.IsNullOrEmpty(Usage)) lines.Add($"Session usage: {Usage}");
            return string.Join("\n", lines);
        }
    }
}

/// <summary>
/// Reads <see cref="AgentFooter"/> from the bottom screen rows the page already sends for
/// screen status (<see cref="ScreenStatusClassifier"/>). Modelled on Copilot CLI's bar —
/// <c>← open sidebar · Interactive · Allow All · / commands · tab next tab</c> on the left,
/// <c>Claude Opus 5.5 · Medium · 1M context (4%)</c> on the right, and
/// <c>Session: 44.06 AIC used</c> on the line above — but keyed on the shapes rather than
/// one version's wording. WPF-free, tested in <c>AgentFooterTests</c>.
/// </summary>
public static partial class AgentFooterParser
{
    /// <summary>
    /// The footer in <paramref name="rows"/>, or null when no row looks like one. The anchor
    /// is the <c>&lt;size&gt; context (&lt;n&gt;%)</c> segment: without it a row of
    /// <c>·</c>-separated words is just output, and guessing from it would put conversation
    /// text on the card.
    /// </summary>
    public static AgentFooter? Parse(IReadOnlyList<string> rows)
    {
        int footerRow = -1;
        Match ctx = Match.Empty;
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            var m = s_context.Match(rows[i]);
            if (m.Success) { footerRow = i; ctx = m; break; }
        }
        if (footerRow < 0) return null;

        string line = rows[footerRow];

        // Left and right halves are separated by a run of spaces (the bar is justified). The
        // right half is the run holding the context segment.
        var chunks = s_gap.Split(line.Trim()).Where(c => c.Length > 0).ToList();
        int rightIdx = chunks.FindIndex(c => s_context.IsMatch(c));
        string right = rightIdx >= 0 ? chunks[rightIdx] : line;
        string left = string.Join(" · ", chunks.Where((_, i) => i != rightIdx));

        // Right: [model] · [effort] · <window> context (<n>%)
        string? model = null, effort = null;
        foreach (string seg in Segments(right))
        {
            if (s_context.IsMatch(seg)) continue;
            if (s_effort.IsMatch(seg)) { effort ??= seg; continue; }
            model ??= seg;
        }

        // Left: hints ("← open sidebar", "/ commands", "? help", "tab next tab") and states.
        string? approval = null, mode = null;
        foreach (string seg in Segments(left))
        {
            if (IsHint(seg)) continue;
            if (s_approval.IsMatch(seg)) { approval ??= seg; continue; }
            mode ??= seg;
        }

        int? percent = int.TryParse(ctx.Groups["pct"].Value, out int p) && p is >= 0 and <= 100 ? p : null;
        string? window = ctx.Groups["win"].Success ? ctx.Groups["win"].Value.Replace(" ", "") : null;

        string? usage = null;
        for (int i = footerRow; i >= Math.Max(0, footerRow - 3); i--)
        {
            var u = s_usage.Match(rows[i]);
            if (u.Success) { usage = u.Groups["u"].Value.Trim(); break; }
        }

        return new AgentFooter(Clean(mode), Clean(approval), Clean(model), Clean(effort), window, percent, Clean(usage));
    }

    private static IEnumerable<string> Segments(string s) =>
        s.Split(['·', '•', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Where(x => x.Length > 0);

    /// <summary>A key hint: starts with an arrow or a key name, or is "&lt;key&gt; &lt;action&gt;" like "tab next tab".</summary>
    internal static bool IsHint(string seg) => s_hint.IsMatch(seg);

    /// <summary>Card text is untrusted screen content: no control characters, bounded length.</summary>
    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (t.Length == 0) return null;
        return t.Length > 60 ? t[..60] + "…" : t;
    }

    // "1M context (4%)", "200k context (73%)", "128K context(12 %)".
    [GeneratedRegex(@"(?:(?<win>\d+(?:\.\d+)?\s?[KkMm])\s+)?context\s*\(\s*(?<pct>\d{1,3})\s*%\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ContextRegex();
    private static readonly Regex s_context = ContextRegex();

    [GeneratedRegex(@"^(minimal|low|medium|high|xhigh|max|default)$", RegexOptions.IgnoreCase)]
    private static partial Regex EffortRegex();
    private static readonly Regex s_effort = EffortRegex();

    [GeneratedRegex(@"(approv|allow|autopilot|yolo|ask\b|bypass)", RegexOptions.IgnoreCase)]
    private static partial Regex ApprovalRegex();
    private static readonly Regex s_approval = ApprovalRegex();

    [GeneratedRegex(@"^([←→↑↓/?@!#⏎⇧]|(tab|shift|ctrl|alt|esc|enter|space|f\d+)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex HintRegex();
    private static readonly Regex s_hint = HintRegex();

    [GeneratedRegex(@"\s{3,}")]
    private static partial Regex GapRegex();
    private static readonly Regex s_gap = GapRegex();

    // "Session: 44.06 AIC used"
    [GeneratedRegex(@"Session:\s*(?<u>[\d.,]+\s*[A-Za-z$€£]*)\s+used", RegexOptions.IgnoreCase)]
    private static partial Regex UsageRegex();
    private static readonly Regex s_usage = UsageRegex();
}
