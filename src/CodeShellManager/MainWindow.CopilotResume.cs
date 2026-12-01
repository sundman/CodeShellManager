using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CodeShellManager.Models;
using CodeShellManager.Services;

namespace CodeShellManager;

/// <summary>
/// Copilot CLI auto-resume: remembers which Copilot conversation each pane runs
/// (<see cref="ShellSession.CopilotSessionId"/>) so a restore, wake or restart relaunches
/// it with <c>--resume=&lt;id&gt;</c>. See <see cref="CopilotSessionService"/>.
/// </summary>
public partial class MainWindow
{
    // Copilot conversation id → ShellSession id that owns it in this app run. Keeps two
    // panes in one folder from resuming the same conversation.
    private readonly Dictionary<string, string> _copilotClaims = new(StringComparer.OrdinalIgnoreCase);
    private System.Windows.Threading.DispatcherTimer? _copilotCaptureTimer;
    private bool _copilotCaptureRunning;

    private void ClaimCopilotSession(ShellSession session, string copilotId)
    {
        foreach (var stale in _copilotClaims.Where(kv => kv.Value == session.Id).Select(kv => kv.Key).ToList())
            _copilotClaims.Remove(stale);
        _copilotClaims[copilotId] = session.Id;
        session.CopilotSessionId = copilotId;
    }

    /// <summary>
    /// The Copilot conversation a restoring pane should resume (claimed for it), or null to
    /// start fresh. Local panes read the Windows <c>~/.copilot</c>; WSL panes the distro's.
    /// </summary>
    private async Task<string?> ChooseCopilotResumeAsync(ShellSession session, string? args)
    {
        if (!_vm.Settings.AutoResumeClaude) return null;
        if (CopilotSessionService.HasResumeFlag(session.Command, args)) return null;
        if (session.Kind is not (SessionKind.Local or SessionKind.Wsl)) return null;

        string? recorded = session.CopilotSessionId;
        bool recordedIsOwn = recorded != null
            && _copilotClaims.TryGetValue(recorded, out var owner) && owner == session.Id;
        var others = _copilotClaims.Where(kv => kv.Value != session.Id)
            .Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string? id;
        string where;
        if (session.Kind == SessionKind.Wsl)
        {
            var (home, folder) = await ResolveWslFoldersAsync(session);
            if (home == null) { Log($"Auto-resume: WSL home unknown for '{session.WslDistro}', starting copilot fresh"); return null; }
            string distro = session.WslDistro;
            where = $"{distro}:{folder}";
            id = await Task.Run(() => CopilotSessionService.ChooseWslSessionToResume(
                distro, home, folder, recorded, recordedIsOwn, others));
        }
        else
        {
            string folder = session.WorkingFolder;
            where = folder;
            id = await Task.Run(() =>
                CopilotSessionService.ChooseSessionToResume(recorded, recordedIsOwn, folder, others));
        }

        if (!CopilotSessionService.IsValidSessionId(id))
        {
            Log($"Auto-resume: no free copilot session found for '{where}', starting fresh");
            return null;
        }
        ClaimCopilotSession(session, id!);
        Log($"Auto-resume: using '--resume={id}' for copilot session in '{where}'");
        return id;
    }

    /// <summary>The distro user's Linux home and the pane's Linux folder (blank/~ → home).</summary>
    private static async Task<(string? home, string folder)> ResolveWslFoldersAsync(ShellSession session)
    {
        string? home = await WslDiscoveryService.GetDistroHomeAsync(session.WslDistro, session.WslUser);
        string folder = (session.WslWorkingFolder ?? "").Trim();
        if (home != null)
        {
            if (folder.Length == 0 || folder == "~") folder = home;
            else if (folder.StartsWith("~/", StringComparison.Ordinal)) folder = home.TrimEnd('/') + folder[1..];
        }
        return (home, folder);
    }

    /// <summary>
    /// Records which conversation each live Copilot pane is running. Local panes: Copilot's
    /// <c>inuse.&lt;pid&gt;.lock</c> files matched to the pane's process tree. WSL panes: Linux
    /// pids are invisible to that tree, so the live conversation in the pane's folder —
    /// only when exactly one Copilot pane runs in that distro folder. Disk and process
    /// enumeration run on the thread pool. Returns true when anything changed.
    /// </summary>
    private async Task<bool> CaptureCopilotSessionsAsync()
    {
        if (_copilotCaptureRunning) return false;
        var live = _vm.Sessions
            .Where(v => CopilotSessionService.IsCopilotCommand(v.Command)
                        && v.Pty is { ProcessId: > 0, HasExited: false })
            .ToList();
        var targets = live
            .Where(v => v.Session.Kind == SessionKind.Local)
            .Select(v => (session: v.Session, pid: v.Pty!.ProcessId))
            .ToList();
        var wsl = live.Where(v => v.Session.Kind == SessionKind.Wsl).Select(v => v.Session).ToList();
        if (targets.Count == 0 && wsl.Count == 0) return false;

        _copilotCaptureRunning = true;
        try
        {
            var found = new List<(ShellSession session, string id)>();
            if (targets.Count > 0)
            {
                var pids = targets.Select(t => t.pid).ToList();
                var running = await Task.Run(() => CopilotSessionService.FindRunningSessions(pids));
                foreach (var (session, pid) in targets)
                    if (running.TryGetValue(pid, out var id)) found.Add((session, id));
            }

            var wslResolved = new List<(ShellSession session, string home, string folder)>();
            foreach (var s in wsl)
            {
                var (home, folder) = await ResolveWslFoldersAsync(s);
                if (home != null) wslResolved.Add((s, home, folder));
            }
            foreach (var group in wslResolved.GroupBy(w => (w.session.WslDistro, CopilotSessionService.NormalizeLinuxPath(w.folder))))
            {
                if (group.Count() != 1) continue;   // two panes in one folder: can't tell them apart
                var (s, home, folder) = group.First();
                string distro = s.WslDistro;
                var id = await Task.Run(() => CopilotSessionService.FindRunningWslSession(distro, home, folder));
                if (id != null) found.Add((s, id));
            }

            bool changed = false;
            foreach (var (session, id) in found)
            {
                if (string.Equals(session.CopilotSessionId, id, StringComparison.OrdinalIgnoreCase)
                    && _copilotClaims.TryGetValue(id, out var owner) && owner == session.Id)
                    continue;
                ClaimCopilotSession(session, id);
                changed = true;
            }
            return changed;
        }
        catch (Exception ex)
        {
            Log($"Copilot capture failed: {ex.Message}");
            return false;
        }
        finally { _copilotCaptureRunning = false; }
    }

    /// <summary>
    /// Re-captures once a minute, so the saved id follows <c>/new</c> or <c>/resume</c>
    /// inside a pane and survives a crash. App close captures once more before saving.
    /// </summary>
    private void StartCopilotCaptureTimer()
    {
        if (_copilotCaptureTimer != null) return;
        _copilotCaptureTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _copilotCaptureTimer.Tick += async (_, _) =>
        {
            if (_isShuttingDown) return;
            if (await CaptureCopilotSessionsAsync()) _vm.SaveStateDebounced();
        };
        _copilotCaptureTimer.Start();
    }
}
