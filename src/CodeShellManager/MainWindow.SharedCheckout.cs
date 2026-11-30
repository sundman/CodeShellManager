using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CodeShellManager.Models;
using CodeShellManager.Services;
using CodeShellManager.ViewModels;
using CodeShellManager.Views;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem    = System.Windows.Controls.MenuItem;

namespace CodeShellManager;

/// <summary>
/// Two agent sessions in one git checkout. Before a session starts there, ask and offer a
/// worktree (<see cref="CheckSharedCheckoutAsync"/>); while it is the case, mark the sessions
/// (<see cref="RecomputeSharedCheckouts"/>). Rules in <see cref="SharedCheckout"/>; see
/// "Shared checkouts" in CLAUDE.md.
/// </summary>
public partial class MainWindow
{
    /// <summary>What a launch path should do after <see cref="CheckSharedCheckoutAsync"/>.</summary>
    /// <param name="WorktreePath">Set when the user chose a worktree and it was created: start there.</param>
    /// <param name="WorktreeName">The session name typed in the worktree dialog (may be blank).</param>
    private sealed record SharedCheckoutOutcome(bool Proceed, string? WorktreePath = null, string? WorktreeName = null)
    {
        public static readonly SharedCheckoutOutcome Go = new(true);
        public static readonly SharedCheckoutOutcome Stop = new(false);
    }

    /// <summary>
    /// The one check every launch path calls before starting a session in
    /// <paramref name="folder"/>: new session, duplicate, wake, reopen. Restore on startup does
    /// not ask (the sessions were already together; the marker shows it), and neither does a
    /// restart (same session, same folder).
    /// </summary>
    /// <param name="excludeSessionId">The session being started, if it already exists (wake).</param>
    /// <param name="anywayLabel">Label for the "start it in the shared checkout" button.</param>
    private async Task<SharedCheckoutOutcome> CheckSharedCheckoutAsync(
        string folder, string command, SessionKind kind, string? excludeSessionId, string anywayLabel)
    {
        if (!_vm.Settings.WarnOnSharedCheckout) return SharedCheckoutOutcome.Go;
        // SSH: no local checkout to compare. Not an agent: a shell beside an agent is normal.
        if (kind == SessionKind.Ssh || !AgentDetector.IsAgent(command)) return SharedCheckoutOutcome.Go;

        string? root = await Task.Run(() => SharedCheckout.CheckoutRoot(folder));
        string? key = SharedCheckout.KeyFor(root);
        if (key is null) return SharedCheckoutOutcome.Go;

        await EnsureCheckoutKeysAsync();
        var others = SharedCheckout.Others(LiveCheckoutMembers(), key, AgentDetector.Detect(command),
            excludeSessionId, _vm.Settings.SharedCheckoutMutedKeys);
        if (others.Count == 0) return SharedCheckoutOutcome.Go;

        // A worktree needs a local or WSL folder git can work in; both are the case here.
        var dlg = new SharedCheckoutDialog(others.Select(o => o.Name).ToList(), root!, anywayLabel,
            canCreateWorktree: true) { Owner = this };
        dlg.ShowDialog();

        if (dlg.MuteCheckout) MuteCheckout(key);

        switch (dlg.Choice)
        {
            case SharedCheckoutChoice.OpenHere:
                Log($"SharedCheckout: user chose to start in '{root}' beside {others.Count} session(s)");
                return SharedCheckoutOutcome.Go;

            case SharedCheckoutChoice.Worktree:
                string? branch = _vm.Sessions.FirstOrDefault(s => s.Id == others[0].SessionId)?.GitBranch;
                var created = await PromptAndCreateWorktreeAsync(folder, null, branch);
                return created is { } wt
                    ? new SharedCheckoutOutcome(true, wt.Path, wt.SessionName)
                    : SharedCheckoutOutcome.Stop;

            default:
                return SharedCheckoutOutcome.Stop;
        }
    }

    /// <summary>
    /// Points <paramref name="session"/> at a worktree folder from <see cref="CheckSharedCheckoutAsync"/>,
    /// keeping a WSL session's UNC mirror and Linux folder in step ("WSL Sessions").
    /// </summary>
    private static void MoveSessionFolder(ShellSession session, string path)
    {
        if (session.Kind == SessionKind.Wsl && path.StartsWith('/'))
        {
            // A Linux path typed into the worktree dialog: derive the UNC mirror from it.
            session.WslWorkingFolder = path;
            session.WorkingFolder = WslDiscoveryService.ToUncPath(session.WslDistro ?? "", path);
            return;
        }
        session.WorkingFolder = path;
        if (session.Kind == SessionKind.Wsl)
        {
            var (distro, linux) = WslDiscoveryService.TryParseUncPath(path);
            if (!string.IsNullOrEmpty(distro)) session.WslWorkingFolder = linux == "/" ? "" : linux;
        }
    }

