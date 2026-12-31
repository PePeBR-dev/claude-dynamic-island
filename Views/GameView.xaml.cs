using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class GameView : UserControl, IIslandView
{
    public double PreferredHeight => 380;

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };
    bool _busy;

    public GameView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();      // com a ilha fechada não roda nada
    }

    static string Gb(long b) => (b / 1073741824.0).ToString("0.0") + " GB";
    static string Mb(long b) => b >= 1073741824 ? Gb(b) : (b / 1048576) + " MB";

    void Refresh()
    {
        var (total, avail) = Hub.Game.Memory();
        long used = total - avail;
        int pct = total > 0 ? (int)(used * 100 / total) : 0;
        RamText.Text = $"RAM: {Gb(used)} em uso de {Gb(total)}  ({pct}%)";
        RamBar.Value = pct;
        SelfText.Text = "esta ilha: " + Mb(Hub.Game.SelfBytes());
        ModeText.Text = Hub.Game.IsOn ? "● ligado — Windows em alto desempenho" : "○ desligado";
        ModeBtn.Content = Hub.Game.IsOn ? "⏹ Desligar" : "🎮 Ligar";

        ProcList.Children.Clear();
        var (byRam, byCpu, totalCpu) = Hub.Game.Snapshot();
        CpuText.Text = $"CPU: {totalCpu:0}%";
        CpuBar.Value = totalCpu;
        CpuTop.Text = byCpu.Count == 0 ? "" : "Mais usam CPU: " + string.Join("  ·  ", byCpu.ConvertAll(c => $"{c.Name} {c.Cpu:0}%"));

        foreach (var p in byRam)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });

            string label = p.Name + (p.Count > 1 ? $" ×{p.Count}" : "") + (p.IsSelf ? "  (esta ilha)" : "") + (p.Cpu >= 1 ? $"   · {p.Cpu:0}% CPU" : "");
            row.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

            var mem = new TextBlock { Text = Mb(p.Bytes), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), TextAlignment = TextAlignment.Right };
            Grid.SetColumn(mem, 1);
            row.Children.Add(mem);

            if (!p.IsProtected && !p.IsSelf)
            {
                var close = new Button { Style = (Style)FindResource("PillButton"), Content = "Fechar", Tag = p.Name, FontSize = 11 };
                close.Click += Close_Click;
                Grid.SetColumn(close, 2);
                row.Children.Add(close);
            }
            ProcList.Children.Add(row);
        }
    }

    async void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; ModeBtn.IsEnabled = false;
        try
        {
            if (Hub.Game.IsOn)
            {
                await Hub.Game.DisableAsync();
                StatusText.Text = "Modo Jogo desligado. Plano de energia anterior restaurado.";
            }
            else
            {
                StatusText.Text = "Ligando…";
                var (ok, msg) = await Hub.Game.EnableAsync();
                if (!ok) { StatusText.Text = "✗ " + msg; return; }
                int boosted = Hub.Game.BoostGame();
                StatusText.Text = "🎮 Ligado: Windows em alto desempenho. " +
                    (boosted > 0 ? "Minecraft com prioridade acima do normal." : "Abra o Minecraft: ele ganha prioridade sozinho em até 10 s.") +
                    "\nDica: clique em 🧹 Liberar RAM antes de abrir o jogo.";
            }
        }
        finally { _busy = false; ModeBtn.IsEnabled = true; Refresh(); }
    }

    async void Free_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; FreeBtn.IsEnabled = false;
        StatusText.Text = "Liberando memória…";
        try
        {
            long mb = await Hub.Game.FreeRamAsync();
            StatusText.Text = mb > 50
                ? $"🧹 {mb} MB devolvidos ao Windows. (Os programas pegam de volta só o que usam.)"
                : "🧹 Pronto. Quase nada parado para liberar agora — o uso é de programas ativos. Feche os maiores da lista se não precisa deles.";
        }
        finally { _busy = false; FreeBtn.IsEnabled = true; Refresh(); }
    }

    void Close_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        var ans = MessageBox.Show(Window.GetWindow(this),
            $"Fechar todos os processos de \"{name}\"?\nO que não estiver salvo será perdido.",
            "Claude Island", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ans != MessageBoxResult.Yes) return;
        int n = Hub.Game.Kill(name);
        StatusText.Text = n > 0 ? $"✓ {name} fechado." : $"Não consegui fechar {name} (talvez precise de administrador).";
        Refresh();
    }
}
