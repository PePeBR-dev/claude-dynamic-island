using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

/// <summary>Aba do clima: hoje + 4 dias; ao clicar num dia, mostra hora a hora a temperatura e a chance de chuva.</summary>
public partial class WeatherView : UserControl, IIslandView
{
    public double PreferredHeight => 326;

    static readonly string[] DayShort = { "dom", "seg", "ter", "qua", "qui", "sex", "sáb" };
    static readonly CultureInfo PtBr = new("pt-BR");

    readonly DispatcherTimer _daily = new() { Interval = TimeSpan.FromMinutes(1) };
    DateTime _selected = DateTime.Today;
    bool _userPicked;
    bool _loading;

    public WeatherView()
    {
        InitializeComponent();

        Loaded += async (_, _) =>
        {
            Hub.Weather.ForecastUpdated += OnForecast;
            _daily.Tick += OnMinute;
            _daily.Start();
            Render();
            Fx.Stagger(DaysGrid, 45);
            Fx.Stagger(HoursGrid, 12);
            await EnsureAsync();
        };
        Unloaded += (_, _) =>
        {
            Hub.Weather.ForecastUpdated -= OnForecast;
            _daily.Tick -= OnMinute;
            _daily.Stop();
        };
    }

    async System.Threading.Tasks.Task EnsureAsync(bool force = false)
    {
        if (_loading) return;
        _loading = true;
        try
        {
            if (force) await Hub.Weather.RefreshAsync();
            else await Hub.Weather.EnsureFreshAsync();   // só busca se estiver velha ou se virou o dia
        }
        catch { }
        finally { _loading = false; Render(); }
    }

    // a cada minuto: se virou o dia (ou a previsão ficou velha), renova sozinha
    async void OnMinute(object? sender, EventArgs e) => await EnsureAsync();
    void OnForecast() => Render();
    async void Refresh_Click(object sender, RoutedEventArgs e) => await EnsureAsync(force: true);

    // ------------------------------------------------------------------
    void Render()
    {
        var days = Hub.Weather.Forecast;
        CityText.Text = string.IsNullOrEmpty(Hub.Weather.City) ? "Clima" : $"{Hub.Weather.City}  •  agora {Hub.Weather.Temp} {Hub.Weather.Description}";
        UpdatedText.Text = days.Count > 0 ? $"{Hub.Weather.Source}  •  atualizado {DateTime.Now:HH:mm}" : "";

        DaysGrid.Children.Clear();
        HoursGrid.Children.Clear();

        if (days.Count == 0)
        {
            DayTitle.Text = _loading ? "Carregando a previsão…" : "Sem previsão no momento (sem internet?). Clique em atualizar.";
            return;
        }

        // escolha: o dia que o usuário clicou, senão hoje; se esse dia sumiu da lista (virou o dia), volta para hoje
        if (!_userPicked || !days.Any(d => d.Date == _selected)) _selected = days[0].Date;

        foreach (var d in days) DaysGrid.Children.Add(MakeDayCard(d, d.Date == _selected));

        var sel = days.First(d => d.Date == _selected);
        string name = Label(sel.Date, long_: true);
        DayTitle.Text = $"{name}  •  {sel.Desc}  •  máx {sel.Max}° / mín {sel.Min}°  •  chuva até {sel.RainMax}%";

        int nowHour = DateTime.Now.Hour;
        bool isToday = sel.Date == DateTime.Today;
        foreach (var h in sel.Hours)
            HoursGrid.Children.Add(MakeHourCell(h, isToday && h.Hour < nowHour, isToday && h.Hour == nowHour));
    }

    static string Label(DateTime d, bool long_)
    {
        if (d == DateTime.Today) return "Hoje";
        if (d == DateTime.Today.AddDays(1)) return "Amanhã";
        return long_ ? PtBr.TextInfo.ToTitleCase(d.ToString("dddd, dd/MM", PtBr)) : DayShort[(int)d.DayOfWeek];
    }

    UIElement MakeDayCard(ForecastDay d, bool selected)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = d.Date == DateTime.Today ? "Hoje" : d.Date == DateTime.Today.AddDays(1) ? "Amanhã" : DayShort[(int)d.Date.DayOfWeek] + " " + d.Date.ToString("dd/MM"),
            FontSize = 11.5, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center
        });
        sp.Children.Add(new TextBlock { Text = d.Emoji, Foreground = Fx.WeatherTint(d.Emoji), FontSize = 24, Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = $"{d.Max}° / {d.Min}°", FontWeight = FontWeights.SemiBold, FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        sp.Children.Add(new TextBlock
        {
            Text = "💧 " + d.RainMax + "%", FontSize = 11, Foreground = B("#8FCBFF"),
            Opacity = d.RainMax >= 30 ? 1 : 0.6, HorizontalAlignment = HorizontalAlignment.Center
        });

        var card = new Border
        {
            Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(4, 7, 4, 7), Margin = new Thickness(3, 0, 3, 0),
            Background = B(selected ? "#38FFFFFF" : "#14FFFFFF"),
            BorderBrush = selected ? (Brush)Application.Current.FindResource("Accent") : Brushes.Transparent,
            BorderThickness = new Thickness(1.5), Cursor = Cursors.Hand, Tag = d.Date
        };
        card.MouseLeftButtonUp += (_, _) => { _selected = d.Date; _userPicked = true; Render(); Fx.Stagger(HoursGrid, 10); };
        card.MouseEnter += (_, _) => { if (d.Date != _selected) card.Background = B("#26FFFFFF"); };
        card.MouseLeave += (_, _) => { if (d.Date != _selected) card.Background = B("#14FFFFFF"); };
        return card;
    }

    UIElement MakeHourCell(ForecastHour h, bool past, bool current)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = h.Hour.ToString("00") + "h", FontSize = 10.5, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = h.Emoji, Foreground = Fx.WeatherTint(h.Emoji), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = h.Temp + "°", FontWeight = FontWeights.SemiBold, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = h.RainPct + "%", FontSize = 10.5, Foreground = B("#8FCBFF"),
            Opacity = h.RainPct >= 30 ? 1 : 0.55, HorizontalAlignment = HorizontalAlignment.Center
        });
        return new Border
        {
            Child = sp, CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 4, 0, 5), Margin = new Thickness(1.5),
            Background = B(current ? "#5CD97757" : "#0FFFFFFF"),
            Opacity = past ? 0.4 : 1,
            ToolTip = $"{h.Hour:00}h — {h.Temp}°, chuva {h.RainPct}%"
        };
    }

    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
}
