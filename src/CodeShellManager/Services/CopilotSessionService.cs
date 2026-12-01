using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace CodeShellManager.Services;

/// <summary>
/// Finds Copilot CLI conversations so a restored pane can relaunch the one it was running
/// with <c>copilot --resume=&lt;id&gt;</c>.
///
/// Copilot keeps each conversation in <c>$COPILOT_HOME/session-state/&lt;id&gt;/</c> (default
/// <c>~/.copilot</c>). <c>workspace.yaml</c> there records <c>cwd</c> and <c>updated_at</c>, and a
/// running Copilot holds an <c>inuse.&lt;pid&gt;.lock</c> file whose pid is the
/// <c>copilot.exe</c> process. Walking that pid's parents up to a pane's PTY child tells which
/// pane runs which conversation — exact even with several panes in one folder.
/// </summary>
public static class CopilotSessionService
{
    public static bool IsCopilotCommand(string? command) =>
        AgentDetector.Detect(command) == AgentKind.Copilot;

    /// <summary>True when the launch already picks a conversation itself.</summary>
    public static bool HasResumeFlag(string? command, string? args)
    {
        string all = $" {command} {args} ";
        return all.Contains(" --resume", StringComparison.Ordinal)
            || all.Contains(" --continue", StringComparison.Ordinal)
            || all.Contains(" -r ", StringComparison.Ordinal)
            || all.Contains(" -r=", StringComparison.Ordinal);
    }

    /// <summary>Only a GUID is ever put on a command line — state.json is untrusted.</summary>
    public static bool IsValidSessionId(string? id) =>
        id != null && Guid.TryParseExact(id, "D", out _);

    internal static string ResolveCopilotHome(string? copilotHome, string userProfile) =>
        string.IsNullOrWhiteSpace(copilotHome) ? Path.Combine(userProfile, ".copilot") : copilotHome;

