using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CodeShellManager.Services;

/// <summary>One file in the sidebar's Recent files list.</summary>
/// <param name="Category">The first folder below the watched root (<c>docs</c>, <c>data</c>…), or the root's own name.</param>
public sealed record RecentFile(string Path, string Name, string Category, DateTime ModifiedUtc, long Size);

/// <summary>
/// The rules behind the sidebar's "Recent files" section: which folders to read, which
/// files to list, which may be opened with a click, and how a path is handed to a session.
/// WPF-free, tested in <c>RecentFilesTests</c>. See "Recent files" in CLAUDE.md.
/// </summary>
public static class RecentFiles
{
    /// <summary>Enumeration ceilings, so a watched folder that turns out huge cannot stall the scan.</summary>
    internal const int MaxFilesScanned = 20_000;
    internal const int MaxDepth = 8;

    /// <summary>
    /// Opening a file through the shell RUNS it when it is a program or script — and an agent
    /// writes whatever it likes into these folders. So a click opens only documents, data
    /// and images; anything else is "Show in folder" only. An allowlist on purpose: a
    /// denylist of executable types is never complete (.lnk, .url, .scr, .cpl, .msc, .hta,
    /// .js, .vbs, .wsf, .appref-ms, .library-ms, .settingcontent-ms…).
    /// </summary>
    private static readonly HashSet<string> s_openable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".log", ".pdf", ".rtf",
        ".docx", ".xlsx", ".pptx", ".doc", ".xls", ".ppt", ".odt", ".ods", ".odp",
        ".csv", ".tsv", ".json", ".jsonl", ".yaml", ".yml", ".xml", ".toml",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg", ".ico",
        ".mp4", ".mp3", ".wav",
        ".zip",
    };

    /// <summary>True when a click may open the file in its default program (see <see cref="s_openable"/>).</summary>
    public static bool CanOpenDirectly(string path) =>
        !string.IsNullOrEmpty(path) && s_openable.Contains(System.IO.Path.GetExtension(path));

    /// <summary>
    /// Files that are never listed: Office owner/lock files (<c>~$x.docx</c>,
    /// <c>.~lock.x#</c>), dot files, and partial downloads / temp files that are about to be
    /// renamed or deleted.
    /// </summary>
    public static bool IsIgnored(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        if (name.Length == 0) return true;
        if (name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith('.')) return true;
        if (name.EndsWith('~')) return true;
        string ext = System.IO.Path.GetExtension(name);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".temp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".partial", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".download", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".swp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lock", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A folder as typed in Settings, made absolute: <c>%VAR%</c> expanded and a leading
    /// <c>~</c> taken as the user profile. Null for blank or still-relative input.
    /// </summary>
    public static string? ResolveFolder(string? typed, string userProfile)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        string s = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"'));
        if (s == "~") s = userProfile;
        else if (s.StartsWith("~/", StringComparison.Ordinal) || s.StartsWith(@"~\", StringComparison.Ordinal))
            s = System.IO.Path.Combine(userProfile, s[2..]);
        return System.IO.Path.IsPathRooted(s) && !s.StartsWith('~') ? s : null;
    }

    /// <summary>
    /// The newest <paramref name="max"/> files under the given folders. Hidden, system and
    /// reparse-point entries (links, junctions) are skipped, as are <see cref="IsIgnored"/>
    /// names; a missing or unreadable folder contributes nothing. Disk I/O — off the UI thread.
    /// </summary>
    public static IReadOnlyList<RecentFile> Scan(IEnumerable<string> roots, bool includeSubfolders, int max)
    {
        var all = new List<RecentFile>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = includeSubfolders,
            MaxRecursionDepth = MaxDepth,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };

        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var dir = new DirectoryInfo(root);
                int seen = 0;
                foreach (var fi in dir.EnumerateFiles("*", options))
                {
                    if (++seen > MaxFilesScanned) break;
                    if (IsIgnored(fi.FullName)) continue;
                    try
                    {
                        all.Add(new RecentFile(fi.FullName, fi.Name, CategoryOf(root, fi.FullName),
                            fi.LastWriteTimeUtc, fi.Length));
                    }
                    catch { /* vanished between listing and stat */ }
                }
            }
            catch { /* the whole folder is unreadable */ }
        }

        return Newest(all, max);
    }

    /// <summary>Newest first, one entry per path, at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<RecentFile> Newest(IEnumerable<RecentFile> files, int max) =>
        files
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.ModifiedUtc).First())
            .OrderByDescending(f => f.ModifiedUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, max))
            .ToList();

    /// <summary>The first folder below <paramref name="root"/> on the way to <paramref name="file"/>, else the root's name.</summary>
    internal static string CategoryOf(string root, string file)
    {
        string rel;
        try { rel = System.IO.Path.GetRelativePath(root, file); }
        catch { return ""; }
        int sep = rel.IndexOfAny(['\\', '/']);
        if (sep > 0 && !rel.StartsWith("..", StringComparison.Ordinal)) return rel[..sep];
        return System.IO.Path.GetFileName(root.TrimEnd('\\', '/'));
    }

    /// <summary>
    /// The path as the session should see it when it is pasted there. A WSL session gets a
    /// Linux path: <c>\\wsl$\&lt;its distro&gt;\home\u\x</c> → <c>/home/u/x</c>, and a Windows
    /// drive path → <c>/mnt/&lt;drive&gt;/…</c>. Everything else is passed as is. Quoted when
    /// it contains a space, in the session's own convention.
    /// </summary>
    public static string PathForSession(string path, bool isWsl, string? wslDistro)
    {
        string p = path;
        if (isWsl)
        {
            var (distro, linux) = WslDiscoveryService.TryParseUncPath(path);
            if (distro != null && string.Equals(distro, wslDistro, StringComparison.OrdinalIgnoreCase))
                p = linux;
            else if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
                p = "/mnt/" + char.ToLowerInvariant(path[0]) + "/" + path[3..].Replace('\\', '/');
            return p.Contains(' ') ? "'" + p.Replace("'", "'\\''") + "'" : p;
        }
        return p.Contains(' ') ? "\"" + p + "\"" : p;
    }

    /// <summary>Glyph by type for the list row.</summary>
    public static string Icon(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" or ".txt" or ".log" or ".rtf" or ".docx" or ".doc" or ".odt" or ".pdf" => "📝",
        ".csv" or ".tsv" or ".xlsx" or ".xls" or ".ods" or ".json" or ".jsonl"
            or ".yaml" or ".yml" or ".xml" or ".toml" => "📊",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" => "🖼",
        ".pptx" or ".ppt" or ".odp" => "📽",
        _ => "📄",
    };

    /// <summary>"12 KB", "3.4 MB" — for the tooltip.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
    };
}
