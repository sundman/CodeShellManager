using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary>
/// Copilot auto-resume: which conversation a restored pane gets. Two panes in one folder
/// must never resume the same conversation, and a conversation still running elsewhere
/// must not be reopened.
/// </summary>
public class CopilotSessionServiceTests : IDisposable
{
    private readonly string _home;
    private static readonly string A = "11111111-1111-1111-1111-111111111111";
    private static readonly string B = "22222222-2222-2222-2222-222222222222";
    private static readonly string C = "33333333-3333-3333-3333-333333333333";

    public CopilotSessionServiceTests()
    {
        _home = Path.Combine(Path.GetTempPath(), "csm-copilot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_home, "session-state"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch { }
    }

    private void MakeSession(string id, string cwd, string updatedAt, params int[] lockPids) =>
        MakeSession(id, cwd, updatedAt, hasEvents: true, lockPids);

    private void MakeSession(string id, string cwd, string updatedAt, bool hasEvents, params int[] lockPids)
    {
        string dir = Path.Combine(_home, "session-state", id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "workspace.yaml"),
            $"id: {id}\ncwd: {cwd}\nname: test\ncreated_at: 2026-11-01T00:00:00.000Z\nupdated_at: {updatedAt}\n");
        if (hasEvents) File.WriteAllText(Path.Combine(dir, "events.jsonl"), "{}\n");
        foreach (int pid in lockPids) File.WriteAllText(Path.Combine(dir, $"inuse.{pid}.lock"), "");
    }

    [Fact]
    public void Choose_SkipsEmptyConversations_RecordedOrNewest()
    {
        // Opened but never used: no events.jsonl, and copilot --resume rejects the id.
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z");
        MakeSession(B, @"C:\Repo", "2026-11-30T12:00:00.000Z", hasEvents: false);
        var all = CopilotSessionService.ReadWorkspaces(_home);

        Assert.Equal(A, CopilotSessionService.Choose(all, B, true, @"C:\Repo", None, _ => false));
        Assert.Equal(A, CopilotSessionService.Choose(all, null, false, @"C:\Repo", None, _ => false));
    }

    private static readonly HashSet<string> None = new();

    [Fact]
    public void ReadWorkspaces_ParsesCwdUpdatedAtAndLocks_SkipsNonGuidFolders()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z", 4242);
        Directory.CreateDirectory(Path.Combine(_home, "session-state", "not-a-guid"));

        var all = CopilotSessionService.ReadWorkspaces(_home);

        var w = Assert.Single(all);
        Assert.Equal(A, w.Id);
        Assert.Equal(@"C:\Repo", w.Cwd);
        Assert.Equal(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc), w.UpdatedAt.ToUniversalTime());
        Assert.Equal(new[] { 4242 }, w.LockPids);
    }

    [Fact]
    public void Choose_PrefersRecordedId_OverNewerOneInSameFolder()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z");
        MakeSession(B, @"C:\Repo", "2026-11-30T12:00:00.000Z");
        var all = CopilotSessionService.ReadWorkspaces(_home);

        Assert.Equal(A, CopilotSessionService.Choose(all, A, false, @"C:\Repo", None, _ => false));
    }

    [Fact]
    public void Choose_FallsBackToNewestInFolder_CaseAndTrailingSlashInsensitive()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z");
        MakeSession(B, @"c:\repo\", "2026-11-30T12:00:00.000Z");
        MakeSession(C, @"C:\Other", "2026-11-30T13:00:00.000Z");
        var all = CopilotSessionService.ReadWorkspaces(_home);

        Assert.Equal(B, CopilotSessionService.Choose(all, null, false, @"C:\Repo", None, _ => false));
    }

    [Fact]
    public void Choose_SkipsConversationsClaimedByAnotherPane()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z");
        MakeSession(B, @"C:\Repo", "2026-11-30T12:00:00.000Z");
        var all = CopilotSessionService.ReadWorkspaces(_home);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { B };

        Assert.Equal(A, CopilotSessionService.Choose(all, B, false, @"C:\Repo", claimed, _ => false));
    }

    [Fact]
    public void Choose_SkipsConversationRunningElsewhere_UnlessItIsThePanesOwn()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T12:00:00.000Z", 777);
        var all = CopilotSessionService.ReadWorkspaces(_home);
        Func<int, bool> alive = pid => pid == 777;

        // Restore at startup: an orphaned copilot still holds it — don't open it twice.
        Assert.Null(CopilotSessionService.Choose(all, A, false, @"C:\Repo", None, alive));
        // Restart / wake of the pane that owns it: the old process may still be exiting.
        Assert.Equal(A, CopilotSessionService.Choose(all, A, true, @"C:\Repo", None, alive));
    }

    [Fact]
    public void Choose_InvalidRecordedId_IsIgnored()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z");
        var all = CopilotSessionService.ReadWorkspaces(_home);

        Assert.Equal(A, CopilotSessionService.Choose(all, "x; Remove-Item C:\\", false, @"C:\Repo", None, _ => false));
    }

    [Fact]
    public void MatchRunning_MapsLockPidToPaneThroughProcessTree()
    {
        MakeSession(A, @"C:\Repo", "2026-11-30T10:00:00.000Z", 300);   // pane 1: 100 → 200 → 300
        MakeSession(B, @"C:\Repo", "2026-11-30T11:00:00.000Z", 600);   // pane 2: 400 → 500 → 600
        MakeSession(C, @"C:\Repo", "2026-11-30T12:00:00.000Z", 900);   // outside any pane
        var all = CopilotSessionService.ReadWorkspaces(_home);
        var parents = new Dictionary<int, int>
        {
            [100] = 1, [200] = 100, [300] = 200,
            [400] = 1, [500] = 400, [600] = 500,
            [900] = 1,
        };

        var map = CopilotSessionService.MatchRunning(all, new[] { 100, 400 }, parents);

        Assert.Equal(2, map.Count);
        Assert.Equal(A, map[100]);
        Assert.Equal(B, map[400]);
    }

    [Fact]
    public void Choose_WithLinuxPaths_IsCaseSensitive_AndIgnoresTrailingSlash()
    {
        MakeSession(A, "/home/u/Proj", "2026-11-30T12:00:00.000Z");
        MakeSession(B, "/home/u/proj/", "2026-11-30T10:00:00.000Z");
        var all = CopilotSessionService.ReadWorkspaces(_home);

        Assert.Equal(B, CopilotSessionService.Choose(all, null, false, "/home/u/proj", None, _ => false,
            CopilotSessionService.NormalizeLinuxPath));
    }

    [Theory]
    [InlineData("copilot", "", false)]
    [InlineData("copilot", "--continue", true)]
    [InlineData("copilot", "--resume=abc", true)]
    [InlineData("copilot --resume", "", true)]
    [InlineData("copilot", "-r abc", true)]
    [InlineData("copilot", "--allow-all-tools", false)]
    public void HasResumeFlag(string command, string args, bool expected) =>
        Assert.Equal(expected, CopilotSessionService.HasResumeFlag(command, args));
}
