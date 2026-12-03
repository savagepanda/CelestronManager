using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenGoTo.App.Sky;
using OpenGoTo.App.ViewModels;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Session;

namespace OpenGoTo.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _minuteTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly AppSettings _settings;
    private bool _closing;

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        SetLeftPanelCollapsed(settings.LeftPanelCollapsed);
        // Fit smaller (laptop) screens.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        ViewModel = new MainViewModel(settings);
        DataContext = ViewModel;
        _minuteTimer.Tick += (_, _) => ViewModel.RefreshPositions();
        _minuteTimer.Start();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        PreviewMouseDown += OnPreviewMouseDownForFlyouts;
        Deactivated += (_, _) => CloseFlyouts();
    }

    public MainViewModel ViewModel { get; }

    /// <summary>
    /// Developer aid (--tab N), numbered as the tabs used to be: 0 search, 1 Tonight, 2 Sky view (no
    /// panel), 3 Weather, 4 Alignment, 5 Settings, 6 Log; and 7 the connection drop-down.
    /// </summary>
    public void SelectTab(int index)
    {
        if (!IsLoaded)
        {
            Loaded += (_, _) => SelectTab(index); // flyouts are placed under their buttons, so wait for layout
            return;
        }
        switch (index)
        {
            case 0: ShowFlyout(SearchFlyout); break;
            case 1: OpenPage(TonightPage); break;
            case 3: OpenPage(WeatherTab); break;
            case 4: OpenPage(AlignmentPage); break;
            case 5: OpenPage(SettingsPage); break;
            case 6: OpenPage(LogPage); break;
            case 7: ShowFlyout(ConnectionFlyout); break;
        }
    }

    // --- collapsible panels -------------------------------------------------------------------

    private void LeftPanelToggle_Click(object sender, RoutedEventArgs e)
    {
        SetLeftPanelCollapsed(!_settings.LeftPanelCollapsed);
        _settings.Save();
    }

    /// <summary>Hide the telescope panel so the Sky view gets the whole width, or show it again.</summary>
    private void SetLeftPanelCollapsed(bool collapsed)
    {
        _settings.LeftPanelCollapsed = collapsed;
        LeftPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LeftPanelColumn.Width = collapsed ? new GridLength(0) : new GridLength(300);
        LeftPanelToggle.Content = collapsed ? "" : ""; // chevron right / left
        LeftPanelToggle.ToolTip = collapsed ? "Show the telescope panel" : "Hide the telescope panel";
    }

    // --- right-hand panel (Tonight, Alignment, Weather, Settings, Log) -----------------------

    private double _drawerWidth = 720;

    private bool DrawerOpen => Drawer.Visibility == Visibility.Visible;

    /// <summary>Shows a page in the right-hand panel; showing the page that is already open closes the panel.</summary>
    private void OpenPage(TabItem page)
    {
        CloseFlyouts();
        if (DrawerOpen && Tabs.SelectedItem == page)
        {
            CloseDrawer();
            return;
        }
        Tabs.SelectedItem = page;
        if (!DrawerOpen)
        {
            Drawer.Visibility = Visibility.Visible;
            DrawerSplitter.Visibility = Visibility.Visible;
            DrawerColumn.MinWidth = 360;
            DrawerColumn.Width = new GridLength(_drawerWidth);
        }
        SyncPageToggles();
    }

    private void CloseDrawer()
    {
        if (!DrawerOpen) return;
        _drawerWidth = DrawerColumn.ActualWidth;
        Drawer.Visibility = Visibility.Collapsed;
        DrawerSplitter.Visibility = Visibility.Collapsed;
        DrawerColumn.MinWidth = 0;
        DrawerColumn.Width = new GridLength(0);
        SyncPageToggles();
    }

    private void SyncPageToggles()
    {
        TonightToggle.IsChecked = DrawerOpen && Tabs.SelectedItem == TonightPage;
        AlignmentToggle.IsChecked = DrawerOpen && Tabs.SelectedItem == AlignmentPage;
    }

    private void PageToggle_Click(object sender, RoutedEventArgs e) => OpenPage((TabItem)((FrameworkElement)sender).Tag);
    private void MenuPage_Click(object sender, RoutedEventArgs e) => OpenPage((TabItem)((FrameworkElement)sender).Tag);
    private void CloseDrawer_Click(object sender, RoutedEventArgs e) => CloseDrawer();

    /// <summary>Opens the online help at the article for the page that is open, in the default browser.</summary>
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        CloseFlyouts();
        object? page = DrawerOpen ? Tabs.SelectedItem : null;
        string article = page == TonightPage ? "tonight"
            : page == AlignmentPage ? "aligning"
            : page == WeatherTab ? "weather"
            : page == SettingsPage ? "settings"
            : page == LogPage ? "troubleshooting"
            : "getting-started";
        string night = DataContext is MainViewModel { NightMode: true } ? "?night=1" : "";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"{OpenGoTo.Core.Help.HelpSite.OnlineUrl}{night}#{article}") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show(this, $"Couldn't open a browser. The help is at {OpenGoTo.Core.Help.HelpSite.OnlineUrl}", "Help"); }
    }

    // --- flyouts: drop-downs under the header buttons, drawn inside the window --------------------

    private Border? _openFlyout;

    private Border[] Flyouts => [ConnectionFlyout, SearchFlyout, ViewFlyout, MenuFlyout];

    private void FlyoutToggle_Click(object sender, RoutedEventArgs e)
    {
        var flyout = Flyouts.Single(f => f.Tag == sender);
        if (_openFlyout == flyout) CloseFlyouts();
        else ShowFlyout(flyout);
    }

    /// <summary>
    /// Opens a flyout under its header button (its Tag): lined up with the button's left edge, or with
    /// its right edge for buttons on the right half of the window.
    /// </summary>
    private void ShowFlyout(Border flyout)
    {
        if (_openFlyout == flyout) return;
        CloseFlyouts();
        var anchor = (FrameworkElement)flyout.Tag;
        var at = anchor.TranslatePoint(new Point(0, 0), Root);
        double top = Math.Max(0, at.Y + anchor.ActualHeight + 4 - Root.RowDefinitions[0].ActualHeight);
        if (at.X + anchor.ActualWidth / 2 < Root.ActualWidth / 2)
        {
            flyout.HorizontalAlignment = HorizontalAlignment.Left;
            flyout.Margin = new Thickness(at.X, top, 0, 0);
        }
        else
        {
            flyout.HorizontalAlignment = HorizontalAlignment.Right;
            flyout.Margin = new Thickness(0, top, Math.Max(0, Root.ActualWidth - at.X - anchor.ActualWidth), 0);
        }
        flyout.Visibility = Visibility.Visible;
        _openFlyout = flyout;
        if (anchor is ToggleButton t) t.IsChecked = true;
    }

    private void CloseFlyouts()
    {
        foreach (var f in Flyouts)
        {
            f.Visibility = Visibility.Collapsed;
            if (f.Tag is ToggleButton t) t.IsChecked = false;
        }
        _openFlyout = null;
    }

    /// <summary>A click anywhere outside the open flyout (and its button) closes it.</summary>
    private void OnPreviewMouseDownForFlyouts(object sender, MouseButtonEventArgs e)
    {
        if (_openFlyout is not { } flyout || e.OriginalSource is not DependencyObject source) return;
        // A click in a drop-down list (a ComboBox in the flyout) comes from another window: keep it open.
        if (source is Visual v && PresentationSource.FromVisual(v)?.RootVisual != this) return;
        if (IsInside(source, flyout) || IsInside(source, (DependencyObject)flyout.Tag)) return;
        CloseFlyouts();
    }

    private static bool IsInside(DependencyObject? element, DependencyObject container)
    {
        while (element is not null)
        {
            if (element == container) return true;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    // --- search and picking objects ---------------------------------------------------------------

    private void SearchBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ShowFlyout(SearchFlyout);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBox.IsKeyboardFocusWithin) ShowFlyout(SearchFlyout);
    }

    /// <summary>Enter picks the first result; Down moves into the results.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel.SearchResults.FirstOrDefault() is { } first)
        {
            e.Handled = true;
            PickObject(first);
        }
        else if (e.Key == Key.Down && SearchGrid.Items.Count > 0)
        {
            e.Handled = true;
            if (SearchGrid.SelectedIndex < 0) SearchGrid.SelectedIndex = 0;
            SearchGrid.UpdateLayout();
            (SearchGrid.ItemContainerGenerator.ContainerFromIndex(SearchGrid.SelectedIndex) as DataGridRow)?
                .MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }

    private void SearchGrid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(SearchGrid, d) is DataGridRow { Item: ObjectRow row })
            PickObject(row);
    }

    private void SearchGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchGrid.SelectedItem is ObjectRow row)
        {
            e.Handled = true;
            PickObject(row);
        }
    }

    /// <summary>Selects a search result, turns the Sky view to it and closes the results.</summary>
    private void PickObject(ObjectRow row)
    {
        ViewModel.SelectedObject = row;
        LookAt(row.Object);
        CloseFlyouts();
        Keyboard.ClearFocus();
    }

    /// <summary>
    /// Picking an object in a list (search, Tonight, Alignment) turns the Sky view to it. Selections
    /// made elsewhere (a click in the sky, the phone) leave the view alone.
    /// </summary>
    private void ObjectGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: ObjectRow row } grid && (grid.IsKeyboardFocusWithin || grid.IsMouseOver))
            LookAt(row.Object);
    }

    private void LookAt(CelestialObject obj)
    {
        SkyFollow.IsChecked = false;
        Sky.LookAtObject(obj);
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedObject = null;

    // --- sky view ---------------------------------------------------------------------------

    private void Sky_ObjectClicked(object? sender, CelestialObject obj) => ViewModel.SelectObject(obj);

    /// <summary>"Set location" on the map: confirm, then make it the observing location.</summary>
    private void Map_LocationPicked(object? sender, MapLocationEventArgs e)
    {
        var site = ViewModel.Site;
        double moved = MiniMap.DistanceM(site.LatitudeDeg, site.LongitudeDeg, e.LatitudeDeg, e.LongitudeDeg);
        string message =
            $"Set your observing location to {e.LatitudeDeg:0.000000}, {e.LongitudeDeg:0.000000}?\n\n" +
            $"That is {MiniMap.FormatDistance(moved)} from the saved location. Elevation stays at {site.ElevationM:0} m (change it on the Settings tab)." +
            (ViewModel.IsConnected && moved > 1000
                ? "\n\nThe telescope is connected: after moving the location this far, sync on a star again so GoTo stays accurate."
                : "");
        if (MessageBox.Show(message, "Set location", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            ViewModel.SetLocation(e.LatitudeDeg, e.LongitudeDeg);
    }

    /// <summary>Right-click on the sky: slew to / align on the object under the cursor, or look there.</summary>
    private void Sky_ContextRequested(object? sender, SkyContextRequestedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Sky, Placement = PlacementMode.MousePoint };
        if (ThemeManager.IsNight) menu.Effect = new Effects.NightVisionEffect(); // popups sit outside the window's red filter

        if (e.Object is { } obj)
        {
            var hz = obj.GetHorizontal(DateTime.UtcNow, ViewModel.Site);
            bool connected = ViewModel.IsConnected;
            string? limit = ViewModel.GotoAltitudeProblem(hz.AltDeg);
            bool canSlew = connected && limit is null;
            bool canAlign = connected && hz.AltDeg > 0;

            menu.Items.Add(new MenuItem { Header = obj.DisplayName, FontWeight = FontWeights.SemiBold, IsEnabled = false });
            menu.Items.Add(new MenuItem
            {
                Header = $"{CelestialObject.KindLabel(obj.Kind)}   Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(hz.AzDeg)}",
                IsEnabled = false,
            });
            menu.Items.Add(new Separator());
            menu.Items.Add(Item($"Slew to {obj.Name}", canSlew,
                !connected ? "Connect to the telescope first"
                : limit is not null ? Capitalize(limit)
                : "Select this object and GoTo it",
                async () => await ViewModel.SlewToAsync(obj)));
            menu.Items.Add(Item($"Align on {obj.Name} (centred in the eyepiece)", canAlign,
                !connected ? "Connect to the telescope first"
                : !canAlign ? "Below the horizon"
                : "It is centred in the eyepiece now: sync the telescope's pointing on it",
                async () => await ViewModel.AlignOnAsync(obj)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Select", true, null, () => ViewModel.SelectObject(obj)));
            menu.Items.Add(Item("Look at it", true, null, () => LookAt(obj)));
        }
        else
        {
            var eq = e.Equatorial;
            var hz = Transforms.ToHorizontal(eq, ViewModel.Site, DateTime.UtcNow); // where that point is now
            bool connected = ViewModel.IsConnected;
            string? limit = ViewModel.GotoAltitudeProblem(hz.AltDeg);
            bool canSlew = connected && limit is null;

            menu.Items.Add(new MenuItem
            {
                Header = $"RA {AstroMath.FormatHours(eq.RaHours)}  Dec {AstroMath.FormatDegrees(eq.DecDeg)}   " +
                         $"Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(hz.AzDeg)}",
                IsEnabled = false,
            });
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Slew here", canSlew,
                !connected ? "Connect to the telescope first"
                : limit is not null ? Capitalize(limit)
                : "Point the telescope at this spot",
                async () => await ViewModel.SlewToPositionAsync(eq)));
            menu.Items.Add(Item("Look here", true, null, () => { SkyFollow.IsChecked = false; Sky.LookAt(e.SkyPosition); }));
        }
        menu.IsOpen = true;

        static string Capitalize(string s) => char.ToUpperInvariant(s[0]) + s[1..];

        static MenuItem Item(string header, bool enabled, string? tip, Action action)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, ToolTip = tip };
            if (tip is not null) ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => action();
            return item;
        }
    }

    private void SkyReset_Click(object sender, RoutedEventArgs e) => Sky.ResetCamera();
    private void SkyNow_Click(object sender, RoutedEventArgs e) => SkyTime.Value = 0;

    /// <summary>Developer aid for screenshots: the location marker moved about 100 m (use --map-size to pick the map size).</summary>
    public void ShowMapPickForDemo()
    {
        Map.ShowPendingLocation(ViewModel.Site.LatitudeDeg + 0.0005, ViewModel.Site.LongitudeDeg + 0.0009);
    }

    /// <summary>Developer aid for screenshots: show the map at a size.</summary>
    public void SetMapSizeForDemo(MiniMapSize size) => Map.MapSize = size;

    /// <summary>Developer aid for screenshots: select an object and look at it.</summary>
    public void SelectAndLookForDemo(CelestialObject obj)
    {
        ViewModel.SelectObject(obj);
        LookAt(obj);
    }

    /// <summary>Developer aid for screenshots: show the sky this many hours from now.</summary>
    public void SetSkyTimeOffset(double hours) => SkyTime.Value = hours;

    private static (MountAxis axis, int direction)? Direction(object? tag) => tag switch
    {
        "Up" or Key.Up => (MountAxis.Altitude, 1),
        "Down" or Key.Down => (MountAxis.Altitude, -1),
        "Left" or Key.Left => (MountAxis.Azimuth, -1),
        "Right" or Key.Right => (MountAxis.Azimuth, 1),
        _ => null,
    };

    private async void Pad_Down(object sender, MouseButtonEventArgs e)
    {
        if (Direction(((FrameworkElement)sender).Tag) is { } d)
            await ViewModel.StartMoveAsync(d.axis, d.direction);
    }

    private async void Pad_Up(object sender, MouseEventArgs e)
    {
        if (Direction(((FrameworkElement)sender).Tag) is { } d)
            await ViewModel.StopMoveAsync(d.axis);
    }

    /// <summary>Arrow keys slew unless the keyboard focus is in something that uses them itself.</summary>
    private static bool FocusUsesArrows() =>
        Keyboard.FocusedElement is TextBoxBase or DataGrid or DataGridCell or DataGridRow or ListBox or ListBoxItem
            or ComboBox or ComboBoxItem or Slider or TabItem;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            // Esc always stops the telescope; it also closes an open drop-down.
            e.Handled = true;
            CloseFlyouts();
            await ViewModel.AbortCommand.ExecuteAsync(null);
            return;
        }
        if (FocusUsesArrows() || Direction(e.Key) is not { } d) return;
        e.Handled = true;
        if (!e.IsRepeat) await ViewModel.StartMoveAsync(d.axis, d.direction);
    }

    private async void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (Direction(e.Key) is not { } d) return;
        await ViewModel.StopMoveAsync(d.axis); // always stop, even if focus moved meanwhile
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing) return;
        // Disconnect cleanly (stops the motors) before the window goes away.
        e.Cancel = true;
        _closing = true;
        _minuteTimer.Stop();
        await ViewModel.ShutdownAsync();
        // ShutdownAsync can finish synchronously (e.g. not connected), in which case we are still
        // inside this Closing event, where Close() is not allowed. Close once the event is over.
        await Dispatcher.InvokeAsync(Close, DispatcherPriority.Background);
    }
}
