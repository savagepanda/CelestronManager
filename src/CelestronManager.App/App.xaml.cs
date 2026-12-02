using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CelestronManager.Core.Session;

namespace CelestronManager.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var settings = AppSettings.Load();
        settings.ReadOnly = e.Args.Contains("--screenshot");
        var window = new MainWindow(settings);
        MainWindow = window;
        ThemeManager.Apply(settings.NightMode);
        window.Show();

        // Developer aid: "--screenshot out.png [--tab N] [--select M42] [--sim | --sim-ascom] [--connection Kind] [--night] [--weather forecast.json] [--sky-time H] [--map-size VerySmall|Small|Large] [--map-pick] [--skyline]" renders the window to a PNG and exits.
        int shot = Array.IndexOf(e.Args, "--screenshot");
        if (shot >= 0 && shot + 1 < e.Args.Length)
            _ = TakeScreenshotAndExitAsync(window, e.Args[shot + 1], e.Args);
    }

    private static async Task TakeScreenshotAndExitAsync(MainWindow window, string path, string[] args)
    {
        int tabArg = Array.IndexOf(args, "--tab");
        if (tabArg >= 0 && int.TryParse(args[tabArg + 1], out int tab)) window.SelectTab(tab);
        if (args.Contains("--night")) window.ViewModel.NightMode = true;
        if (args.Contains("--sim")) await window.ViewModel.ConnectToSimulatorForDemoAsync();
        if (args.Contains("--sim-ascom")) await window.ViewModel.ConnectToAscomSimulatorForDemoAsync();
        // "--connection AscomDriver" shows that connection type in the connection drop-down (--tab 7).
        int connArg = Array.IndexOf(args, "--connection");
        if (connArg >= 0 && connArg + 1 < args.Length && Enum.TryParse<ConnectionKind>(args[connArg + 1], true, out var kind))
            window.ViewModel.SelectedConnection = window.ViewModel.ConnectionOptions.First(o => o.Kind == kind);
        if (args.Contains("--skyline")) window.ViewModel.LoadSkylineForDemo();
        // "--weather forecast.json" uses a saved Open-Meteo response; otherwise wait for the download.
        int wxArg = Array.IndexOf(args, "--weather");
        if (wxArg >= 0 && wxArg + 1 < args.Length) window.ViewModel.LoadWeatherForDemo(File.ReadAllText(args[wxArg + 1]));
        for (int i = 0; i < 100 && window.ViewModel.IsFetchingWeather; i++) await Task.Delay(100);
        int timeArg = Array.IndexOf(args, "--sky-time");
        if (timeArg >= 0 && timeArg + 1 < args.Length && double.TryParse(args[timeArg + 1], System.Globalization.CultureInfo.InvariantCulture, out double hours))
            window.SetSkyTimeOffset(hours);
        // "--select M42" selects an object and turns the Sky view to it (at the time shown).
        int selArg = Array.IndexOf(args, "--select");
        if (selArg >= 0 && selArg + 1 < args.Length && window.ViewModel.Catalog.Find(args[selArg + 1]) is { } selected)
            window.SelectAndLookForDemo(selected);
        int sizeArg = Array.IndexOf(args, "--map-size");
        if (sizeArg >= 0 && sizeArg + 1 < args.Length && Enum.TryParse<MiniMapSize>(args[sizeArg + 1], true, out var mapSize))
            window.SetMapSizeForDemo(mapSize);
        if (args.Contains("--map-pick"))
        {
            await Task.Delay(500); // let the Sky view lay out first, so the map knows how big it may grow
            window.ShowMapPickForDemo();
        }
        await Task.Delay(1500);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        var content = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(window);
        var bmp = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        await using (var f = File.Create(path)) encoder.Save(f);
        window.Close();
    }
}
