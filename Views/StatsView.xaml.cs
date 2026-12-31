using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class StatsView : UserControl, IIslandView
{
    public double PreferredHeight => 192;

    readonly List<double> _down = new(), _up = new();      // últimos valores, em Mbps

    public StatsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Fx.Stagger(Tiles, 40);
            Hub.Stats.Updated += OnUpdated;
            Hub.Stats.Start();
            if (Hub.Stats.Last != null) OnUpdated(Hub.Stats.Last);
        };
        Unloaded += (_, _) =>
        {
            Hub.Stats.Updated -= OnUpdated;
            Hub.Stats.Stop();
        };
    }

    void OnUpdated(StatsSnapshot s)
    {
        Meter(CpuBar, CpuVal, CpuSub, s.Cpu, s.CpuTemp is double t ? $"{t:0} °C" : "processador");
        Meter(RamBar, RamVal, RamSub, s.RamPercent, $"{s.RamUsedGb:0.0} de {s.RamTotalGb:0} GB");

        if (s.Gpu is double g)
            Meter(GpuBar, GpuVal, GpuSub, g, s.GpuTotalGb is double tot && tot > 0 ? $"{s.GpuUsedGb:0.0} de {tot:0.#} GB" : "placa de vídeo");
        else { Fx.Slide(GpuBar, 0); GpuVal.Text = "–"; GpuSub.Text = "indisponível"; }

        Meter(DiskBar, DiskVal, DiskSub, s.DiskPercent, $"{s.DiskUsedGb:0} de {s.DiskTotalGb:0} GB");

        DownVal.Text = Speed(s.DownMbps);
        UpVal.Text = Speed(s.UpMbps);
        Trace(_down, s.DownMbps, DownLine, DownArea);
        Trace(_up, s.UpMbps, UpLine, UpArea);
    }

    static string Speed(double mbps) => (mbps >= 10 ? mbps.ToString("0") : mbps.ToString("0.0")) + " Mbps";

    static void Meter(ProgressBar bar, TextBlock val, TextBlock sub, double pct, string detail)
    {
        bool high = pct >= 90;
        Fx.Slide(bar, pct);
        bar.Foreground = Fx.B(high ? "#FF5D5D" : "#D97757");
        val.Text = $"{pct:0}%";
        sub.Text = high ? "⚠ uso alto  ·  " + detail : detail;
    }

    /// <summary>Linha com os últimos valores da rede (a escala mínima é 1 Mbps, para o silêncio não virar montanha).</summary>
    static void Trace(List<double> h, double v, Path line, Path area)
    {
        h.Add(v);
        if (h.Count > 40) h.RemoveAt(0);
        double w = ((FrameworkElement)line.Parent).ActualWidth, height = 24;
        if (w < 10 || h.Count < 2) return;
        double max = Math.Max(1, h.Max());
        Point At(int i) => new(w - (h.Count - 1 - i) * w / 39, height - h.ElementAt(i) / max * (height - 3));

        var pts = Enumerable.Range(0, h.Count).Select(At).ToList();
        var l = new PathFigure { StartPoint = pts.First() };
        l.Segments.Add(new PolyLineSegment(pts.Skip(1), true));
        var lg = new PathGeometry(); lg.Figures.Add(l);
        line.Data = lg;

        var a = new PathFigure { StartPoint = new Point(pts.First().X, height), IsClosed = true };
        a.Segments.Add(new PolyLineSegment(pts.Append(new Point(w, height)), false));
        var ag = new PathGeometry(); ag.Figures.Add(a);
        area.Data = ag;
    }
}
