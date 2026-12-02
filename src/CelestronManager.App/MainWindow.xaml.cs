using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CelestronManager.App.Sky;
using CelestronManager.App.ViewModels;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;

namespace CelestronManager.App;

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
        SetTopBarCollapsed(settings.TopBarCollapsed);
        // Fit smaller (laptop) screens.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        ViewModel = new MainViewModel(settings);
        DataContext = ViewModel;
        _minuteTimer.Tick += (_, _) => ViewModel.RefreshPositions();
        _minuteTimer.Start();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    public MainViewModel ViewModel { get; }

    public void SelectTab(int index) => Tabs.SelectedIndex = index;

    /// <summary>
    /// The telescope and slew cards normally take their full height and the selected object card
    /// gets the rest. On a very small window, keep room for the selected object card (its title and
    /// the GoTo / Align buttons) and let the top cards scroll instead.
    /// </summary>
    private void LeftColumn_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        const double SelectedCardMinHeight = 170;
        LeftTopScroll.MaxHeight = Math.Max(120, e.NewSize.Height - SelectedCardMinHeight);
    }

    // --- collapsible panels -------------------------------------------------------------------

    private void LeftPanelToggle_Click(object sender, RoutedEventArgs e)
    {
        SetLeftPanelCollapsed(!_settings.LeftPanelCollapsed);
        _settings.Save();
    }

    private void TopBarToggle_Click(object sender, RoutedEventArgs e)
    {
        SetTopBarCollapsed(!_settings.TopBarCollapsed);
        _settings.Save();
    }

    /// <summary>Hide the left panel so the tabs (the Sky view) get the whole width, or show it again.</summary>
    private void SetLeftPanelCollapsed(bool collapsed)
    {
        _settings.LeftPanelCollapsed = collapsed;
        LeftPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LeftPanelColumn.Width = collapsed ? new GridLength(0) : new GridLength(340);
        LeftPanelToggle.Content = collapsed ? "" : ""; // chevron right / left
        LeftPanelToggle.ToolTip = collapsed ? "Show the telescope panel" : "Hide the telescope panel";
    }

    /// <summary>Fold the connection bar to one line (connection, clocks, night mode), or open it again.</summary>
    private void SetTopBarCollapsed(bool collapsed)
    {
        _settings.TopBarCollapsed = collapsed;
        TopBarFull.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        TopBarCompact.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        TopBar.Padding = collapsed ? new Thickness(14, 6, 14, 6) : new Thickness(14, 12, 14, 12);
        TopBarToggle.VerticalAlignment = collapsed ? VerticalAlignment.Center : VerticalAlignment.Top;
        TopBarToggle.Content = collapsed ? "" : ""; // chevron down / up
        TopBarToggle.ToolTip = collapsed ? "Show the connection settings" : "Fold the connection bar";
    }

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
            menu.Items.Add(Item("Look at it", true, null, () => { SkyFollow.IsChecked = false; Sky.LookAtObject(obj); }));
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
    private void SkyLookSelected_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtSelected(); }
    private void SkyLookTelescope_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtTelescope(); }
    private void SkyLookUp_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookUp(); }
    private void SkyHorizon_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtHorizon(); }
    private void SkyReset_Click(object sender, RoutedEventArgs e) => Sky.ResetCamera();
    private void SkyNow_Click(object sender, RoutedEventArgs e) => SkyTime.Value = 0;
    private void WeatherSummary_Click(object sender, MouseButtonEventArgs e) => Tabs.SelectedItem = WeatherTab;

    /// <summary>Developer aid for screenshots: the location marker moved about 100 m (use --map-size to pick the map size).</summary>
    public void ShowMapPickForDemo()
    {
        Map.ShowPendingLocation(ViewModel.Site.LatitudeDeg + 0.0005, ViewModel.Site.LongitudeDeg + 0.0009);
    }

    /// <summary>Developer aid for screenshots: show the map at a size.</summary>
    public void SetMapSizeForDemo(MiniMapSize size) => Map.MapSize = size;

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
            e.Handled = true;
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
