using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CodeShellManager.Services;

/// <summary>
/// Opening a FILE from the Recent files list: in its default program, or selected in its
/// folder. The sibling of <see cref="FolderOpener"/>, with the same rule that nothing here
/// runs on the caller's thread. See "Recent files" in CLAUDE.md.
/// </summary>
public static class FileOpener
{
    /// <summary>
    /// The file to hand to the shell, or null when it must not be opened: not fully
    /// qualified, missing, a link (a <c>notes.pdf</c> symlink can point at a program), or a
    /// type outside <see cref="RecentFiles.CanOpenDirectly"/>. Touches the disk.
    /// </summary>
    public static string? OpenTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            string full = Path.GetFullPath(path);
            if (!RecentFiles.CanOpenDirectly(full)) return null;
            var fi = new FileInfo(full);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return full;
        }
        catch { return null; }
    }

    /// <summary>Opens the file in its default program. False when refused or the shell failed; never throws.</summary>
    public static Task<bool> OpenAsync(string? path) => Task.Run(() =>
    {
        string? target = OpenTarget(path);
        if (target == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Verb = "open" })?.Dispose();
            return true;
        }
        catch { return false; }
    });

    /// <summary>
    /// Opens the file's folder with the file selected. Through
    /// <c>SHOpenFolderAndSelectItems</c>, not <c>explorer /select,&lt;path&gt;</c>: Explorer
    /// splits its command line on commas, so a path containing one opened Documents instead
    /// ("Opening a folder in Explorer"). Selecting a file never runs it, so any type is fine
    /// here. Falls back to opening the folder when the file is gone or the call fails.
    /// </summary>
    public static Task<bool> ShowInFolderAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The shell call wants a COM single-threaded apartment; thread-pool threads are MTA.
        var t = new Thread(() =>
        {
            bool ok = false;
            try
            {
                string full = Path.GetFullPath(path);
                if (File.Exists(full))
                {
                    IntPtr pidl = ILCreateFromPathW(full);
                    if (pidl != IntPtr.Zero)
                    {
                        try { ok = SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0) == 0; }
                        finally { ILFree(pidl); }
                    }
                }
                if (!ok) ok = FolderOpener.OpenAsync(Path.GetDirectoryName(full)).GetAwaiter().GetResult();
            }
            catch { ok = false; }
            tcs.TrySetResult(ok);
        })
        { IsBackground = true, Name = "ShowInFolder" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint flags);
}
