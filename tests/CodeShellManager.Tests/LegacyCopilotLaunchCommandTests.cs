using CodeShellManager.Models;
using CodeShellManager.Services;
using Xunit;

namespace CodeShellManager.Tests;

/// <summary><c>gh copilot suggest</c> → <c>copilot</c> in saved settings (AppSettings.MigrateLegacyLaunchCommands).</summary>
public class LegacyCopilotLaunchCommandTests
{
    [Fact]
    public void Gh_copilot_suggest_is_rewritten_to_copilot()
    {
        var s = new AppSettings { LaunchCommands = ["claude", "gh copilot suggest", "pwsh"] };
        s.MigrateLegacyLaunchCommands();
        Assert.Equal(["claude", "copilot", "pwsh"], s.LaunchCommands);
    }

    [Fact]
    public void An_existing_copilot_entry_is_not_duplicated()
    {
        var s = new AppSettings { LaunchCommands = ["copilot", "gh copilot suggest"] };
        s.MigrateLegacyLaunchCommands();
        Assert.Equal(["copilot"], s.LaunchCommands);
    }

    [Fact]
    public void The_default_command_follows()
    {
        var s = new AppSettings { DefaultCommand = "gh copilot suggest" };
        s.MigrateLegacyLaunchCommands();
        Assert.Equal("copilot", s.DefaultCommand);
    }

    [Fact]
    public void User_variants_are_left_alone()
    {
        var s = new AppSettings
        {
            DefaultCommand = "gh copilot explain",
            LaunchCommands = ["gh copilot suggest -t shell"],
        };
        s.MigrateLegacyLaunchCommands();
        Assert.Equal("gh copilot explain", s.DefaultCommand);
        Assert.Equal(["gh copilot suggest -t shell"], s.LaunchCommands);
    }

    [Fact]
    public void Normalize_runs_it_on_load()
    {
        var state = new AppState { Settings = new AppSettings { LaunchCommands = ["gh copilot suggest"] } };
        StateService.Normalize(state);
        Assert.Equal(["copilot"], state.Settings.LaunchCommands);
    }
}
