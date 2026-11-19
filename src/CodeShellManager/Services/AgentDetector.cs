using System;
using System.IO;

namespace CodeShellManager.Services;

/// <summary>The AI coding agent a session runs, as far as its launch command tells.</summary>
public enum AgentKind
{
    /// <summary>Not a known agent: a shell, a build, anything else.</summary>
    None,
    Claude,
    Copilot,
    Codex,
    Gemini,
}

/// <summary>
/// Recognises the agent CLI a session runs from its <c>Command</c>. Claude Code keeps its
/// own, stricter check (<see cref="ClaudeSessionService.IsClaudeCommand"/>) for the paths
/// that touch <c>~/.claude</c>; this is for what every agent shares — the badge, sending
/// run output to the agent, screen-derived status.
///
/// Only the program is looked at: the first token of the command, without directory or
/// extension, so <c>copilot</c>, <c>copilot.cmd</c> and <c>C:\tools\copilot.exe</c> all
/// count. <c>gh copilot …</c> is the retired <c>gh</c> extension that suggests one shell
/// command and exits — not an agent session — so it is deliberately <see cref="AgentKind.None"/>.
/// </summary>
public static class AgentDetector
{
    public static AgentKind Detect(string? command)
    {
        string program = ProgramName(command);
        if (program.Length == 0) return AgentKind.None;

        return program.ToLowerInvariant() switch
        {
            "claude" => AgentKind.Claude,
            "copilot" => AgentKind.Copilot,
            "codex" => AgentKind.Codex,
            "gemini" => AgentKind.Gemini,
            _ => AgentKind.None,
        };
    }

    public static bool IsAgent(string? command) => Detect(command) != AgentKind.None;

    /// <summary>Short lowercase label for the badge (<c>claude</c>, <c>copilot</c>…); empty for none.</summary>
    public static string Label(AgentKind kind) => kind switch
    {
        AgentKind.Claude => "claude",
        AgentKind.Copilot => "copilot",
        AgentKind.Codex => "codex",
        AgentKind.Gemini => "gemini",
        _ => "",
    };

    /// <summary>Display name for toasts ("Sent to Copilot").</summary>
    public static string DisplayName(AgentKind kind) => kind switch
    {
        AgentKind.Claude => "Claude",
        AgentKind.Copilot => "Copilot",
        AgentKind.Codex => "Codex",
        AgentKind.Gemini => "Gemini",
        _ => "",
    };

    /// <summary>The first token of <paramref name="command"/>, without path or extension.</summary>
    internal static string ProgramName(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        string s = command.Trim();

        string first;
        if (s[0] == '"')
        {
            int close = s.IndexOf('"', 1);
            first = close > 0 ? s[1..close] : s[1..];
        }
        else
        {
            int space = s.IndexOfAny([' ', '\t']);
            first = space > 0 ? s[..space] : s;
        }

        // Both separators: a Windows path in state.json, a POSIX one for WSL/SSH targets.
        int slash = first.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) first = first[(slash + 1)..];

        string ext = Path.GetExtension(first);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
            first = first[..^ext.Length];

        return first;
    }
}
