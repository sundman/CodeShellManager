using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CodeShellManager.Models;
using CodeShellManager.Services;
using Color       = System.Windows.Media.Color;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem    = System.Windows.Controls.MenuItem;

namespace CodeShellManager;

/// <summary>
/// The sidebar's "Recent files" section: the newest files in the folders set in Settings,
/// kept current by <see cref="RecentFilesWatcher"/>. Rules (what is listed, what a click may
/// open, path forms) are in <see cref="RecentFiles"/>; see "Recent files" in CLAUDE.md.
/// </summary>
public partial class MainWindow
{
    private RecentFilesWatcher? _recentFilesWatcher;
    private IReadOnlyList<RecentFile> _recentFiles = [];
    private System.Windows.Threading.DispatcherTimer? _recentFilesAgeTimer;
    private bool _recentFilesClosedHooked;

    /// <summary>
    /// (Re)starts the watcher from the current settings: on load and when Settings changed
    /// the folders. The scan itself runs on the thread pool; rows are rendered here.
    /// </summary>
    private void RestartRecentFiles()
    {
        _recentFilesWatcher?.Dispose();
        _recentFilesWatcher = null;
        _recentFiles = [];

        if (!_recentFilesClosedHooked)
        {
            _recentFilesClosedHooked = true;
            Closed += (_, _) => { _recentFilesWatcher?.Dispose(); _recentFilesAgeTimer?.Stop(); };
            // "5m" must become "6m" without a file event. Once a minute, a re-render of ≤50 rows.
            _recentFilesAgeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _recentFilesAgeTimer.Tick += (_, _) => { if (!_vm.Settings.RecentFilesCollapsed) RenderRecentFiles(); };
            _recentFilesAgeTimer.Start();
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = _vm.Settings.RecentFilesFolders
            .Select(f => RecentFiles.ResolveFolder(f, profile))
            .Where(f => f != null)
            .Select(f => f!)
            .ToList();

        if (roots.Count > 0)
        {
            var watcher = new RecentFilesWatcher(roots, _vm.Settings.RecentFilesIncludeSubfolders,
                Math.Clamp(_vm.Settings.RecentFilesCount, 1, 50));
            watcher.Updated += list => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_recentFilesWatcher, watcher)) return;   // superseded
                _recentFiles = list;
                RenderRecentFiles();
            });
            _recentFilesWatcher = watcher;
            watcher.Start();
        }
        RenderRecentFiles();
    }

    private void RenderRecentFiles()
    {
        bool collapsed = _vm.Settings.RecentFilesCollapsed;
        RecentFilesHeaderText.Text = (collapsed ? "▸" : "▾") + " RECENT FILES";
        RecentFilesList.Children.Clear();
        RecentFilesList.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (collapsed) return;

        if (_vm.Settings.RecentFilesFolders.Count == 0)
        {
            RecentFilesList.Children.Add(Hint("Choose the folders your agents save files in — ⚙",
                clickable: true));
            return;
        }
        if (_recentFiles.Count == 0)
        {
            RecentFilesList.Children.Add(Hint(_recentFilesWatcher == null
                ? "None of the folders in Settings could be resolved."
                : "No files yet.", clickable: false));
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var f in _recentFiles) RecentFilesList.Children.Add(BuildRecentFileRow(f, now));
    }

    private UIElement Hint(string text, bool clickable)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6c, 0x70, 0x86)),
            FontSize = 10.5,
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 2, 6, 2),
        };
        if (clickable)
        {
            tb.Cursor = System.Windows.Input.Cursors.Hand;
            tb.MouseLeftButtonUp += (_, _) => SettingsButton_Click(this, new RoutedEventArgs());
        }
        return tb;
    }

    private UIElement BuildRecentFileRow(RecentFile f, DateTime nowUtc)
    {
        bool openable = RecentFiles.CanOpenDirectly(f.Path);
        var muted = new SolidColorBrush(Color.FromRgb(0x6c, 0x70, 0x86));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock { Text = RecentFiles.Icon(f.Path), FontSize = 11, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = f.Name,
            Foreground = new SolidColorBrush(Color.FromRgb(0xcd, 0xd6, 0xf4)),
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var meta = new TextBlock
        {
            Text = string.IsNullOrEmpty(f.Category) ? RecentSessions.Ago(f.ModifiedUtc, nowUtc)
                                                    : $"{f.Category} · {RecentSessions.Ago(f.ModifiedUtc, nowUtc)}",
            Foreground = muted,
            FontSize = 10,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 📁 — show in folder. Fades in on hover, like the session rows' action icons.
        var folderBtn = new TextBlock
        {
            Text = "📁",
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
            Opacity = 0,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Show in folder",
            VerticalAlignment = VerticalAlignment.Center,
        };
        folderBtn.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await ShowRecentFileInFolderAsync(f); };

        Grid.SetColumn(icon, 0); Grid.SetColumn(name, 1); Grid.SetColumn(meta, 2); Grid.SetColumn(folderBtn, 3);
        grid.Children.Add(icon); grid.Children.Add(name); grid.Children.Add(meta); grid.Children.Add(folderBtn);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(6, 3, 6, 3),
            CornerRadius = new CornerRadius(4),
            Background = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"{f.Path}\n{RecentFiles.Size(f.Size)} · saved {f.ModifiedUtc.ToLocalTime():g}\n\n" +
                      (openable ? "Click to open · 📁 to show in folder · right-click for more"
                                : "Click to show in folder. Not opened directly: this file type can run code."),
        };
        row.MouseEnter += (_, _) => { row.Background = new SolidColorBrush(Color.FromRgb(0x31, 0x32, 0x44)); folderBtn.Opacity = 1; };
        row.MouseLeave += (_, _) => { row.Background = System.Windows.Media.Brushes.Transparent; folderBtn.Opacity = 0; };
        row.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.Handled) return;
            if (openable) await OpenRecentFileAsync(f);
            else await ShowRecentFileInFolderAsync(f);
        };
        row.ContextMenu = BuildRecentFileMenu(f, openable);
        row.ContextMenuOpening += (_, _) => row.ContextMenu = BuildRecentFileMenu(f, openable);
        return row;
    }

    private ContextMenu BuildRecentFileMenu(RecentFile f, bool openable)
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Open", IsEnabled = openable };
        if (!openable) open.ToolTip = "This file type can run code, so it is not opened from here.";
        open.Click += async (_, _) => await OpenRecentFileAsync(f);
        menu.Items.Add(open);

        var show = new MenuItem { Header = "Show in folder" };
        show.Click += async (_, _) => await ShowRecentFileInFolderAsync(f);
        menu.Items.Add(show);

        menu.Items.Add(new Separator());

        var copy = new MenuItem { Header = "Copy path" };
        copy.Click += (_, _) => { try { System.Windows.Clipboard.SetText(f.Path); } catch { } };
        menu.Items.Add(copy);

        var active = _vm.ActiveSession;
        var paste = new MenuItem
        {
            Header = active == null ? "Paste path into active session" : $"Paste path into {active.DisplayName}",
            IsEnabled = active?.Bridge != null,
        };
        paste.Click += (_, _) =>
        {
            if (_vm.ActiveSession is not { Bridge: { } bridge } vm) return;
            string text = RecentFiles.PathForSession(f.Path, vm.Session.Kind == SessionKind.Wsl, vm.Session.WslDistro);
            // Paste, not type: the path is not text the app wrote ("SendToTerminal types;
            // PasteToTerminal pastes"). It has no newline, so nothing is submitted either way.
            bridge.PasteToTerminal(text);
            vm.Bridge?.FocusTerminal();
        };
        menu.Items.Add(paste);
        return menu;
    }

    private async System.Threading.Tasks.Task OpenRecentFileAsync(RecentFile f)
    {
        if (!await FileOpener.OpenAsync(f.Path))
            ToastHelper.Show("Could not open file", $"{f.Name} — it may have been moved or deleted.");
    }

    private async System.Threading.Tasks.Task ShowRecentFileInFolderAsync(RecentFile f)
    {
        if (!await FileOpener.ShowInFolderAsync(f.Path))
            ToastHelper.Show("Could not show file", $"{f.Name} — its folder is no longer there.");
    }

    private void RecentFilesHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestor<System.Windows.Controls.Button>(d) != null) return;
        _vm.Settings.RecentFilesCollapsed = !_vm.Settings.RecentFilesCollapsed;
        RenderRecentFiles();
        _ = _vm.SaveStateAsync();
    }

    private void RecentFilesSettings_Click(object sender, RoutedEventArgs e) => SettingsButton_Click(sender, e);

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur != null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }
}
