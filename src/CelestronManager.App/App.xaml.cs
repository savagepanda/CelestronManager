using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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

        // Developer aid: "--screenshot out.png [--tab N] [--sim]" renders the window to a PNG and exits.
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
