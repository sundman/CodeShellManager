using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary><see cref="RecentFiles"/>, <see cref="FileOpener.OpenTarget"/> and <see cref="RecentFilesWatcher"/>.</summary>
public class RecentFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "csm-recent-" + Guid.NewGuid().ToString("N"));

    public RecentFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Write(string relative, DateTime modifiedUtc, string content = "x")
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, modifiedUtc);
        return path;
    }

    private static readonly DateTime T0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    // ── What is opened with a click ───────────────────────────────────────

    [Theory]
    [InlineData("report.docx")]
    [InlineData("notes.MD")]
    [InlineData("export.csv")]
    [InlineData("data.json")]
    [InlineData("chart.png")]
    [InlineData("paper.pdf")]
    public void Documents_data_and_images_open(string name) =>
        Assert.True(RecentFiles.CanOpenDirectly(name));

    [Theory]
    [InlineData("setup.exe")]
    [InlineData("run.ps1")]
    [InlineData("go.bat")]
    [InlineData("go.cmd")]
    [InlineData("shortcut.lnk")]
    [InlineData("site.url")]
    [InlineData("page.hta")]
    [InlineData("x.js")]
    [InlineData("x.vbs")]
    [InlineData("book.xlsm")]          // macro-enabled Office
    [InlineData("doc.docm")]
    [InlineData("noextension")]
    [InlineData("report.pdf.exe")]
    public void Anything_that_can_run_code_is_show_in_folder_only(string name) =>
        Assert.False(RecentFiles.CanOpenDirectly(name));

    [Fact]
    public void OpenTarget_refuses_relative_missing_and_non_document_paths()
    {
        string doc = Write("docs/a.md", T0);
        string exe = Write("files/tool.exe", T0);
        Assert.Equal(Path.GetFullPath(doc), FileOpener.OpenTarget(doc));
        Assert.Null(FileOpener.OpenTarget(exe));
        Assert.Null(FileOpener.OpenTarget(Path.Combine(_root, "docs", "gone.md")));
        Assert.Null(FileOpener.OpenTarget("docs/a.md"));
        Assert.Null(FileOpener.OpenTarget(""));
    }

    [Fact]
    public void OpenTarget_refuses_a_link_dressed_as_a_document()
    {
        string target = Write("files/tool.exe", T0);
        string link = Path.Combine(_root, "docs", "notes.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        try { File.CreateSymbolicLink(link, target); }
        catch { return; }   // no symlink privilege (Windows without developer mode): nothing to test
        Assert.Null(FileOpener.OpenTarget(link));
    }

    // ── What is listed ────────────────────────────────────────────────────

    [Theory]
    [InlineData("~$report.docx")]
    [InlineData(".~lock.sheet.xlsx#")]
    [InlineData(".hidden")]
    [InlineData("draft.md~")]
    [InlineData("download.crdownload")]
    [InlineData("save.tmp")]
    [InlineData("x.part")]
    public void Lock_temp_and_dot_files_are_ignored(string name) =>
        Assert.True(RecentFiles.IsIgnored(Path.Combine("C:", "x", name)));

    [Fact]
    public void Scan_lists_newest_first_with_the_subfolder_as_category()
    {
        Write("docs/old.md", T0.AddHours(-3));
        Write("data/export.csv", T0.AddHours(-1));
        Write("images/chart.png", T0);
        Write("top.txt", T0.AddHours(-2));
        Write("docs/~$locked.docx", T0.AddMinutes(5));    // ignored

        var list = RecentFiles.Scan([_root], includeSubfolders: true, max: 10);

        Assert.Equal(["chart.png", "export.csv", "top.txt", "old.md"], list.Select(f => f.Name));
        Assert.Equal(["images", "data", Path.GetFileName(_root), "docs"], list.Select(f => f.Category));
    }

    [Fact]
    public void Scan_honours_max_and_the_subfolder_switch()
    {
        for (int i = 0; i < 15; i++) Write($"docs/n{i:00}.md", T0.AddMinutes(i));
        Write("top.md", T0.AddHours(-1));

        Assert.Equal(10, RecentFiles.Scan([_root], true, 10).Count);
        Assert.Equal("n14.md", RecentFiles.Scan([_root], true, 10)[0].Name);
        Assert.Equal(["top.md"], RecentFiles.Scan([_root], includeSubfolders: false, max: 10).Select(f => f.Name));
    }

    [Fact]
    public void Missing_folders_contribute_nothing()
    {
        Write("a.md", T0);
        var list = RecentFiles.Scan([_root, Path.Combine(_root, "nope")], true, 10);
        Assert.Single(list);
    }

    [Fact]
    public void A_folder_listed_twice_lists_its_files_once()
    {
        Write("a.md", T0);
        Assert.Single(RecentFiles.Scan([_root, _root], true, 10));
    }

    // ── Settings input ────────────────────────────────────────────────────

    [Fact]
    public void Folders_expand_tilde_and_reject_relative_input()
    {
        string home = Path.Combine(_root, "home");
        Assert.Equal(home, RecentFiles.ResolveFolder("~", home));
        Assert.Equal(Path.Combine(home, ".copilot"), RecentFiles.ResolveFolder("~/.copilot", home));
        Assert.Equal(Path.Combine(home, ".copilot"), RecentFiles.ResolveFolder("\"~/.copilot\"", home));
        Assert.Null(RecentFiles.ResolveFolder("relative/path", home));
        Assert.Null(RecentFiles.ResolveFolder("   ", home));
        Assert.Null(RecentFiles.ResolveFolder(null, home));
    }

    // ── Pasting into a session ────────────────────────────────────────────

    [Fact]
    public void A_wsl_session_gets_a_linux_path()
    {
        Assert.Equal("/home/u/.copilot/docs/a.md",
            RecentFiles.PathForSession(@"\\wsl$\Ubuntu-24.04\home\u\.copilot\docs\a.md", isWsl: true, "Ubuntu-24.04"));
        Assert.Equal("/mnt/c/Users/u/.copilot/docs/a.md",
            RecentFiles.PathForSession(@"C:\Users\u\.copilot\docs\a.md", isWsl: true, "Ubuntu-24.04"));
        Assert.Equal("'/mnt/c/My Files/it'\\''s.md'",
            RecentFiles.PathForSession(@"C:\My Files\it's.md", isWsl: true, "Ubuntu-24.04"));
    }

    [Fact]
    public void Another_distro_stays_a_unc_path()
    {
        Assert.Equal(@"\\wsl$\Debian\home\u\a.md",
            RecentFiles.PathForSession(@"\\wsl$\Debian\home\u\a.md", isWsl: true, "Ubuntu-24.04"));
    }

    [Fact]
    public void A_windows_session_gets_the_path_quoted_only_when_needed()
    {
        Assert.Equal(@"C:\x\a.md", RecentFiles.PathForSession(@"C:\x\a.md", isWsl: false, null));
        Assert.Equal("\"C:\\My Files\\a.md\"", RecentFiles.PathForSession(@"C:\My Files\a.md", isWsl: false, null));
    }

    [Fact]
    public void Sizes_read_naturally()
    {
        Assert.Equal("512 B", RecentFiles.Size(512));
        Assert.Equal("1.5 KB", RecentFiles.Size(1536));
        Assert.Equal("3 MB", RecentFiles.Size(3 * 1024 * 1024));
    }

    // ── Watcher ───────────────────────────────────────────────────────────

    [Fact]
    public async Task The_watcher_reports_the_first_scan_and_then_a_new_file()
    {
        Write("docs/first.md", T0);
        var updates = new List<IReadOnlyList<RecentFile>>();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();

        using var w = new RecentFilesWatcher([_root], includeSubfolders: true, max: 10);
        w.Updated += list =>
        {
            lock (updates) updates.Add(list);
            if (list.Any(f => f.Name == "second.md")) second.TrySetResult();
            else first.TrySetResult();
        };
        w.Start();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));

        File.WriteAllText(Path.Combine(_root, "docs", "second.md"), "y");
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));

        lock (updates)
        {
            Assert.Equal("first.md", Assert.Single(updates[0]).Name);
            Assert.Equal("second.md", updates[^1][0].Name);   // newest first
        }
    }

    [Fact]
    public async Task Lock_file_churn_alone_does_not_trigger_a_rescan()
    {
        Write("docs/a.md", T0);
        int count = 0;
        var first = new TaskCompletionSource();
        using var w = new RecentFilesWatcher([_root], true, 10);
        w.Updated += _ => { Interlocked.Increment(ref count); first.TrySetResult(); };
        w.Start();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));

        File.WriteAllText(Path.Combine(_root, "docs", "~$a.docx"), "lock");
        await Task.Delay(RecentFilesWatcher.Debounce + TimeSpan.FromMilliseconds(700));
        Assert.Equal(1, Volatile.Read(ref count));
    }
}
