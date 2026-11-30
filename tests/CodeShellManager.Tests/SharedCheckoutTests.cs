using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary><see cref="SharedCheckout"/>: who counts as sharing a checkout, and the wording.</summary>
public class SharedCheckoutTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "csm-shared-" + Guid.NewGuid().ToString("N"));

    public SharedCheckoutTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private string Dir(params string[] parts)
    {
        string p = Path.Combine([_tmp, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    // ── CheckoutRoot ──────────────────────────────────────────────────────

    [Fact]
    public void A_subfolder_resolves_to_its_checkout_top()
    {
        string repo = Dir("repo");
        Dir("repo", ".git");
        string src = Dir("repo", "src", "app");
        Assert.Equal(SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(repo)),
                     SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(src)));
    }

    [Fact]
    public void A_linked_worktree_is_its_own_checkout()
    {
        string repo = Dir("repo");
        Dir("repo", ".git");
        string wt = Dir("repo-wt");
        File.WriteAllText(Path.Combine(wt, ".git"), "gitdir: " + Path.Combine(repo, ".git", "worktrees", "repo-wt"));
        Assert.NotEqual(SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(repo)),
                        SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(wt)));
    }

    [Fact]
    public void A_worktree_nested_inside_the_main_checkout_is_still_its_own()
    {
        // .worktrees/<name> under the main checkout — the common layout.
        Dir("repo", ".git");
        string wt = Dir("repo", ".worktrees", "feat");
        File.WriteAllText(Path.Combine(wt, ".git"), "gitdir: ../../.git/worktrees/feat");
        Assert.NotEqual(SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(Path.Combine(_tmp, "repo"))),
                        SharedCheckout.KeyFor(SharedCheckout.CheckoutRoot(wt)));
    }

    [Fact]
    public void Outside_a_checkout_is_null()
    {
        string plain = Dir("plain", "folder");
        // Guard: the temp dir itself must not sit inside a git checkout for this to mean anything.
        if (SharedCheckout.CheckoutRoot(_tmp) is not null) return;
        Assert.Null(SharedCheckout.CheckoutRoot(plain));
        Assert.Null(SharedCheckout.CheckoutRoot(""));
        Assert.Null(SharedCheckout.CheckoutRoot(null));
        Assert.Null(SharedCheckout.KeyFor(null));
    }

    [Fact]
    public void Keys_ignore_case_and_slashes_on_windows_paths()
    {
        Assert.Equal(SharedCheckout.KeyFor(@"C:\Repos\App"), SharedCheckout.KeyFor("c:/repos/app/"));
    }

    [Fact]
    public void Keys_keep_case_inside_wsl()
    {
        Assert.NotEqual(SharedCheckout.KeyFor(@"\\wsl$\Ubuntu\home\u\App"), SharedCheckout.KeyFor(@"\\wsl$\Ubuntu\home\u\app"));
        Assert.Equal(SharedCheckout.KeyFor(@"\\wsl$\Ubuntu\home\u\app"), SharedCheckout.KeyFor(@"\\wsl.localhost\ubuntu\home\u\app"));
    }

    // ── Others / Shared ───────────────────────────────────────────────────

    private static readonly string K = SharedCheckout.KeyFor(@"C:\repo")!;
    private static readonly string K2 = SharedCheckout.KeyFor(@"C:\repo-wt")!;

    private static List<CheckoutMember> Live() =>
    [
        new("a", "api-fix", AgentKind.Copilot, K),
        new("b", "repo (PS)", AgentKind.None, K),     // a shell beside the agent
        new("c", "docs", AgentKind.Claude, K2),       // other worktree
        new("d", "scratch", AgentKind.Codex, null),   // not in a checkout
    ];

    [Fact]
    public void Another_agent_in_the_same_checkout_is_found()
    {
        var others = SharedCheckout.Others(Live(), K, AgentKind.Claude, excludeSessionId: null);
        Assert.Equal(["api-fix"], others.Select(o => o.Name));
    }

    [Fact]
    public void Shells_and_other_worktrees_do_not_count()
    {
        Assert.Empty(SharedCheckout.Others(Live(), K2, AgentKind.Copilot, excludeSessionId: "c"));
        Assert.Empty(SharedCheckout.Others(Live(), K, AgentKind.None, excludeSessionId: null));   // starting a shell
    }

    [Fact]
    public void The_session_being_started_is_not_its_own_neighbour()
    {
        Assert.Empty(SharedCheckout.Others(Live(), K, AgentKind.Copilot, excludeSessionId: "a"));
    }

    [Fact]
    public void Muted_checkouts_and_missing_keys_never_warn()
    {
        Assert.Empty(SharedCheckout.Others(Live(), K, AgentKind.Claude, null, mutedKeys: [K]));
        Assert.Empty(SharedCheckout.Others(Live(), null, AgentKind.Claude, null));
    }

    [Fact]
    public void Shared_marks_each_agent_with_the_others()
    {
        var live = Live();
        live.Add(new("e", "refactor", AgentKind.Claude, K));
        var shared = SharedCheckout.Shared(live);

        Assert.Equal(["refactor"], shared["a"]);
        Assert.Equal(["api-fix"], shared["e"]);
        Assert.False(shared.ContainsKey("b"));   // the shell gets no marker
        Assert.False(shared.ContainsKey("c"));
        Assert.False(shared.ContainsKey("d"));
    }

    [Fact]
    public void One_agent_alone_shares_nothing() =>
        Assert.Empty(SharedCheckout.Shared(Live()));

    [Fact]
    public void Muting_removes_the_marker()
    {
        var live = Live();
        live.Add(new("e", "refactor", AgentKind.Claude, K));
        Assert.Empty(SharedCheckout.Shared(live, mutedKeys: [K]));
    }

    // ── Wording ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { "a" }, "a")]
    [InlineData(new[] { "a", "b" }, "a and b")]
    [InlineData(new[] { "a", "b", "c" }, "a, b and c")]
    [InlineData(new[] { "a", "b", "c", "d", "e" }, "a, b and 3 more")]
    public void Name_lists_read_naturally(string[] names, string expected) =>
        Assert.Equal(expected, SharedCheckout.NameList(names));

    [Fact]
    public void Explanation_agrees_in_number()
    {
        Assert.StartsWith("api-fix is already working", SharedCheckout.Explanation(["api-fix"]));
        Assert.StartsWith("a and b are already working", SharedCheckout.Explanation(["a", "b"]));
    }
}
