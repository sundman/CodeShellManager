using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeShellManager.ViewModels;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace CodeShellManager;

/// <summary>
/// Pages: the session groups, presented as tabs above the terminal grid. Each page shows
/// only its own sessions (FilterGridByActiveGroup) and remembers its own layout
/// (PerGroupLayout), so the existing group machinery does the work — this adds the bar,
/// Ctrl+PgUp / Ctrl+PgDn, and "page" wording. Shown in the FilterStrip display mode.
/// </summary>
public partial class MainWindow
{
    private static readonly SolidColorBrush PageFg = PageBrush(0xcd, 0xd6, 0xf4);
    private static readonly SolidColorBrush PageMuted = PageBrush(0x6c, 0x70, 0x86);
    private static readonly SolidColorBrush PageActiveBg = PageBrush(0x31, 0x32, 0x44);
    private static readonly SolidColorBrush PageAccent = PageBrush(0x89, 0xb4, 0xfa);

    private static SolidColorBrush PageBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    /// <summary>
    /// The pages in tab order: All (when there are pages), each page, then "Other" for
    /// sessions on no page (only while there are some).
    /// </summary>
    private List<(string? key, string name)> PageKeys()
    {
        var list = new List<(string?, string)>();
        if (_sessionManager.Groups.Count == 0) return list;
        list.Add((null, "All"));
        foreach (var g in _sessionManager.Groups.OrderBy(g => g.SortOrder)) list.Add((g.Id, g.Name));
        bool anyOther = _sessionManager.Sessions.Any(s => s.IsOnPage(GroupFilter.Ungrouped));
        if (anyOther || _vm.ActiveGroupId == GroupFilter.Ungrouped) list.Add((GroupFilter.Ungrouped, "Other"));
        return list;
    }

    private void RebuildPageBar()
    {
        bool show = _vm.Settings.GroupDisplayMode == Models.GroupDisplayMode.FilterStrip;
        PageBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PageBarPanel.Children.Clear();
        if (!show) return;

        foreach (var (key, name) in PageKeys())
            PageBarPanel.Children.Add(BuildPageTab(key, name));

        var add = new Border
        {
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = _sessionManager.Groups.Count == 0
                ? "New page — group sessions onto named pages, each with its own layout"
                : "New page",
            Child = new TextBlock
            {
                Text = _sessionManager.Groups.Count == 0 ? "＋ New page" : "＋",
                Foreground = PageMuted,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        add.MouseLeftButtonUp += (_, _) => PromptCreatePage();
        PageBarPanel.Children.Add(add);
    }

    private Border BuildPageTab(string? key, string name)
    {
        bool active = _vm.ActiveGroupId == key;
        int count = _vm.Sessions.Count(s => s.Session.IsOnPage(key));
        string layout = LayoutShortName(_vm.LayoutForPage(key));

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = PageFg,
            FontSize = 12,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock
        {
            Text = $"  {count} · {layout}",
            Foreground = PageMuted,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        });

        var tab = new Border
        {
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(0, 0, 2, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0, 0, 0, 2),
            Background = active ? PageActiveBg : Brushes.Transparent,
            BorderBrush = active ? PageAccent : Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"{name}: {count} session(s), {layout} layout (Ctrl+PgUp / Ctrl+PgDn to switch pages)",
            Child = row
        };
        tab.MouseLeftButtonUp += (_, _) => SwitchToPage(key);

        if (key != null && key != GroupFilter.Ungrouped)
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Rename page…" };
            rename.Click += (_, _) => PromptRenameGroup(key, name);
            var delete = new MenuItem { Header = "Delete page" };
            delete.Click += (_, _) =>
            {
                var r = MessageBox.Show(this,
                    $"Delete page '{name}'? Its sessions stay open and move to Other.",
                    "Delete page", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (r == MessageBoxResult.Yes) _vm.RemoveGroup(key);
            };
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            tab.ContextMenu = menu;
        }
        return tab;
    }

    private void SwitchToPage(string? key)
    {
        if (_vm.ActiveGroupId == key) return;
        _vm.ActiveGroupId = key;
        // Land on a session of that page so typing goes somewhere visible.
        var first = _vm.Sessions.FirstOrDefault(_vm.SessionMatchesActiveGroup);
        if (first != null && (_vm.ActiveSession == null || !_vm.SessionMatchesActiveGroup(_vm.ActiveSession)))
            _vm.ActiveSession = first;
        _vm.ActiveSession?.Bridge?.FocusTerminal();
    }

    /// <summary>Ctrl+PgDn / Ctrl+PgUp: next / previous page, wrapping.</summary>
    private void CyclePage(bool forward)
    {
        if (_vm.Settings.GroupDisplayMode != Models.GroupDisplayMode.FilterStrip) return;
        var keys = PageKeys().Select(p => p.key).ToList();
        if (keys.Count < 2) return;
        int i = keys.IndexOf(_vm.ActiveGroupId);
        int next = i < 0 ? 0 : (i + (forward ? 1 : -1) + keys.Count) % keys.Count;
        SwitchToPage(keys[next]);
    }

    private void PromptCreatePage()
    {
        string? name = Views.InputBoxDialog.Prompt(this, "New page", "Page name:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var g = _vm.CreateGroup(name.Trim());
        // The active session moves onto the new page, so it isn't empty.
        if (_vm.ActiveSession != null) _vm.AssignSessionsToGroup(new[] { _vm.ActiveSession.Id }, g.Id);
        SwitchToPage(g.Id);
    }

    private static string LayoutShortName(LayoutMode m) => m switch
    {
        LayoutMode.Single => "1",
        LayoutMode.TwoColumn => "2 cols",
        LayoutMode.ThreeColumn => "3 cols",
        LayoutMode.TwoByTwo => "2×2",
        LayoutMode.TwoRow => "2 rows",
        LayoutMode.FourColumn => "4 cols",
        LayoutMode.SixColumn => "6 cols",
        LayoutMode.SixByTwo => "6×2",
        LayoutMode.SixByThree => "6×3",
        LayoutMode.ThreeByThree => "3×3",
        _ => m.ToString()
    };
}
