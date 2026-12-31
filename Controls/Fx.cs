using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace ClaudeIsland.Controls;

/// <summary>Animações e cores usadas em todas as telas. Tudo é curto e para sozinho: não gasta processador parado.</summary>
public static class Fx
{
    /// <summary>Segue a opção do Windows "Mostrar animações".</summary>
    public static bool On => SystemParameters.ClientAreaAnimation;

    // ícone extra para os botões em bloco (estilo TileButton)
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Fx), new PropertyMetadata(""));
    public static string GetGlyph(DependencyObject o) => (string)o.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject o, string v) => o.SetValue(GlyphProperty, v);

    /// <summary>Entra deslizando de (dx, dy) até o lugar, aparecendo aos poucos.</summary>
    public static void Enter(UIElement e, double dx, double dy, int delay = 0, int ms = 300)
    {
        if (!On) return;
        var move = new TranslateTransform();
        e.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var begin = TimeSpan.FromMilliseconds(delay);
        DoubleAnimation Make(double from, double to) => new(from, to, TimeSpan.FromMilliseconds(ms))
        { BeginTime = begin, EasingFunction = ease, FillBehavior = FillBehavior.Stop };

        // fica invisível até a vez dele; o valor original de opacidade não é tocado
        double final = (double)e.GetAnimationBaseValue(UIElement.OpacityProperty);
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(begin)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(final, KeyTime.FromTimeSpan(begin + TimeSpan.FromMilliseconds(ms)), ease));
        e.BeginAnimation(UIElement.OpacityProperty, fade);
        if (dx != 0) { move.X = 0; move.BeginAnimation(TranslateTransform.XProperty, Make(dx, 0)); }
        if (dy != 0) { move.Y = 0; move.BeginAnimation(TranslateTransform.YProperty, Make(dy, 0)); }
    }

    /// <summary>Os itens do painel entram um depois do outro.</summary>
    public static void Stagger(Panel panel, int step = 30, double dy = 10)
    {
        for (int i = 0; i < panel.Children.Count && i < 24; i++) Enter(panel.Children[i], 0, dy, i * step + 1, 260);
    }

    public static void ScaleTo(ScaleTransform s, double to, int ms = 320)
    {
        if (!On) { s.ScaleX = s.ScaleY = to; return; }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>A barra desliza até o novo valor em vez de pular.</summary>
    public static void Slide(RangeBase bar, double value)
    {
        if (!On) { bar.Value = value; return; }
        bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(450))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    public static Brush B(string hex)
    {
        var b = (Brush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    static readonly Brush Sun = B("#FFC94D"), Moon = B("#C9CCFF"), Rain = B("#7DBBFF"), Storm = B("#B9A5FF"), Cloud = B("#D5DCE6"), Snow = B("#E4F4FF");

    /// <summary>O WPF desenha emoji em uma cor só; aqui cada tempo ganha a sua.</summary>
    public static Brush WeatherTint(string? emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return Brushes.White;
        if (emoji.Contains("⛈") || emoji.Contains("🌩") || emoji.Contains("⚡")) return Storm;
        if (emoji.Contains("🌧") || emoji.Contains("🌦") || emoji.Contains("☔") || emoji.Contains("💧")) return Rain;
        if (emoji.Contains("❄") || emoji.Contains("🌨")) return Snow;
        if (emoji.Contains("☀") || emoji.Contains("🌤") || emoji.Contains("🌞") || emoji.Contains("⛅")) return Sun;
        if (emoji.Contains("🌙") || emoji.Contains("🌛") || emoji.Contains("🌜") || emoji.Contains("🌕")) return Moon;
        return Cloud;
    }

    /// <summary>A cor mais viva da capa do álbum (ou o laranja do Claude se a capa for cinza).</summary>
    public static Color MainColor(ImageSource? art)
    {
        var fallback = Color.FromRgb(0xD9, 0x77, 0x57);
        if (art is not BitmapSource src || src.PixelWidth < 1 || src.PixelHeight < 1) return fallback;
        try
        {
            var small = new TransformedBitmap(src, new ScaleTransform(16.0 / src.PixelWidth, 16.0 / src.PixelHeight));
            var bmp = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            var px = new byte[w * h * 4];
            bmp.CopyPixels(px, w * 4, 0);
            double r = 0, g = 0, b = 0, sum = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                int max = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])), min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                double weight = max == 0 ? 0 : (max - min) / (double)max * max / 255.0;
                weight *= weight;
                b += px[i] * weight; g += px[i + 1] * weight; r += px[i + 2] * weight; sum += weight;
            }
            if (sum < 1) return fallback;
            r /= sum; g /= sum; b /= sum;
            double k = 215 / Math.Max(1, Math.Max(r, Math.Max(g, b)));       // sempre claro o bastante para o fundo preto
            return Color.FromRgb((byte)Math.Min(255, r * k), (byte)Math.Min(255, g * k), (byte)Math.Min(255, b * k));
        }
        catch { return fallback; }
    }
}

public sealed class WeatherTintConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => Fx.WeatherTint(value as string);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}