    public static string DefaultHome => ResolveCopilotHome(
        Environment.GetEnvironmentVariable("COPILOT_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    // ── WSL ───────────────────────────────────────────────────────────────────
    // A Copilot inside a distro keeps its state in the Linux home (~/.copilot), reached
    // from Windows as \\wsl$\<distro>\home\<user>\.copilot. Its lock pids are Linux pids,
    // which the Windows process tree cannot see, so liveness is read from the distro's
    // /proc (also reachable over \\wsl$) and a pane is matched by folder, not by tree.
    // A Linux-side COPILOT_HOME override is not honoured.

    /// <summary>
    /// For a WSL session: the conversation to resume (see <see cref="ChooseSessionToResume"/>).
    /// <paramref name="linuxHome"/> is the distro user's home; <paramref name="linuxFolder"/>
    /// the pane's working folder. Blocking disk I/O over \\wsl$ — call off the UI thread.
    /// </summary>
    public static string? ChooseWslSessionToResume(string distro, string linuxHome, string linuxFolder,
        string? recordedId, bool recordedIsOwn, ISet<string> claimedByOthers)
    {
        try
        {
            var all = ReadWorkspaces(WslHome(distro, linuxHome));
            return Choose(all, recordedId, recordedIsOwn, linuxFolder, claimedByOthers,
                pid => IsWslCopilotAlive(distro, pid), NormalizeLinuxPath);
        }
        catch { return null; }
    }

    /// <summary>
    /// The conversation a Copilot running in <paramref name="linuxFolder"/> holds, when
    /// exactly one live one does — the caller must also make sure only one pane runs
    /// Copilot there. Null otherwise.
    /// </summary>
    public static string? FindRunningWslSession(string distro, string linuxHome, string linuxFolder)
    {
        try
        {
            string folder = NormalizeLinuxPath(linuxFolder);
            var live = ReadWorkspaces(WslHome(distro, linuxHome))
                .Where(w => NormalizeLinuxPath(w.Cwd) == folder
                            && w.LockPids.Any(pid => IsWslCopilotAlive(distro, pid)))
                .ToList();
            return live.Count == 1 ? live[0].Id : null;
        }
        catch { return null; }
    }

    internal static string WslHome(string distro, string linuxHome) =>
        Path.Combine(WslDiscoveryService.ToUncPath(distro, linuxHome), ".copilot");

    /// <summary>
    /// Linux pid <paramref name="pid"/> exists in the distro and runs copilot. The name
    /// check guards against a stale lock whose pid was reused after a WSL restart.
    /// </summary>
    private static bool IsWslCopilotAlive(string distro, int pid)
    {
        try
        {
            string cmdline = File.ReadAllText(Path.Combine(
                WslDiscoveryService.ToUncPath(distro, "/proc"), pid.ToString(), "cmdline"));
            return cmdline.Contains("copilot", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal static string NormalizeLinuxPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string p = path.Trim().Replace('\\', '/');
        return p.Length > 1 ? p.TrimEnd('/') : p;
    }

    /// <param name="HasConversation">
    /// <c>events.jsonl</c> exists and is non-empty. A Copilot that was opened and never used
    /// leaves a folder without it, and <c>--resume</c> on such an id fails with
    /// "No session, task, or name matched".
    /// </param>
    internal sealed record Workspace(string Id, string Cwd, DateTime UpdatedAt, IReadOnlyList<int> LockPids,
        bool HasConversation = true);

    /// <summary>
    /// Picks the conversation to resume for a pane: its own recorded id when that still
    /// exists and nothing else is running it, otherwise the newest conversation in
    /// <paramref name="workingFolder"/> that is neither running nor already claimed by
    /// another pane in this run. Null when there is none (start fresh).
    /// </summary>
    /// <param name="recordedIsOwn">
    /// The recorded id was launched or captured by this same pane in this app run (a wake
    /// or restart). Its lock is then skipped: the outgoing copilot.exe may still be exiting.
    /// </param>
    public static string? ChooseSessionToResume(string? recordedId, bool recordedIsOwn, string workingFolder,
        ISet<string> claimedByOthers, string? home = null)
    {
        try
        {
            var all = ReadWorkspaces(home ?? DefaultHome);
            return Choose(all, recordedId, recordedIsOwn, workingFolder, claimedByOthers, IsProcessAlive);
        }
        catch { return null; }
    }

    internal static string? Choose(IReadOnlyList<Workspace> all, string? recordedId, bool recordedIsOwn,
        string workingFolder, ISet<string> claimedByOthers, Func<int, bool> isAlive,
        Func<string?, string>? normalize = null)
    {
        normalize ??= NormalizePath;
        all = all.Where(w => w.HasConversation).ToList();
        bool Free(Workspace w) =>
            !claimedByOthers.Contains(w.Id) && !w.LockPids.Any(isAlive);

        if (IsValidSessionId(recordedId))
        {
            var own = all.FirstOrDefault(w => string.Equals(w.Id, recordedId, StringComparison.OrdinalIgnoreCase));
            if (own != null && (recordedIsOwn ? !claimedByOthers.Contains(own.Id) : Free(own))) return own.Id;
        }

        string folder = normalize(workingFolder);
        if (folder.Length == 0) return null;
        return all
            .Where(w => normalize(w.Cwd) == folder && Free(w))
            .OrderByDescending(w => w.UpdatedAt)
            .Select(w => w.Id)
            .FirstOrDefault();
    }

    /// <summary>
    /// For each PTY root pid, the conversation a Copilot process below it currently holds.
    /// Pids with no running Copilot are absent from the result.
    /// </summary>
    public static Dictionary<int, string> FindRunningSessions(IReadOnlyCollection<int> ptyRootPids, string? home = null)
    {
        var result = new Dictionary<int, string>();
        if (ptyRootPids.Count == 0) return result;
        try
        {
            var all = ReadWorkspaces(home ?? DefaultHome);
            var parents = SnapshotParents();
            return MatchRunning(all, ptyRootPids, parents);
        }
        catch { return result; }
    }

    internal static Dictionary<int, string> MatchRunning(IReadOnlyList<Workspace> all,
        IReadOnlyCollection<int> ptyRootPids, IReadOnlyDictionary<int, int> parents)
    {
        var roots = new HashSet<int>(ptyRootPids.Where(p => p > 0));
        var result = new Dictionary<int, (string id, DateTime at)>();
        foreach (var w in all)
        {
            foreach (int pid in w.LockPids)
            {
                if (!parents.ContainsKey(pid)) continue;   // not running
                int cur = pid;
                for (int depth = 0; depth < 32; depth++)
                {
                    if (roots.Contains(cur))
                    {
                        if (!result.TryGetValue(cur, out var prev) || w.UpdatedAt > prev.at)
                            result[cur] = (w.Id, w.UpdatedAt);
                        break;
                    }
                    if (!parents.TryGetValue(cur, out int parent) || parent == 0 || parent == cur) break;
                    cur = parent;
                }
            }
        }
        return result.ToDictionary(kv => kv.Key, kv => kv.Value.id);
    }

    internal static List<Workspace> ReadWorkspaces(string home)
    {
        var list = new List<Workspace>();
        string root = Path.Combine(home, "session-state");
        if (!Directory.Exists(root)) return list;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            string id = Path.GetFileName(dir);
            if (!IsValidSessionId(id)) continue;
            string yaml = Path.Combine(dir, "workspace.yaml");
            if (!File.Exists(yaml)) continue;
            try
            {
                string cwd = "";
                DateTime updated = default;
                foreach (var line in File.ReadLines(yaml))
                {
                    if (line.StartsWith("cwd:", StringComparison.Ordinal))
                        cwd = Unquote(line[4..].Trim());
                    else if (line.StartsWith("updated_at:", StringComparison.Ordinal)
                             && DateTime.TryParse(Unquote(line[11..].Trim()), null,
                                 System.Globalization.DateTimeStyles.AdjustToUniversal
                                 | System.Globalization.DateTimeStyles.AssumeUniversal, out var u))
                        updated = u;
                }
                if (updated == default) updated = File.GetLastWriteTimeUtc(yaml);

                var pids = new List<int>();
                foreach (var f in Directory.EnumerateFiles(dir, "inuse.*.lock"))
                {
                    var parts = Path.GetFileName(f).Split('.');
                    if (parts.Length == 3 && int.TryParse(parts[1], out int pid)) pids.Add(pid);
                }
                var events = new FileInfo(Path.Combine(dir, "events.jsonl"));
                list.Add(new Workspace(id, cwd, updated, pids, events.Exists && events.Length > 0));
            }
            catch { /* unreadable entry — skip */ }
        }
        return list;
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[^1] == s[0] ? s[1..^1] : s;

    internal static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { path = Path.GetFullPath(path); } catch { }
        return path.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    // ── pid → parent pid, one Toolhelp snapshot ──────────────────────────────

    private static Dictionary<int, int> SnapshotParents()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return map;
            do { map[(int)e.th32ProcessID] = (int)e.th32ParentProcessID; }
            while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
