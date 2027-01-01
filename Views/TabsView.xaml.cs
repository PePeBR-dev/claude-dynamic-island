using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ClaudeIsland.Views;

/// <summary>Uma aba na lista de ordenar.</summary>
public sealed class TabRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Key { get; }
    public string Name { get; }
    public string Glyph { get; }
    /// <summary>Deslocamento na tela: segue o mouse enquanto arrasta e desliza ao trocar de lugar.</summary>
    public TranslateTransform Slide { get; } = new();
    bool _held;
    public bool Held { get => _held; set { _held = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Held))); } }

    bool _off;
    public bool Off { get => _off; set { _off = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Off))); } }

    public TabRow(string key)
    {
        Key = key;
        _off = Hub.Settings.HiddenTabs.Contains(key);
        (Name, Glyph) = key switch
        {
            "music" => ("Música", "\uE8D6"),
            "volume" => ("Volume e saída de som", "\uE767"),
            "agenda" => ("Relógio e agenda", "\uE787"),
            "weather" => ("Clima", "\uE753"),
            "claude" => ("Conversar com a IA", "\uE8BD"),
            "notifs" => ("Notificações", "\uE7E7"),
            "clips" => ("Copiados e pastas", "\uE77F"),
            "wifi" => ("Wi-Fi", "\uE701"),
            "wallpaper" => ("Wallpaper Engine", "\uE91B"),
            "stats" => ("Desempenho do PC", "\uE9D2"),
            "discord" => ("Discord", "\uE95B"),
            _ => (key, "\uE7C3")
        };
    }
}

/// <summary>Escolher a ordem das abas da ilha. A mudança aparece na hora, lá em cima.</summary>
public partial class TabsView : UserControl, IIslandView
{
    public double PreferredHeight => 340;

    const double RowStep = 38;                     // altura da linha + espaço
    readonly ObservableCollection<TabRow> _rows = new();
    readonly DispatcherTimer _drag = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
    TabRow? _held;
    double _grab;                                  // onde a linha foi segurada

    public TabsView()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        Loaded += (_, _) => Fill();
        Unloaded += (_, _) => EndDrag();
        _drag.Tick += (_, _) => Follow();
    }

    MainWindow? Island => Window.GetWindow(this) as MainWindow;

    void Fill()
    {
        _rows.Clear();
        foreach (var k in Island?.TabKeys() ?? Array.Empty<string>()) _rows.Add(new TabRow(k));
    }

    void Move(TabRow row, int to)
    {
        int from = _rows.IndexOf(row);
        to = Math.Clamp(to, 0, _rows.Count - 1);
        if (from < 0 || from == to) return;
        _rows.Move(from, to);
        Island?.SetTabOrder(_rows.Select(r => r.Key));
    }

    static TabRow? RowOf(object s) => (s as FrameworkElement)?.DataContext as TabRow;

    void Eye_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } r) return;
        if (Island?.SetTabHidden(r.Key, !r.Off) == true) r.Off = !r.Off;
        else Hint.Text = "Pelo menos uma aba precisa ficar à vista.";
    }

    void Reset_Click(object sender, RoutedEventArgs e)
    {
        Island?.SetTabOrder(Array.Empty<string>());
        Fill();
    }

    // ---------- arrastar ----------
    void Row_Down(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is not { } r || !List.CaptureMouse()) return;
        _held = r;
        r.Held = true;
        _grab = e.GetPosition(List).Y - _rows.IndexOf(r) * RowStep;
        _drag.Start();
        e.Handled = true;
    }

    void List_Move(object sender, MouseEventArgs e) => Follow();

    void Follow()
    {
        if (_held is not { } r) return;
        // perto da borda, a lista rola sozinha
        double y = Mouse.GetPosition(Scroller).Y, edge = 26;
        double push = y < edge ? y - edge : y > Scroller.ActualHeight - edge ? y - (Scroller.ActualHeight - edge) : 0;
        if (push != 0) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + Math.Clamp(push / 4, -7, 7));

        double top = Math.Clamp(Mouse.GetPosition(List).Y - _grab, 0, (_rows.Count - 1) * RowStep);
        int from = _rows.IndexOf(r), to = (int)Math.Round(top / RowStep);
        Move(r, to);
        // quem deu lugar desliza até a posição nova
        for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            if (_rows[i] != r) SlideFrom(_rows[i], to > from ? RowStep : -RowStep);
        r.Slide.BeginAnimation(TranslateTransform.YProperty, null);
        r.Slide.Y = top - to * RowStep;
    }

    static void SlideFrom(TabRow row, double y)
    {
        row.Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    void List_Up(object sender, MouseButtonEventArgs e) => List.ReleaseMouseCapture();
    void List_Lost(object sender, MouseEventArgs e) => EndDrag();

    void EndDrag()
    {
        _drag.Stop();
        if (_held is not { } r) return;
        _held = null;
        r.Held = false;
        SlideFrom(r, r.Slide.Y);                   // encaixa no lugar
        r.Slide.Y = 0;
    }
}
