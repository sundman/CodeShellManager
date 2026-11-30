using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Threading.Timer;

namespace CodeShellManager.Services;

/// <summary>
/// Keeps the Recent files list current: one <see cref="RecentFiles.Scan"/> at start, then
/// one more 750ms after the last change any watcher saw. A rescan rather than patching the
/// list from events, because events are lossy (buffer overflow, renames across folders,
/// deletes) and the folders are small; the scan is bounded anyway.
///
/// <para>Local folders use <see cref="FileSystemWatcher"/>. <c>\\wsl$</c> and other UNC
/// paths are polled every 30s instead: change notifications over the WSL 9p share and SMB
/// are unreliable, and a watcher that silently never fires is worse than a slow refresh.
/// Everything runs on the thread pool; <see cref="Updated"/> is raised there too.</para>
/// </summary>
public sealed class RecentFilesWatcher : IDisposable
{
    internal static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(750);
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly IReadOnlyList<string> _roots;
    private readonly bool _includeSubfolders;
    private readonly int _max;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounce;
    private readonly Timer? _poll;
    private int _scanning;
    private int _rescanWanted;
    private volatile bool _disposed;

    /// <summary>The new list, newest first. Raised on a thread-pool thread.</summary>
    public event Action<IReadOnlyList<RecentFile>>? Updated;

    public RecentFilesWatcher(IReadOnlyList<string> roots, bool includeSubfolders, int max)
    {
        _roots = roots;
        _includeSubfolders = includeSubfolders;
        _max = max;
        _debounce = new Timer(_ => RunScan(), null, Timeout.Infinite, Timeout.Infinite);

        bool anyPolled = false;
        foreach (string root in roots)
        {
            if (root.StartsWith(@"\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal))
            {
                anyPolled = true;
                continue;
            }
            try
            {
                if (!Directory.Exists(root)) continue;
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = includeSubfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };
                w.Created += OnFsEvent;
                w.Changed += OnFsEvent;
                w.Deleted += OnFsEvent;
                w.Renamed += OnFsEvent;
                w.Error += (_, _) => Schedule();     // overflow: the rescan catches up
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { /* unwatchable (permissions, odd file system): it is still scanned */ }
        }

        // A folder that did not exist yet (an agent that has not written anything) is picked
        // up by polling too, so the list fills in without restarting the app.
        if (anyPolled || roots.Any(r => !_watchers.Any(w => string.Equals(w.Path, r, StringComparison.OrdinalIgnoreCase))))
            _poll = new Timer(_ => Schedule(), null, PollInterval, PollInterval);
    }

    /// <summary>Starts the first scan (off the caller's thread).</summary>
    public void Start() => Task.Run(RunScan);

    private void OnFsEvent(object? sender, FileSystemEventArgs e)
    {
        // Lock files and temp saves churn constantly while Office or an agent writes; they
        // are never listed, so they never need a rescan.
        if (RecentFiles.IsIgnored(e.FullPath) && (e is not RenamedEventArgs r || RecentFiles.IsIgnored(r.OldFullPath)))
            return;
        Schedule();
    }

    private void Schedule()
    {
        if (_disposed) return;
        try { _debounce.Change(Debounce, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    private void RunScan()
    {
        if (_disposed) return;
        // One scan at a time; a change during a scan asks for exactly one more.
        if (Interlocked.Exchange(ref _scanning, 1) == 1) { Interlocked.Exchange(ref _rescanWanted, 1); return; }
        try
        {
            do
            {
                Interlocked.Exchange(ref _rescanWanted, 0);
                var list = RecentFiles.Scan(_roots, _includeSubfolders, _max);
                if (!_disposed) Updated?.Invoke(list);
            }
            while (!_disposed && Interlocked.Exchange(ref _rescanWanted, 0) == 1);
        }
        catch { /* never take the app down over a sidebar list */ }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
            // A request that arrived after the loop's last check but before the flag cleared.
            if (Volatile.Read(ref _rescanWanted) == 1) Schedule();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
        _watchers.Clear();
        _debounce.Dispose();
        _poll?.Dispose();
    }
}
