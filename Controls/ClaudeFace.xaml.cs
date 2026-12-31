using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClaudeIsland.Controls;

/// <summary>O ícone do Claude: parado em repouso; gira e pulsa enquanto ouve ou pensa.</summary>
public partial class ClaudeFace : UserControl
{
    public static readonly DependencyProperty IsThinkingProperty = DependencyProperty.Register(
        nameof(IsThinking), typeof(bool), typeof(ClaudeFace),
        new PropertyMetadata(false, (d, e) => ((ClaudeFace)d).OnThinkingChanged((bool)e.NewValue)));

    public bool IsThinking
    {
        get => (bool)GetValue(IsThinkingProperty);
        set => SetValue(IsThinkingProperty, value);
    }

    public ClaudeFace() => InitializeComponent();

    void OnThinkingChanged(bool thinking)
    {
        if (thinking)
        {
            LogoSpin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(3.2)) { RepeatBehavior = RepeatBehavior.Forever });
            Scale(new DoubleAnimation(1, 0.8, TimeSpan.FromMilliseconds(600))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
        }
        else
        {
            // termina a volta com suavidade em vez de parar de repente
            var stop = new DoubleAnimation(360, TimeSpan.FromMilliseconds(500)) { EasingFunction = new CubicEase(), FillBehavior = FillBehavior.Stop };
            LogoSpin.BeginAnimation(RotateTransform.AngleProperty, stop);
            Scale(new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)));
        }
    }

    void Scale(DoubleAnimation a)
    {
        LogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        LogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }
}