using System;
using System.ComponentModel;
using System.Linq;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeIsland.Views;

public partial class MusicView : UserControl, IIslandView
{
    public double PreferredHeight => Hub.Settings.ShowLyrics || PlaylistPanel.Visibility == Visibility.Visible ? 332 : 200;

    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(500) };
    bool _scrubbing;

    public MusicView()
    {
        InitializeComponent();
        DataContext = Hub.Media;
        VolPanel.DataContext = Hub.Audio;
        PlaylistPanel.Closed += () => ShowPicker(false);

        _t.Tick += (_, _) => UpdateTimeline();
        _ly.Tick += (_, _) => TickLyrics();

        Loaded += (_, _) =>
        {
            Hub.Media.PropertyChanged -= OnMediaChanged;
            Hub.Media.PropertyChanged += OnMediaChanged;
            _shownTitle = Hub.Media.Title;
            _t.Start(); UpdateTimeline(); UpdateButtons(); UpdateArt(false); ApplyLyrics();
        };
        Unloaded += (_, _) =>
        {
            Hub.Media.PropertyChanged -= OnMediaChanged;   // a tela é solta ao recolher: não pode ficar presa ao serviço
            _t.Stop(); _ly.Stop(); PlaylistPanel.Visibility = Visibility.Collapsed;
        };

        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _scrubbing = true));
        Seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(async (_, _) =>
        {
            _scrubbing = false;
            await Hub.Media.SeekAsync(Seek.Value);
        }));
    }

    void OnMediaChanged(object? s, PropertyChangedEventArgs e)
    {
        UpdateButtons();
        if (e.PropertyName == nameof(MediaService.Art)) UpdateArt(true);
        else if (e.PropertyName == nameof(MediaService.Title) && Hub.Media.Title != _shownTitle)
        {
            _shownTitle = Hub.Media.Title;
            Fx.Enter(TrackText, 14, 0);
            if (PlaylistPanel.Visibility == Visibility.Visible) _ = PlaylistPanel.TrackChangedAsync();
        }
    }

    const char PlayGlyph = (char)0xE768, PauseGlyph = (char)0xE769;
    string _shownTitle = "";
    bool? _shownPlaying;

    void UpdateButtons()
    {
        bool playing = Hub.Media.IsPlaying;
        if (_shownPlaying == playing) return;
        _shownPlaying = playing;
        PlayBtn.Content = (playing ? PauseGlyph : PlayGlyph).ToString();
        Fx.ScaleTo(ArtScale, playing ? 1 : 0.9);          // a capa recua quando a música para
    }

    /// <summary>Tinge a luz de fundo e a barra de progresso com a cor da capa.</summary>
    void UpdateArt(bool animate)
    {
        var c = Fx.MainColor(Hub.Media.Art);
        var ms = TimeSpan.FromMilliseconds(animate && Fx.On ? 600 : 0);
        GlowIn.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0x5C, c.R, c.G, c.B), ms));
        GlowOut.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0, c.R, c.G, c.B), ms));
        Seek.Foreground = new SolidColorBrush(c);
        if (animate) Fx.Enter(ArtBox, 0, 0, 0, 400);
    }
    void UpdateTimeline()
    {
        var (pos, dur) = Hub.Media.GetTimeline();
        Seek.IsEnabled = dur > 1;
        if (!_scrubbing)
        {
            Seek.Maximum = Math.Max(dur, 1);
            Seek.Value = Math.Min(pos, Seek.Maximum);
        }
        Elapsed.Text = Fmt(_scrubbing ? Seek.Value : pos);
        Total.Text = dur > 1 ? Fmt(dur) : "--:--";

        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("d 'de' MMMM 'de' yyyy");
    }

    static string Fmt(double s)
    {
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    async void Prev_Click(object sender, RoutedEventArgs e) => await Hub.Media.PrevAsync();
    async void Play_Click(object sender, RoutedEventArgs e) => await Hub.Media.PlayPauseAsync();
    async void Next_Click(object sender, RoutedEventArgs e) => await Hub.Media.NextAsync();
    void Mute_Click(object sender, RoutedEventArgs e) => Hub.Audio.ToggleMasterMute();

    // ---------------- Letra sincronizada ----------------
    readonly DispatcherTimer _ly = new() { Interval = TimeSpan.FromMilliseconds(120) };
    Lyrics? _lyrics;
    string _lyKey = "";
    int _lyLine = -1;
    DateTime _lyUserScroll = DateTime.MinValue;

    static readonly DependencyProperty LyOffsetProperty = DependencyProperty.Register("LyOffset", typeof(double), typeof(MusicView),
        new PropertyMetadata(0.0, (d, e) => ((MusicView)d).LyScroll.ScrollToVerticalOffset((double)e.NewValue)));

    void Lyrics_Click(object sender, RoutedEventArgs e)
    {
        Hub.Settings.ShowLyrics = !Hub.Settings.ShowLyrics;
        Hub.Settings.Save();
        ApplyLyrics();
        (Window.GetWindow(this) as MainWindow)?.FitContent();
    }

    void ApplyLyrics()
    {
        bool on = Hub.Settings.ShowLyrics;
        LyricsPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        VolPanel.Visibility = ClockPanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        LyricsBtn.Opacity = on ? 1 : 0.55;
        if (on) { _ly.Start(); TickLyrics(); } else _ly.Stop();
    }

    void TickLyrics()
    {
        var m = Hub.Media;
        var key = m.HasMedia ? m.Title + "|" + m.Artist : "";
        if (key != _lyKey || (key.Length == 0 && LyStatus.Text.Length == 0)) { _lyKey = key; _ = LoadLyricsAsync(key); return; }
        if (_lyrics is not { Synced: true } ly || LyList.Children.Count != ly.Lines.Count) return;

        double pos = m.GetTimeline().Position + 0.15;      // um tiquinho antes, para dar tempo de ler
        int i = ly.Lines.FindLastIndex(x => x.Time <= pos);
        if (i == _lyLine) return;
        if (_lyLine >= 0) Mark(_lyLine, false);
        _lyLine = i;
        if (i >= 0) Mark(i, true);
        if ((DateTime.UtcNow - _lyUserScroll).TotalSeconds > 3) CenterLine(Math.Max(i, 0));
    }

    async System.Threading.Tasks.Task LoadLyricsAsync(string key)
    {
        ShowLyrics(null, key.Length == 0 ? "Nada tocando" : "Buscando a letra…");
        if (key.Length == 0) return;

        await System.Threading.Tasks.Task.Delay(900);      // a duração da faixa nova chega um pouco depois do título
        if (key != _lyKey) return;
        var m = Hub.Media;
        var ly = await Hub.Lyrics.GetAsync(m.Title, m.Artist, m.Album, m.GetTimeline().Duration);
        if (key == _lyKey) ShowLyrics(ly, ly.Message);
    }

    void ShowLyrics(Lyrics? ly, string status)
    {
        _lyrics = ly; _lyLine = -1; _lyUserScroll = DateTime.MinValue;
        LyStatus.Text = status;
        LyList.Children.Clear();
        BeginAnimation(LyOffsetProperty, null);
        LyScroll.ScrollToTop();
        if (ly == null) return;
        LyList.Margin = ly.Synced ? new Thickness(0, 100, 0, 100) : new Thickness(0, 24, 0, 24);
        foreach (var line in ly.Lines)
        {
            var tb = new TextBlock
            {
                Text = line.Text.Length > 0 ? line.Text : ly.Synced ? "♪" : " ",
                FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, Margin = new Thickness(12, 4, 12, 4),
                Opacity = ly.Synced ? 0.35 : 0.85
            };
            if (ly.Synced)
            {
                tb.Cursor = System.Windows.Input.Cursors.Hand;
                tb.ToolTip = "Ir para este trecho";
                tb.MouseLeftButtonUp += async (_, _) => { _lyUserScroll = DateTime.MinValue; await Hub.Media.SeekAsync(line.Time); };
            }
            LyList.Children.Add(tb);
        }
    }

    void Mark(int i, bool on) => LyList.Children[i].BeginAnimation(OpacityProperty,
        new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0.35, TimeSpan.FromMilliseconds(200)));

    void CenterLine(int i)
    {
        LyList.UpdateLayout();
        if (LyList.Children[i] is not FrameworkElement el || el.ActualHeight <= 0) return;
        double y = el.TranslatePoint(new Point(0, el.ActualHeight / 2), LyScroll).Y + LyScroll.VerticalOffset - LyScroll.ViewportHeight / 2;
        BeginAnimation(LyOffsetProperty, new System.Windows.Media.Animation.DoubleAnimation(LyScroll.VerticalOffset, Math.Max(0, y), TimeSpan.FromMilliseconds(320))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase() });
    }

    void Lyrics_Wheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        _lyUserScroll = DateTime.UtcNow;                   // você está lendo: não puxa de volta na hora
        double at = LyScroll.VerticalOffset;
        BeginAnimation(LyOffsetProperty, null);
        LyScroll.ScrollToVerticalOffset(at);
    }

    // ---------------- Adicionar à playlist do Spotify ----------------
    void ShowPicker(bool on)
    {
        PlaylistPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        (Window.GetWindow(this) as MainWindow)?.FitContent();
    }

    async void Add_Click(object sender, RoutedEventArgs e)
    {
        ShowPicker(true);
        Fx.Enter(PlaylistPanel, 0, 16, 0, 240);
        await PlaylistPanel.OpenAsync();
    }
}