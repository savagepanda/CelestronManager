using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CelestronManager.App.ViewModels;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;

namespace CelestronManager.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _minuteTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool _closing;

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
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

    // --- sky view ---------------------------------------------------------------------------

    private void Sky_ObjectClicked(object? sender, CelestialObject obj) => ViewModel.SelectObject(obj);
    private void SkyLookSelected_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtSelected(); }
    private void SkyLookTelescope_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtTelescope(); }
    private void SkyLookUp_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookUp(); }
    private void SkyHorizon_Click(object sender, RoutedEventArgs e) { SkyFollow.IsChecked = false; Sky.LookAtHorizon(); }
    private void SkyReset_Click(object sender, RoutedEventArgs e) => Sky.ResetCamera();
    private void SkyNow_Click(object sender, RoutedEventArgs e) => SkyTime.Value = 0;
    private void WeatherSummary_Click(object sender, MouseButtonEventArgs e) => Tabs.SelectedItem = WeatherTab;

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
