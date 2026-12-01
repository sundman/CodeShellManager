using System.Text.Json;
using CodeShellManager.Models;
using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary>
/// Pages: a session can be on several pages (primary <see cref="ShellSession.GroupId"/> plus
/// <see cref="ShellSession.AlsoOnPages"/>), and pins are per page.
/// </summary>
public class SessionPagesTests
{
    private static (SessionManager mgr, ShellSession s, string a, string b) Setup()
    {
        var mgr = new SessionManager();
        string a = mgr.AddGroup("A").Id, b = mgr.AddGroup("B").Id;
        var s = mgr.CreateSession("s", @"C:\x", "pwsh", "", a);
        return (mgr, s, a, b);
    }

    [Fact]
    public void SessionOnTwoPages_IsOnBoth_AndNotOnOther()
    {
        var (mgr, s, a, b) = Setup();
        mgr.SetSessionOnPage(s.Id, b, true);

        Assert.True(s.IsOnPage(a));
        Assert.True(s.IsOnPage(b));
        Assert.True(s.IsOnPage(null));
        Assert.False(s.IsOnPage("__UNGROUPED__"));
    }

    [Fact]
    public void LeavingPrimaryPage_PromotesNext_AndLeavingLast_PutsItOnOther()
    {
        var (mgr, s, a, b) = Setup();
        mgr.SetSessionOnPage(s.Id, b, true);
        s.PagePins[a] = 2;

        mgr.SetSessionOnPage(s.Id, a, false);
        Assert.Equal(b, s.GroupId);
        Assert.Empty(s.AlsoOnPages);
        Assert.Null(s.PinOn(a));

        mgr.SetSessionOnPage(s.Id, b, false);
        Assert.True(s.IsOnPage("__UNGROUPED__"));
    }

    [Fact]
    public void MoveToPage_LeavesOtherPages_AndDropsTheirPins()
    {
        var (mgr, s, a, b) = Setup();
        mgr.SetSessionOnPage(s.Id, b, true);
        s.PagePins[a] = 0;
        s.PagePins[b] = 1;

        mgr.SetSessionGroup(s.Id, b);

        Assert.Equal(b, s.GroupId);
        Assert.False(s.IsOnPage(a));
        Assert.Null(s.PinOn(a));
        Assert.Equal(1, s.PinOn(b));
    }

    [Fact]
    public void DeletingPrimaryPage_KeepsSessionOnItsOtherPage()
    {
        var (mgr, s, a, b) = Setup();
        mgr.SetSessionOnPage(s.Id, b, true);

        mgr.RemoveGroup(a);

        Assert.Equal(b, s.GroupId);
        Assert.Empty(s.AlsoOnPages);
    }

    [Fact]
    public void LegacyGridSlot_BecomesTheAllPagePin_AndIsNotWrittenBack()
    {
        var state = StateService.Normalize(JsonSerializer.Deserialize<AppState>(
            """{ "Sessions": [ { "GridSlot": 3 } ] }""")!);
        var s = state.Sessions[0];

        Assert.Equal(3, s.PinOn("__ALL__"));
        Assert.DoesNotContain("GridSlot", JsonSerializer.Serialize(s));
    }

    [Fact]
    public void ExplicitNullCollections_AreNormalised()
    {
        var state = StateService.Normalize(JsonSerializer.Deserialize<AppState>(
            """{ "Sessions": [ { "PagePins": null, "AlsoOnPages": null } ] }""")!);

        Assert.NotNull(state.Sessions[0].PagePins);
        Assert.False(state.Sessions[0].IsOnPage("x"));
    }
}
