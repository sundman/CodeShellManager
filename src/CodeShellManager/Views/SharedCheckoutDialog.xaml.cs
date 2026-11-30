using System.Collections.Generic;
using System.Windows;
using CodeShellManager.Services;

namespace CodeShellManager.Views;

/// <summary>What the user chose in <see cref="SharedCheckoutDialog"/>.</summary>
public enum SharedCheckoutChoice
{
    /// <summary>Don't start the session (Esc, ✕, Cancel).</summary>
    Cancel,
    /// <summary>Start it in the shared checkout as asked.</summary>
    OpenHere,
    /// <summary>Create a worktree and start the session there instead.</summary>
    Worktree,
}

/// <summary>
/// "Another agent is already working in this checkout." Shown before a session starts in a
/// checkout that another live agent session uses — see <see cref="SharedCheckout"/>.
/// Enter creates a worktree; Esc cancels; opening in the shared checkout takes a click.
/// </summary>
public partial class SharedCheckoutDialog : Window
{
    public SharedCheckoutChoice Choice { get; private set; } = SharedCheckoutChoice.Cancel;

    /// <summary>True when "Don't warn again for this checkout" was ticked and the user did not cancel.</summary>
    public bool MuteCheckout { get; private set; }

    public SharedCheckoutDialog(IReadOnlyList<string> otherNames, string checkoutRoot, string action, bool canCreateWorktree)
    {
        InitializeComponent();
        HeadlineText.Text = $"Another agent is already working in this checkout";
        DetailText.Text = SharedCheckout.Explanation(otherNames);
        FolderText.Text = checkoutRoot;
        FolderText.ToolTip = checkoutRoot;
        AnywayBtn.Content = action;
        if (!canCreateWorktree)
        {
            WorktreeBtn.Visibility = Visibility.Collapsed;
            AnywayBtn.IsDefault = true;
        }
        Loaded += (_, _) => (canCreateWorktree ? WorktreeBtn : AnywayBtn).Focus();
    }

    private void Worktree_Click(object sender, RoutedEventArgs e) => Finish(SharedCheckoutChoice.Worktree);
    private void Anyway_Click(object sender, RoutedEventArgs e) => Finish(SharedCheckoutChoice.OpenHere);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Finish(SharedCheckoutChoice.Cancel);

    private void Finish(SharedCheckoutChoice choice)
    {
        Choice = choice;
        MuteCheckout = choice != SharedCheckoutChoice.Cancel && MuteCheck.IsChecked == true;
        DialogResult = choice != SharedCheckoutChoice.Cancel;
        Close();
    }
}
