using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CodeShellManager.Services;

/// <summary>One live session, as far as "who works in which checkout" is concerned.</summary>
/// <param name="CheckoutKey">From <see cref="SharedCheckout.KeyFor"/>; null when not in a git checkout.</param>
public sealed record CheckoutMember(string SessionId, string Name, AgentKind Agent, string? CheckoutKey);

/// <summary>
/// Two agent sessions in one git checkout edit the same files and the same index, and
/// overwrite each other's work. This decides when that is the case. WPF-free, tested in
/// <c>SharedCheckoutTests</c>; see "Shared checkouts" in CLAUDE.md.
///
/// <para>The unit is the <b>checkout</b> — the working tree's top folder — not the session
/// folder: <c>C:\repo</c> and <c>C:\repo\src</c> are one checkout, while two linked
/// worktrees of one repository are two (that is the fix, not the problem). Only agents
/// count: a <c>pwsh</c> session beside its agent is the normal setup.</para>
/// </summary>
public static class SharedCheckout
{
    /// <summary>
    /// The top folder of the git checkout <paramref name="folder"/> is in — the nearest
    /// ancestor (or itself) holding a <c>.git</c> folder (main working tree) or file (linked
    /// worktree, submodule) — in <see cref="GitWorktrees.Canonical"/> form. Null outside a
    /// checkout. No git spawn, but it touches the disk (and <c>\\wsl$</c>): call it off the
    /// UI thread.
    /// </summary>
    public static string? CheckoutRoot(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            {
                string dotGit = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(dotGit) || File.Exists(dotGit))
                    return GitWorktrees.Canonical(dir.FullName);
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// The comparable key for a checkout root: case-folded per Windows / WSL rules
    /// (<see cref="GitWorktrees.BusyKey"/>), so ordinal equality is the comparison.
    /// </summary>
    public static string? KeyFor(string? checkoutRoot) =>
        string.IsNullOrEmpty(checkoutRoot) ? null : GitWorktrees.BusyKey(checkoutRoot, null);

    /// <summary>
    /// The other agent sessions in checkout <paramref name="key"/>. Empty when the session
    /// in question is not an agent, is not in a checkout, or the checkout is muted.
    /// </summary>
    public static IReadOnlyList<CheckoutMember> Others(
        IEnumerable<CheckoutMember> live, string? key, AgentKind agent, string? excludeSessionId,
        IReadOnlyCollection<string>? mutedKeys = null)
    {
        if (agent == AgentKind.None || string.IsNullOrEmpty(key)) return [];
        if (mutedKeys != null && mutedKeys.Contains(key)) return [];
        return live
            .Where(m => m.Agent != AgentKind.None
                        && m.CheckoutKey == key
                        && m.SessionId != excludeSessionId)
            .ToList();
    }

    /// <summary>
    /// For the sidebar / toolbar marker: each live agent session that shares its checkout
    /// with at least one other, mapped to the names of the others. Sessions not listed share
    /// nothing.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Shared(
        IReadOnlyList<CheckoutMember> live, IReadOnlyCollection<string>? mutedKeys = null)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var group in live
                     .Where(m => m.Agent != AgentKind.None && !string.IsNullOrEmpty(m.CheckoutKey)
                                 && !(mutedKeys?.Contains(m.CheckoutKey!) ?? false))
                     .GroupBy(m => m.CheckoutKey!))
        {
            var members = group.ToList();
            if (members.Count < 2) continue;
            foreach (var m in members)
                result[m.SessionId] = members.Where(o => o.SessionId != m.SessionId).Select(o => o.Name).ToList();
        }
        return result;
    }

    /// <summary>"api-fix" / "api-fix and docs" / "api-fix, docs and 2 more".</summary>
    public static string NameList(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        3 => $"{names[0]}, {names[1]} and {names[2]}",
        _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
    };

    /// <summary>The warning shown before a launch, and as the marker's tooltip.</summary>
    public static string Explanation(IReadOnlyList<string> otherNames) =>
        $"{NameList(otherNames)} {(otherNames.Count == 1 ? "is" : "are")} already working in this checkout. " +
        "Two agents editing one checkout overwrite each other's changes and stage each other's files. " +
        "A git worktree gives each its own folder and branch on the same repository.";
}