    private List<CheckoutMember> LiveCheckoutMembers() =>
        _vm.Sessions
            .Select(s => new CheckoutMember(s.Id, s.DisplayName, AgentDetector.Detect(s.Command), s.CheckoutKey))
            .ToList();

    /// <summary>
    /// Fills <see cref="SessionViewModel.CheckoutKey"/> for live agent sessions that don't
    /// have one yet (a session whose repo root has not resolved). Disk only, off the UI thread.
    /// Not for SSH — and not for sleeping sessions, which edit nothing.
    /// </summary>
    private async Task EnsureCheckoutKeysAsync()
    {
        foreach (var s in _vm.Sessions.ToList())
        {
            if (s.CheckoutKey != null || s.Session.Kind == SessionKind.Ssh || !AgentDetector.IsAgent(s.Command))
                continue;
            string folder = s.WorkingFolder;
            string? root = await Task.Run(() => SharedCheckout.CheckoutRoot(folder));
            if (s.WorkingFolder == folder) s.CheckoutKey = SharedCheckout.KeyFor(root);
        }
    }

    /// <summary>
    /// Resolves one session's checkout key (its repo root just landed, or its folder changed)
    /// and refreshes every marker.
    /// </summary>
    private async Task RefreshCheckoutKeyAsync(SessionViewModel vm)
    {
        if (vm.Session.Kind == SessionKind.Ssh) { vm.CheckoutKey = null; RecomputeSharedCheckouts(); return; }
        string folder = vm.WorkingFolder;
        string? root = string.IsNullOrEmpty(vm.RepoRoot) ? null : await Task.Run(() => SharedCheckout.CheckoutRoot(folder));
        if (vm.WorkingFolder != folder) return;      // edited meanwhile: the next change re-runs this
        vm.CheckoutKey = SharedCheckout.KeyFor(root);
        RecomputeSharedCheckouts();
    }

    /// <summary>Sets <see cref="SessionViewModel.SharedCheckoutOthers"/> on every live session.</summary>
    private void RecomputeSharedCheckouts()
    {
        var shared = _vm.Settings.WarnOnSharedCheckout
            ? SharedCheckout.Shared(LiveCheckoutMembers(), _vm.Settings.SharedCheckoutMutedKeys)
            : new Dictionary<string, IReadOnlyList<string>>();
        foreach (var s in _vm.Sessions)
        {
            IReadOnlyList<string> others = shared.TryGetValue(s.Id, out var o) ? o : [];
            if (!others.SequenceEqual(s.SharedCheckoutOthers)) s.SharedCheckoutOthers = others;
        }
    }

    private void MuteCheckout(string key)
    {
        if (!_vm.Settings.SharedCheckoutMutedKeys.Contains(key))
            _vm.Settings.SharedCheckoutMutedKeys.Add(key);
        RecomputeSharedCheckouts();
        _ = _vm.SaveStateAsync();
    }

    /// <summary>
    /// "Move to a new worktree…": create a worktree, start a copy of this session there, then
    /// close this one (asking first if it is busy). The conversation does not move — Claude's
    /// resume and <c>copilot --continue</c> are tied to the folder — which is why the warning
    /// before a launch is the better moment.
    /// </summary>
    private async Task MoveSessionToNewWorktreeAsync(SessionViewModel vm)
    {
        var created = await OpenNewWorktreeDialogAsync(vm);
        if (created is null) return;
        if (_vm.Sessions.Contains(vm)) RequestCloseSession(vm);
    }

    /// <summary>The ⚠ marker's menu, shared by the toolbar chip and the sidebar row's context menu.</summary>
    private IEnumerable<MenuItem> SharedCheckoutMenuItems(SessionViewModel vm)
    {
        var move = new MenuItem { Header = "Move to a new worktree…" };
        move.Click += async (_, _) => await MoveSessionToNewWorktreeAsync(vm);
        yield return move;

        var mute = new MenuItem { Header = "Don't warn for this checkout" };
        mute.Click += (_, _) => { if (vm.CheckoutKey is { } k) MuteCheckout(k); };
        yield return mute;
    }

    private ContextMenu BuildSharedCheckoutMenu(SessionViewModel vm)
    {
        var menu = new ContextMenu();
        foreach (var item in SharedCheckoutMenuItems(vm)) menu.Items.Add(item);
        return menu;
    }
}
