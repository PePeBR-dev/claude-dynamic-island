using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class AgendaView : UserControl, IIslandView
{
    public double PreferredHeight => 274;

    DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    DateTime _selected = DateTime.Today;
    List<CalEvent> _events = new();
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromSeconds(1) };

    public AgendaView()
    {
        InitializeComponent();
        WeatherPanel.DataContext = Hub.Weather;
        _t.Tick += (_, _) => TickClock();
        Loaded += async (_, _) =>
        {
            _t.Start();
            TickClock();
            BuildMonth();
            RenderEvents();
            await Hub.Agenda.EnsureConnectedAsync();
            await LoadEventsAsync();
        };
        Unloaded += (_, _) => _t.Stop();
    }

    void TickClock()
    {
        var now = DateTime.Now;
        BigClock.Text = now.ToString("HH:mm");
        BigDate.Text = now.ToString("dddd, d 'de' MMMM");
    }

    async System.Threading.Tasks.Task LoadEventsAsync()
    {
        if (Hub.Agenda.IsConnected)
            _events = await Hub.Agenda.GetEventsAsync(_month.AddDays(-7), _month.AddMonths(1).AddDays(7));
        else
            _events = new List<CalEvent>();
        BuildMonth();
        RenderEvents();
    }

    bool OnDay(CalEvent e, DateTime d) => e.AllDay ? (e.Start.Date <= d.Date && d.Date < e.End.Date) : e.Start.Date == d.Date;

    void BuildMonth()
    {
        MonthTitle.Text = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy"));
        DayGrid.Children.Clear();

        var start = _month.AddDays(-(int)_month.DayOfWeek); // semana começa no domingo
        var accent = (Brush)Application.Current.FindResource("Accent");

        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            bool inMonth = day.Month == _month.Month;
            bool today = day.Date == DateTime.Today;
            bool sel = day.Date == _selected.Date;
            bool has = _events.Any(ev => OnDay(ev, day));

            var cell = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var circle = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = today ? Fx.B("#C9643F") : Brushes.Transparent,
                BorderBrush = sel ? Brushes.White : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = day.Day.ToString(), FontSize = 12,
                    FontWeight = today ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = Brushes.White,
                    Opacity = inMonth ? 1 : 0.3,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            cell.Children.Add(circle);
            if (has)
                cell.Children.Add(new Ellipse
                {
                    Width = 4, Height = 4, Fill = accent,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
                });

            var captured = day;
            if (!today)
            {
                cell.MouseEnter += (_, _) => circle.Background = Fx.B("#24FFFFFF");
                cell.MouseLeave += (_, _) => circle.Background = Brushes.Transparent;
            }
            cell.MouseLeftButtonUp += (_, _) => { _selected = captured; BuildMonth(); RenderEvents(); Fx.Stagger(EventPanel, 40); };
            DayGrid.Children.Add(cell);
        }
    }

    void RenderEvents()
    {
        EventPanel.Children.Clear();
        AgendaTitle.Text = _selected.Date == DateTime.Today ? "Hoje" : _selected.ToString("dddd, d 'de' MMMM");
        ConnectBtn.Visibility = Visibility.Collapsed;
        AddEventBtn.Visibility = Hub.Agenda.IsConnected ? Visibility.Visible : Visibility.Collapsed;

        if (!Hub.Agenda.IsConnected)
        {
            AddLine(Hub.Agenda.HasCredentials ? "Google Agenda não conectado." : "Falta o credentials.json (veja o README).", 0.55);
            if (Hub.Agenda.HasCredentials) ConnectBtn.Visibility = Visibility.Visible;
            return;
        }

        var list = _events.Where(e => OnDay(e, _selected)).OrderBy(e => e.AllDay ? 0 : 1).ThenBy(e => e.Start).ToList();
        if (list.Count == 0) { AddLine("Sem compromissos", 0.55); return; }

        foreach (var ev in list)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = (Brush)Application.Current.FindResource("Accent"), Margin = new Thickness(0, 1, 9, 1) });
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = ev.Title, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = ev.Title });
            info.Children.Add(new TextBlock
            {
                Text = ev.AllDay ? "Dia todo" : ev.Start.ToString("HH:mm") + (ev.End > ev.Start ? " – " + ev.End.ToString("HH:mm") : ""),
                Opacity = 0.65, FontSize = 11
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            if (!string.IsNullOrEmpty(ev.Id))
            {
                var remove = new Button
                {
                    Style = (Style)Application.Current.FindResource("IconButton"), Content = ((char)0xE711).ToString(), FontSize = 10,
                    Width = 24, Height = 24, Opacity = 0.6, ToolTip = "Remover evento", VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(remove, 2);
                remove.Click += async (_, _) =>
                {
                    var answer = MessageBox.Show($"Remover o evento ‘{ev.Title}’ do Google Agenda?", "Remover evento",
                        MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer != MessageBoxResult.Yes) return;
                    if (await Hub.Agenda.DeleteEventAsync(ev.Id)) await LoadEventsAsync();
                    else MessageBox.Show(Hub.Agenda.Status, "Google Agenda", MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                row.Children.Add(remove);
            }
            EventPanel.Children.Add(new Border
            {
                Child = row, Background = Fx.B("#12FFFFFF"), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 6, 6, 6), Margin = new Thickness(0, 0, 4, 5)
            });
        }
    }

    void AddLine(string text, double opacity) =>
        EventPanel.Children.Add(new TextBlock { Text = text, Opacity = opacity, TextWrapping = TextWrapping.Wrap });

    async void Prev_Click(object sender, RoutedEventArgs e) { _month = _month.AddMonths(-1); BuildMonth(); await LoadEventsAsync(); }
    async void Next_Click(object sender, RoutedEventArgs e) { _month = _month.AddMonths(1); BuildMonth(); await LoadEventsAsync(); }

    async void AddEvent_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Title = "Novo evento", Width = 330, Height = 330, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ResizeMode = ResizeMode.NoResize, Background = new SolidColorBrush(Color.FromRgb(30, 30, 34)),
            Foreground = Brushes.White, WindowStyle = WindowStyle.ToolWindow
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Título", Margin = new Thickness(0, 0, 0, 4) });
        var title = new TextBox { Height = 28, Margin = new Thickness(0, 0, 0, 10), Text = "Novo evento" };
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock { Text = "Data" });
        var date = new DatePicker { SelectedDate = _selected.Date, Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(date);
        panel.Children.Add(new TextBlock { Text = "Início (HH:mm)" });
        var startTime = new TextBox { Text = "09:00", Height = 27, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(startTime);
        panel.Children.Add(new TextBlock { Text = "Fim (HH:mm)" });
        var endTime = new TextBox { Text = "10:00", Height = 27, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(endTime);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Adicionar", Padding = new Thickness(12, 5, 12, 5), IsDefault = true };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        save.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
        dialog.Content = panel;
        if (dialog.ShowDialog() != true) return;
        if (string.IsNullOrWhiteSpace(title.Text) || date.SelectedDate == null ||
            !TimeSpan.TryParse(startTime.Text, out var st) || !TimeSpan.TryParse(endTime.Text, out var et) ||
            st < TimeSpan.Zero || st >= TimeSpan.FromDays(1) || et < TimeSpan.Zero || et >= TimeSpan.FromDays(1))
        {
            MessageBox.Show("Confira o título, a data e os horários no formato HH:mm.", "Dados inválidos", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var start = date.SelectedDate.Value.Date + st;
        var end = date.SelectedDate.Value.Date + et;
        if (end <= start) end = end.AddDays(1);
        if (await Hub.Agenda.AddEventAsync(title.Text, start, end))
        {
            _selected = start.Date;
            await LoadEventsAsync();
        }
        else MessageBox.Show(Hub.Agenda.Status, "Google Agenda", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    async void Connect_Click(object sender, RoutedEventArgs e)
    {
        await Hub.Agenda.ConnectAsync(true);
        await LoadEventsAsync();
    }
}
