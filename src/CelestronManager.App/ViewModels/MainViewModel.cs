using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using CelestronManager.Core.Session;

namespace CelestronManager.App.ViewModels;

/// <summary>
/// The window's view model: the headless <see cref="TelescopeSession"/> (which does all the work and
/// holds the state the window binds to) plus what only a WPF window needs: message boxes, the night
/// theme, the phone remote's QR code as an image and opening the browser.
/// </summary>
public sealed partial class MainViewModel : TelescopeSession
{
    public MainViewModel(AppSettings settings)
        : base(settings, new MessageBoxPrompt(), new DispatcherSynchronizationContext(Application.Current.Dispatcher))
    {
        PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(NightMode):
                    ThemeManager.Apply(NightMode);
                    break;
                case nameof(PhoneUrl):
                    PhoneQr = PhoneUrl.Length > 0 ? MakeQrCode(PhoneUrl) : null;
                    break;
            }
        };
        if (PhoneUrl.Length > 0) PhoneQr = MakeQrCode(PhoneUrl);
    }

    /// <summary>The phone remote's address as a QR code for the phone's camera.</summary>
    [ObservableProperty] private ImageSource? _phoneQr;

    [RelayCommand]
    private void OpenPhonePageHere()
    {
        if (PhoneLocalUrl.Length == 0) return;
        try
        {
            Process.Start(new ProcessStartInfo(PhoneLocalUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AddLog($"Could not open the browser: {ex.Message}", isError: true);
        }
    }

    private static BitmapImage MakeQrCode(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Asks with message boxes over the main window.</summary>
    private sealed class MessageBoxPrompt : IUserPrompt
    {
        public Task<bool> ConfirmAsync(string title, string message, PromptStyle style) =>
            Task.FromResult(MessageBox.Show(message, title, MessageBoxButton.YesNo, Icon(style), MessageBoxResult.No) == MessageBoxResult.Yes);

        public void Notify(string title, string message, PromptStyle style) =>
            MessageBox.Show(message, title, MessageBoxButton.OK, Icon(style));

        private static MessageBoxImage Icon(PromptStyle style) => style switch
        {
            PromptStyle.Warning => MessageBoxImage.Warning,
            PromptStyle.Question => MessageBoxImage.Question,
            _ => MessageBoxImage.Information,
        };
    }
}
