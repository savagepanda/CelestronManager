using System.Windows;
using System.Windows.Media;

namespace CelestronManager.App;

/// <summary>
/// Switches between the normal dark theme and red "night vision" mode, which renders the whole
/// window in dim red so the screen does not spoil dark adaptation at the eyepiece.
/// </summary>
public static class ThemeManager
{
    private static readonly Dictionary<string, (Color Day, Color Night)> AppColors = new()
    {
        ["AppBackgroundBrush"] = (C("#0E1117"), C("#000000")),
        ["PanelBrush"] = (C("#161B24"), C("#0A0000")),
        ["PanelBorderBrush"] = (C("#262E3B"), C("#2A0000")),
        ["TextBrush"] = (C("#E2E8F0"), C("#C81E1E")),
        ["SubtleTextBrush"] = (C("#8D99AE"), C("#B01A1A")),
        ["AccentBrush"] = (C("#4C8DFF"), C("#9E1010")),
        ["AccentTextBrush"] = (C("#FFFFFF"), C("#000000")),
        ["GoodBrush"] = (C("#3FB97A"), C("#C81E1E")),
        ["WarnBrush"] = (C("#F0B44C"), C("#E02828")),
        ["ErrorBrush"] = (C("#FF6B6B"), C("#FF3030")),
        ["StopBrush"] = (C("#C0392B"), C("#7A0C0C")),
    };

    public static bool IsNight { get; private set; }

    public static void Apply(bool night)
    {
        IsNight = night;
        var res = Application.Current.Resources;
        foreach (var (key, colors) in AppColors)
            res[key] = Freeze(new SolidColorBrush(night ? colors.Night : colors.Day));
        // Fluent controls resolve their own brushes, so the window also gets a red-only pixel shader.
        foreach (Window w in Application.Current.Windows)
            if (w.Content is UIElement root) root.Effect = night ? new Effects.NightVisionEffect() : null;
    }

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
