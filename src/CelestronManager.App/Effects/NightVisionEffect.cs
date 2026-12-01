using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CelestronManager.App.Effects;

/// <summary>Renders an element in dim red only (see NightVision.fx).</summary>
public sealed class NightVisionEffect : ShaderEffect
{
    private static readonly PixelShader Shader = new()
    {
        UriSource = new Uri("pack://application:,,,/CelestronManager.App;component/Effects/NightVision.ps"),
    };

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(NightVisionEffect), 0);

    public static readonly DependencyProperty BrightnessProperty =
        DependencyProperty.Register(nameof(Brightness), typeof(double), typeof(NightVisionEffect),
            new UIPropertyMetadata(0.85, PixelShaderConstantCallback(0)));

    public NightVisionEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(BrightnessProperty);
    }

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    /// <summary>0..1 overall brightness of the red image.</summary>
    public double Brightness
    {
        get => (double)GetValue(BrightnessProperty);
        set => SetValue(BrightnessProperty, value);
    }
}
