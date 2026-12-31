using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class NotificationsView : UserControl, IIslandView
{
    public double PreferredHeight => 330;

    readonly NotificationService _svc = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    DateTime _seen = DateTime.MinValue;
    bool _busy;

    public NotificationsView()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) =>
        {
            // só relê quando o banco do Windows mudou
            if (_svc.LastChange() != _seen) await LoadAsync();
        };
        Loaded += async (_, _) => { await LoadAsync(); Fx.Stagger(List, 35); _timer.Start(); };
        Unloaded += (_, _) => { _timer.Stop(); AskClear(null); };     // com a ilha fechada não roda nada
        _askTimer.Tick += (_, _) => AskClear(null);
    }

    async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (!_svc.Available)
            {
                Render(new List<NotifItem>(), "Não encontrei o banco de notificações do Windows neste PC.");
                return;
            }
            _seen = _svc.LastChange();
            var items = await Task.Run(() => _svc.Read());
            Render(items, "Nenhuma notificação no momento.\nSe você esperava ver alguma, confira em Ajustes do Windows → Sistema → Notificações se elas estão ligadas.");
        }
        finally { _busy = false; }
    }

    void Render(List<NotifItem> items, string emptyMsg)
    {
        List.Children.Clear();
        ClearBtn.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = items.Count == 0 ? "" : items.Count == 1 ? "1 na central" : items.Count + " na central";
        EmptyText.Text = emptyMsg;
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var n in items)
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock
            {
                Text = n.App, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis
            });
            var time = new TextBlock { Text = When(n.Time), FontSize = 10.5, Opacity = 0.5, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(time, 1);
            head.Children.Add(time);

            var stack = new StackPanel();
            stack.Children.Add(head);
            if (n.Title.Length > 0)
                stack.Children.Add(new TextBlock { Text = n.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            if (n.Body.Length > 0)
                stack.Children.Add(new TextBlock
                {
                    Text = n.Body, Opacity = 0.8, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 50, Margin = new Thickness(0, 1, 0, 0)
                });

            // selo com a inicial do app
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Background = Fx.B("#40D97757"),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 11, 0),
                Child = new TextBlock
                {
                    Text = n.App.Length > 0 ? n.App.Substring(0, 1).ToUpper() : "•", FontWeight = FontWeights.SemiBold, FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            });
            Grid.SetColumn(stack, 1);
            row.Children.Add(stack);

            var card = new Border
            {
                Background = Fx.B("#12FFFFFF"), CornerRadius = new CornerRadius(13),
                Padding = new Thickness(11, 9, 12, 10), Margin = new Thickness(0, 0, 0, 6), Child = row,
                Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Abrir em " + n.App
            };
            card.MouseLeftButtonUp += async (_, _) =>
            {
                if (!card.IsEnabled) return;
                card.IsEnabled = false;                   // evita abrir duas vezes
                card.Opacity = 0.55;
                CountText.Text = "Abrindo " + n.App + "…";
                string error = await NotificationOpener.OpenAsync(n);
                card.IsEnabled = true;
                card.Opacity = 1;
                CountText.Text = error.Length > 0 ? error : items.Count == 1 ? "1 na central" : items.Count + " na central";
            };
            card.MouseEnter += (_, _) => card.Background = Fx.B("#1FFFFFFF");
            card.MouseLeave += (_, _) => card.Background = Fx.B("#12FFFFFF");
            List.Children.Add(card);
        }
    }

    static string When(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "agora";
        if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min";
        if (t.Date == DateTime.Today) return t.ToString("HH:mm");
        if (t.Date == DateTime.Today.AddDays(-1)) return "ontem " + t.ToString("HH:mm");
        return t.ToString("dd/MM HH:mm");
    }

    // ---------------- Limpar tudo ----------------
    readonly DispatcherTimer _askTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    HashSet<long>? _asked;      // o que estava na lista quando a pergunta apareceu

    void AskClear(List<NotifItem>? items)
    {
        _askTimer.Stop();
        _asked = items?.Select(i => i.Id).ToHashSet();
        ClearBtn.Content = items == null ? "Limpar tudo" : items.Count == 1 ? "Apagar 1 notificação?" : $"Apagar as {items.Count}?";
        if (items == null) ClearBtn.ClearValue(BackgroundProperty); else { ClearBtn.Background = Fx.B("#C23B3B"); _askTimer.Start(); }
    }

    async void Clear_Click(object sender, RoutedEventArgs e)
    {
        ClearBtn.IsEnabled = false;
        try
        {
            var items = await Task.Run(() => _svc.Read(500));
            if (items.Count == 0) { AskClear(null); await LoadAsync(); return; }

            // primeiro clique pergunta; se chegou algo novo depois da pergunta, mostra e pergunta de novo
            if (_asked == null || items.Any(i => !_asked.Contains(i.Id)))
            {
                bool news = _asked != null;
                if (news) await LoadAsync();
                AskClear(items);
                return;
            }

            AskClear(null);
            var failed = await Task.Run(() => NotificationService.Clear(items));
            await Task.Delay(700);                    // o Windows leva um instante para gravar
            await LoadAsync();
            if (failed.Count > 0) CountText.Text = "O Windows não deixou limpar: " + string.Join(", ", failed);
        }
        catch (Exception ex) { CountText.Text = "Não consegui limpar: " + ex.Message; }
        finally { ClearBtn.IsEnabled = true; }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }); } catch { }
    }
}
