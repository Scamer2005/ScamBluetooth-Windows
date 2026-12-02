using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ScamBluetooth.App.Controls;

public sealed partial class LevelMeterControl : UserControl
{
    private static readonly SolidColorBrush NormalBrush = new(Color.FromArgb(255, 59, 130, 246));   // #3B82F6 Electric Blue
    private static readonly SolidColorBrush HotBrush    = new(Color.FromArgb(255, 34, 197, 94));    // #22C55E Active Green
    private static readonly SolidColorBrush ClipBrush   = new(Color.FromArgb(255, 239, 68, 68));    // #EF4444 Clip Red

    private float _smoothedL;
    private float _smoothedR;

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(LevelMeterControl),
            new PropertyMetadata("PEGEL", (d, e) =>
            {
                if (d is LevelMeterControl control && control.TitleText is not null)
                {
                    control.TitleText.Text = e.NewValue?.ToString() ?? "PEGEL";
                }
            }));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public LevelMeterControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisualBars();
    }

    public void UpdatePeaks(float leftLinear, float rightLinear)
    {
        // Fast attack, smooth ballistics decay
        _smoothedL = leftLinear > _smoothedL ? leftLinear : _smoothedL * 0.78f;
        _smoothedR = rightLinear > _smoothedR ? rightLinear : _smoothedR * 0.78f;
        UpdateVisualBars();
    }

    private void UpdateVisualBars()
    {
        double trackWidth = Math.Max(0, ActualWidth - 26);
        double normL = LinearToNormalizedMeter(_smoothedL);
        double normR = LinearToNormalizedMeter(_smoothedR);

        LeftBar.Width = Math.Clamp(trackWidth * normL, 0, trackWidth);
        RightBar.Width = Math.Clamp(trackWidth * normR, 0, trackWidth);

        LeftBar.Background = PickBrush(_smoothedL);
        RightBar.Background = PickBrush(_smoothedR);

        float maxPeak = Math.Max(_smoothedL, _smoothedR);
        if (maxPeak < 0.0001f)
        {
            DbText.Text = "-∞ dBFS";
        }
        else
        {
            double db = 20.0 * Math.Log10(maxPeak);
            DbText.Text = $"{db:0.0} dBFS";
        }
    }

    private static double LinearToNormalizedMeter(float linear)
    {
        if (linear <= 0.0001f) return 0.0;
        double db = 20.0 * Math.Log10(linear);
        // Map [-60 dBFS .. 0 dBFS] -> [0.0 .. 1.0]
        return Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0);
    }

    private static SolidColorBrush PickBrush(float linear)
    {
        if (linear >= 0.98f) return ClipBrush;
        if (linear >= 0.50f) return HotBrush;
        return NormalBrush;
    }
}
