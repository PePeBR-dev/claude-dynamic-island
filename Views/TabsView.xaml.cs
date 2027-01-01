using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ClaudeIsland.Views;

/// <summary>Uma aba na lista de ordenar.</summary>
public sealed class TabRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Key { get; }
    public string Name { get; }
    public string Glyph { get; }
    bool _held;
    public bool Held { get => _held; set { _held = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Held))); } }

    public TabRow(string key)
    {
        Key = key;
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
    TabRow? _held;

    public TabsView()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        Loaded += (_, _) => Fill();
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

    void Up_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) Move(r, _rows.IndexOf(r) - 1); }
    void Down_Click(object sender, RoutedEventArgs e) { if (RowOf(sender) is { } r) Move(r, _rows.IndexOf(r) + 1); }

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
        e.Handled = true;
    }

    void List_Move(object sender, MouseEventArgs e)
    {
        if (_held != null) Move(_held, (int)Math.Floor(e.GetPosition(List).Y / RowStep));
    }

    void List_Up(object sender, MouseButtonEventArgs e) => List.ReleaseMouseCapture();

    void List_Lost(object sender, MouseEventArgs e)
    {
        if (_held != null) _held.Held = false;
        _held = null;
    }
}
