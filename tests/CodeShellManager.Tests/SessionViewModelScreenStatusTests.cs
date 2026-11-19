using System;
using CodeShellManager.Models;
using CodeShellManager.ViewModels;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary>
/// Screen-derived status on <see cref="SessionViewModel"/>: snapshots drive the same
/// indicators as OSC 7501, and a program that turns out to report OSC 7501 itself takes over.
/// </summary>
public class SessionViewModelScreenStatusTests
{
    private static readonly DateTime T0 = new(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

    private static SessionViewModel MakeVm() =>
        new(new ShellSession { Id = "s", Name = "s", Kind = SessionKind.Ssh, SshHost = "example.invalid", Command = "copilot" });

    private static readonly string[] Working = ["◎ Thinking (Esc to cancel)", "│ > │"];
    private static readonly string[] Idle = ["● Done.", "│ >  Enter @ to mention files │"];
    private static readonly string[] Approval = ["Do you want to run this command?", "❯ 1. Yes", "  2. No (Esc)"];

    [Fact]
    public void Working_snapshot_sets_working()
    {
        var vm = MakeVm();
        vm.ApplyScreenSnapshot(Working, settled: false, T0);
        Assert.True(vm.HasProgramStatus);
        Assert.True(vm.IsScreenStatus);
        Assert.True(vm.IsWorking);
        Assert.False(vm.NeedsAttention);
    }

    [Fact]
    public void Approval_snapshot_is_orange_and_raises_a_notice()
    {
        var vm = MakeVm();
        var notice = vm.ApplyScreenSnapshot(Approval, settled: false, T0);
        Assert.True(vm.IsWaitingForApproval);
        Assert.True(vm.NeedsAttention);
        Assert.Equal("Do you want to run this command?", notice!.Message);
    }

    [Fact]
    public void Finished_turn_badges_done()
    {
        var vm = MakeVm();
        vm.ApplyScreenSnapshot(Working, settled: false, T0);
        var notice = vm.ApplyScreenSnapshot(Idle, settled: true, T0.AddSeconds(30));
        Assert.False(vm.IsWorking);
        Assert.True(vm.NeedsAttention);
        Assert.Equal("Finished", notice!.Message);
    }

    [Fact]
    public void A_native_report_takes_over_and_screen_snapshots_stop()
    {
        var vm = MakeVm();
        vm.ApplyScreenSnapshot(Approval, settled: false, T0);
        vm.ApplyProgramStatus("state=idle", T0.AddSeconds(1));

        Assert.False(vm.IsScreenStatus);
        Assert.False(vm.IsWaitingForApproval);   // the screen's record was dropped

        vm.ApplyScreenSnapshot(Working, settled: false, T0.AddSeconds(2));
        Assert.False(vm.IsWorking);              // ignored from now on
    }

    [Fact]
    public void Snapshots_after_exit_cannot_leave_a_stuck_working_state()
    {
        var vm = MakeVm();
        vm.OnProcessExited();
        vm.ApplyScreenSnapshot(Working, settled: false, T0);
        Assert.False(vm.IsWorking);
    }
}
