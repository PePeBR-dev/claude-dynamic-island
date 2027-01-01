using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeIsland.Services;
using ClaudeIsland.Views;

namespace ClaudeIsland;

/// <summary>
/// A ilha. Três estados:
///   Hidden    – fora da tela (janela escondida); só volta quando o mouse encosta no topo central;
///   Collapsed – "pílula" com clima, rostinho do Claude e bateria;
///   Expanded  – painel completo com abas.
/// No modo Auto: desktop limpo => pílula sempre visível; app/pasta aberto => escondida até o mouse chegar no topo.
/// </summary>
public partial class MainWindow : Window
{
    enum IslandState { Hidden, Collapsed, Expanded }

    enum PillMode { Normal, Music, Peek, Call }
    PillMode _pill = PillMode.Normal;
    double PillW => _pill switch { PillMode.Music => 320, PillMode.Peek => 370, _ => 250 };
    double PillH => _pill == PillMode.Peek ? 68 : 38;
    const double PeekSeconds = 3.5;
    DateTime _peekUntil = DateTime.MinValue;
    string? _lastTrack;
    bool _fullscreen;
    readonly DispatcherTimer _mediaDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    const double FullW = 640, ChromeH = 78;       // largura do painel / altura fixa em volta do conteúdo da aba
    const double WinFullW = 700, WinFullH = 440;  // tamanho da janela (transparente) quando expandida
    const double HotHalfWidth = 140;              // zona de ativação no topo, em torno do centro da tela

    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    static readonly TimeSpan Near = TimeSpan.FromMilliseconds(50), Far = TimeSpan.FromMilliseconds(130);
    readonly DispatcherTimer _slow = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly WindowWatcher _watcher = new();
    readonly Dictionary<string, UserControl> _views = new();

    readonly DispatcherTimer _trim = new() { Interval = TimeSpan.FromSeconds(6) };
    string _currentKey = "music";
    IslandState _state = IslandState.Collapsed;
    bool _appOpen;
    DateTime _lastOver = DateTime.UtcNow;
    DateTime _overSince = DateTime.MaxValue;
    int _slowCount;
    IntPtr _hwnd;
    DpiScale _dpi = new(1, 1);

    public MainWindow()
    {
        InitializeComponent();

        PillWeather.DataContext = Hub.Weather;
        HeaderWeather.DataContext = Hub.Weather;

        Hub.Claude.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ClaudeService.IsBusy)) PillFace.IsThinking = Hub.Claude.IsBusy || Hub.Voice.IsRecording;
        };
        // o rostinho "pensa" também enquanto ouve a sua voz
        Hub.Voice.PropertyChanged += (_, _) => PillFace.IsThinking = Hub.Claude.IsBusy || Hub.Voice.IsRecording || Hub.Voice.IsBusy;

        PillMusic.DataContext = Hub.Media;
        PillPeek.DataContext = Hub.Media;
        PillCall.DataContext = Hub.Call;
        Hub.Call.PropertyChanged += (_, _) => { CallFace.IsThinking = Hub.Call.Phase is "Pensando…" or "Falando…"; UpdatePill(); };
        // título, artista e play chegam em avisos separados: junta tudo antes de reagir
        _mediaDelay.Tick += (_, _) => { _mediaDelay.Stop(); OnMediaSettled(); };
        Hub.Media.PropertyChanged += (_, _) => { _mediaDelay.Stop(); _mediaDelay.Start(); };

        Hub.Discord.PropertyChanged += (_, _) => UpdateDiscordTab();
        UpdateDiscordTab();

        SizeWindow(PillW + 16, PillH + 4);
        PrepareTabs();
        OpenFirstTab();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += (_, e) => { if (!App.Exiting) e.Cancel = true; };   // Alt+F4 não mata a ilha
    }

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // some do Alt+Tab
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);

        // atalho global para falar com a IA
        HotkeyService.Pressed += OnHotkey;
        HotkeyService.Attach(this);
        HotkeyService.Apply(this);
        Hub.Clips.Attach(_hwnd);
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        _dpi = VisualTreeHelper.GetDpi(this);
        _watcher.Refresh();
        _appOpen = _watcher.AppWindowOpen;
        UpdateClock();

        _trim.Tick += (_, _) => { _trim.Stop(); if (_state != IslandState.Expanded) MemoryTrimmer.Trim(); };
        _trim.Start();                       // limpa a memória pouco depois de abrir
        Hub.Audio.SetActive(false);          // volumes só são lidos com a ilha aberta

        _tick.Tick += OnTick;
        _slow.Tick += OnSlow;
        _tick.Start();
        _slow.Start();
    }

    // =====================================================================
    //  Lógica de aparecer / sumir
    // =====================================================================
    void OnSlow(object? sender, EventArgs e)
    {
        Hub.Clips.NoteForeground();
        _watcher.Refresh();
        _appOpen = _watcher.AppWindowOpen;
        _fullscreen = Hub.Settings.HideInFullscreen && DockService.IsFullscreenNow();
        UpdateClock();
        UpdatePill();

        if (++_slowCount % 60 == 0)
        {
            if (_state != IslandState.Expanded && _slowCount % 600 == 0) MemoryTrimmer.Trim();   // ~ a cada 3 min parada
            // reafirma "sempre no topo" (barra de tarefas e outros apps topmost podem roubar a posição)
            Native.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    void OnTick(object? sender, EventArgs e)
    {
        if (!Native.GetCursorPos(out var p)) return;

        double x = p.X / _dpi.DpiScaleX;
        double y = p.Y / _dpi.DpiScaleY;
        double cx = SystemParameters.PrimaryScreenWidth / 2;

        // mouse longe do topo e ilha fechada: olha menos vezes, para gastar menos
        var pace = _state == IslandState.Expanded || y < 320 ? Near : Far;
        if (_tick.Interval != pace) _tick.Interval = pace;

        var mode = Hub.Settings.HideMode;
        bool autoHide = mode == HideMode.AlwaysHidden || (mode == HideMode.Auto && _appOpen);

        bool call = Hub.Call.IsActive;
        bool voice = (Hub.Voice.IsRecording || Hub.Voice.IsBusy) && !call;
        // jogo ou vídeo em tela cheia: some e não reage ao mouse (o atalho de voz continua valendo)
        if (_fullscreen && !voice && !call && !Hub.Claude.IsBusy && DateTime.UtcNow > _lastOver)
        {
            SetState(IslandState.Hidden);
            return;
        }
        bool peeking = DateTime.UtcNow < _peekUntil;

        var (tw, th) = TargetSize(_state == IslandState.Expanded ? IslandState.Expanded : IslandState.Collapsed);
        bool over = _state != IslandState.Hidden && Math.Abs(x - cx) <= tw / 2 + 8 && y <= th + 8;
        bool hot = y <= 2 && Math.Abs(x - cx) <= HotHalfWidth;
        bool typing = voice ||
                      (IsActive && (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox));
        bool dragging = Mouse.LeftButton == MouseButtonState.Pressed && Mouse.Captured != null;

        var now = DateTime.UtcNow;
        if (over || hot || dragging) _lastOver = now;
        // enquanto ouve, transcreve ou a IA responde, a ilha fica aberta; depois dá 8 s para você ler
        if (!call && (voice || Hub.Claude.IsBusy)) _lastOver = now.AddSeconds(8);
        double idleMs = (now - _lastOver).TotalMilliseconds;

        switch (_state)
        {
            case IslandState.Hidden:
                if (!autoHide || hot || peeking || call) SetState(IslandState.Collapsed);
                break;

            case IslandState.Collapsed:
                if (autoHide && !over && !hot && !peeking && !call && idleMs > 700)
                {
                    SetState(IslandState.Hidden);
                }
                else if (over)
                {
                    if (_overSince == DateTime.MaxValue) _overSince = now;
                    if ((now - _overSince).TotalMilliseconds > 120) SetState(IslandState.Expanded);
                }
                else _overSince = DateTime.MaxValue;
                break;

            case IslandState.Expanded:
                if (!over && !typing && !dragging && idleMs > 450)
                    SetState(autoHide && !call ? IslandState.Hidden : IslandState.Collapsed);
                break;
        }
    }

    /// <summary>Atalho de voz: abre a ilha no chat (sem roubar o foco) e começa/termina de ouvir.</summary>
    void OnHotkey()
    {
        if (Hub.Settings.HotkeyCall || Hub.Call.IsActive)
        {
            // ao abrir a ilha durante a chamada, a conversa já está na tela
            if (!Hub.Call.IsActive && _state != IslandState.Expanded)
            {
                _quietTab = true;
                TabClaude.IsChecked = true;
                _quietTab = false;
                _currentKey = "claude";
                ContentHost.Content = null;
            }
            Hub.Call.Toggle();
            return;
        }

        ClaudeView.SkipFocusOnce = true;
        if (_state != IslandState.Expanded) SetState(IslandState.Expanded);
        if (ContentHost.Content is not ClaudeView)
        {
            TabClaude.IsChecked = true;
            if (ContentHost.Content is not ClaudeView) ShowTab("claude");
        }

        if (ContentHost.Content is ClaudeView cv)
        {
            // espera a tela do chat terminar de carregar antes de ligar o microfone
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                ClaudeView.SkipFocusOnce = false;
                cv.ToggleVoice();
            }));
        }
        _lastOver = DateTime.UtcNow.AddSeconds(8);
    }

    // =====================================================================
    //  Estados e animações
    // =====================================================================
    (double W, double H) TargetSize(IslandState s)
    {
        if (s != IslandState.Expanded) return (PillW, PillH);
        double pref = (ContentHost.Content as IIslandView)?.PreferredHeight ?? 180;
        return (FullW, pref + ChromeH);
    }

    // =====================================================================
    //  Música na ilha fechada
    // =====================================================================
    void OnMediaSettled()
    {
        var m = Hub.Media;
        if (m.HasMedia && m.IsPlaying)
        {
            var track = m.Title + "|" + m.Artist;
            bool changed = _lastTrack != null && _lastTrack != track;
            _lastTrack = track;
            // no modo "só no mouse" a ilha não aparece sozinha; em tela cheia também não
            if (changed && Hub.Settings.MusicInPill && !_fullscreen && _state != IslandState.Expanded &&
                Hub.Settings.HideMode != HideMode.AlwaysHidden)
            {
                _peekUntil = DateTime.UtcNow.AddSeconds(PeekSeconds);
                After((int)(PeekSeconds * 1000) + 50, UpdatePill);
            }
        }
        else _lastTrack ??= "";
        UpdatePill();
    }

    /// <summary>Escolhe o que a ilha fechada mostra e ajusta o tamanho dela.</summary>
    void UpdatePill()
    {
        bool busy = Hub.Claude.IsBusy || Hub.Voice.IsRecording || Hub.Voice.IsBusy;   // o rostinho tem prioridade
        bool music = Hub.Settings.MusicInPill && Hub.Media.HasMedia && Hub.Media.IsPlaying && !busy;
        var mode = Hub.Call.IsActive ? PillMode.Call : !music ? PillMode.Normal : DateTime.UtcNow < _peekUntil ? PillMode.Peek : PillMode.Music;

        if (mode == PillMode.Call) CallTime.Text = Hub.Call.Elapsed.ToString(@"m\:ss");
        if (mode != _pill)
        {
            _pill = mode;
            Fade(PillNormal, mode == PillMode.Normal);
            Fade(PillMusic, mode == PillMode.Music);
            Fade(PillPeek, mode == PillMode.Peek);
            Fade(PillCall, mode == PillMode.Call);

            if (_state == IslandState.Collapsed)
            {
                if (Width < PillW + 16 || Height < PillH + 4) SizeWindow(Math.Max(Width, PillW + 16), Math.Max(Height, PillH + 4));
                AnimateSize(PillW, PillH, 300);
                After(340, () => { if (_state == IslandState.Collapsed) SizeWindow(PillW + 16, PillH + 4); });
            }
        }
        AnimateBars(_pill == PillMode.Music && _state == IslandState.Collapsed);
    }

    static void Fade(UIElement e, bool show) => e.BeginAnimation(OpacityProperty,
        new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 240 : 120)) { BeginTime = TimeSpan.FromMilliseconds(show ? 80 : 0) });

    bool _barsOn;
    void AnimateBars(bool on)
    {
        if (on == _barsOn) return;
        _barsOn = on;
        double[] low = { 0.35, 0.2, 0.45, 0.25 };
        int[] ms = { 430, 340, 510, 390 };
        for (int i = 0; i < Bars.Children.Count; i++)
        {
            if (!on) { Bars.Children[i].RenderTransform = Transform.Identity; continue; }   // parada não gasta processador
            var s = new ScaleTransform(1, 1);
            Bars.Children[i].RenderTransform = s;
            var a = new DoubleAnimation(1, low[i], TimeSpan.FromMilliseconds(ms[i]))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(a, 24);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
    }

    /// <summary>A aba mudou de altura (ex.: abriu a letra): reajusta o painel.</summary>
    public void FitContent()
    {
        if (_state != IslandState.Expanded) return;
        var (w, h) = TargetSize(IslandState.Expanded);
        AnimateSize(w, h, 260);
    }

    void SetState(IslandState next)
    {
        if (next == _state) return;
        var prev = _state;
        _state = next;
        _overSince = DateTime.MaxValue;
        _lastOver = DateTime.UtcNow;

        _trim.Stop();
        if (next != IslandState.Expanded)
        {
            Hub.Audio.SetActive(false);
            _trim.Start();                                                       // devolve a RAM ao Windows quando parar
            After(500, () => { if (_state != IslandState.Expanded) ContentHost.Content = null; });   // solta a tela da aba
        }

        switch (next)
        {
            case IslandState.Expanded:
            {
                _expandedAt = DateTime.UtcNow;
                EnsureContent();
                Hub.Audio.SetActive(true);
                ShowNative(true);
                SizeWindow(WinFullW, WinFullH);
                var (w, h) = TargetSize(IslandState.Expanded);
                AnimateSize(w, h, 420, spring: true);
                SlideTo(0, 280, false);
                ShowLayers(true);
                break;
            }

            case IslandState.Collapsed:
            {
                if (prev == IslandState.Hidden)
                {
                    // revela: a janela volta pequena e a pílula desce do topo
                    SizeWindow(PillW + 16, PillH + 4);
                    Island.BeginAnimation(WidthProperty, null); Island.Width = PillW;
                    Island.BeginAnimation(HeightProperty, null); Island.Height = PillH;
                    ShowLayers(false, instant: true);
                    ShowNative(true);
                    SlideTo(0, 300, false);
                }
                else
                {
                    AnimateSize(PillW, PillH, 260);
                    ShowLayers(false);
                    After(300, () => { if (_state == IslandState.Collapsed) SizeWindow(PillW + 16, PillH + 4); });
                }
                break;
            }

            case IslandState.Hidden:
            {
                AnimateSize(PillW, PillH, 220);
                ShowLayers(false);
                SlideTo(-(PillH + 24), 260, true);
                After(320, () => { if (_state == IslandState.Hidden) ShowNative(false); });
                break;
            }
        }
        UpdatePill();
    }

    void AnimateSize(double w, double h, int ms, bool spring = false)
    {
        EasingFunctionBase ease = spring && ClaudeIsland.Controls.Fx.On
            ? new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(h, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    void SlideTo(double y, int ms, bool easeIn)
    {
        var a = new DoubleAnimation(y, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = easeIn ? EasingMode.EaseIn : EasingMode.EaseOut }
        };
        IslandShift.BeginAnimation(TranslateTransform.YProperty, a);
    }

    void ShowLayers(bool full, bool instant = false)
    {
        FullLayer.IsHitTestVisible = full;
        PillLayer.IsHitTestVisible = !full;

        if (instant)
        {
            FullLayer.BeginAnimation(OpacityProperty, null); FullLayer.Opacity = full ? 1 : 0;
            PillLayer.BeginAnimation(OpacityProperty, null); PillLayer.Opacity = full ? 0 : 1;
            return;
        }

        FullLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(full ? 1 : 0, TimeSpan.FromMilliseconds(full ? 240 : 120))
        {
            BeginTime = full ? TimeSpan.FromMilliseconds(90) : TimeSpan.Zero
        });
        PillLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(full ? 0 : 1, TimeSpan.FromMilliseconds(full ? 110 : 220))
        {
            BeginTime = full ? TimeSpan.Zero : TimeSpan.FromMilliseconds(100)
        });
    }

    void SizeWindow(double w, double h)
    {
        Width = w;
        Height = h;
        Left = (SystemParameters.PrimaryScreenWidth - w) / 2;
        Top = 0;
    }

    /// <summary>Mostra/esconde a janela sem roubar o foco do app em uso.</summary>
    void ShowNative(bool show)
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.ShowWindow(_hwnd, show ? Native.SW_SHOWNOACTIVATE : Native.SW_HIDE);
    }

    static void After(int ms, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); action(); };
        t.Start();
    }

    // =====================================================================
    //  Abas
    // =====================================================================
    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_quietTab && sender is RadioButton rb && rb.Tag is string key) ShowTab(key);
    }

    bool _quietTab;

    void Weather_Click(object sender, RoutedEventArgs e) => TabWeather.IsChecked = true;

    /// <summary>Recoloca a aba atual (ela é removida da tela enquanto a ilha está recolhida, para poupar memória).</summary>
    void EnsureContent()
    {
        if (ContentHost.Content == null) ShowTab(_currentKey);
    }

    /// <summary>Abre "ai" ou "voice" dentro das Configurações (a engrenagem continua marcada).</summary>
    public void ShowSubPage(string key) => ShowTab(key);

    void ShowTab(string key)
    {
        _currentKey = key;
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "music" => new MusicView(),
                "volume" => new VolumeView(),
                "agenda" => new AgendaView(),
                "weather" => new WeatherView(),
                "claude" => new ClaudeView(),
                "tabs" => new SubPage("Organizar abas", new TabsView(), () => ShowTab("settings")),
                "ai" => new SubPage("Escolher IA", new AiView(), () => ShowTab("settings")),
                "voice" => new SubPage("Microfone e voz", new VoiceView(), () => ShowTab("settings")),
                "notifs" => new NotificationsView(),
                "clips" => new ClipsView(),
                "wifi" => new WifiView(),
                "wallpaper" => new WallpaperView(),
                "stats" => new StatsView(),
                "discord" => new DiscordView(),
                _ => new SettingsView()
            };
            _views[key] = view;
        }

        ContentHost.Content = view;
        int at = TabPos(key), dir = Math.Sign(at - _tabAt);
        ClaudeIsland.Controls.Fx.Enter(ContentHost, dir * 26, dir == 0 ? 8 : 0);     // entra do lado para onde você foi
        MoveTabMark(at);

        if (_state == IslandState.Expanded)
        {
            var (w, h) = TargetSize(IslandState.Expanded);
            AnimateSize(w, h, 260);
        }
    }

    void UpdateDiscordTab()
    {
        // desconectou com a aba aberta: volta para a primeira
        if (!Hub.Discord.IsLinked && TabDiscord.IsChecked == true) OpenFirstTab();
        ShowHideTabs();
    }

    void OpenFirstTab() => (ShownTabs().FirstOrDefault(b => b != TabDiscord) ?? TabSettings).IsChecked = true;

    /// <summary>Aba que pode aparecer: a do Discord só depois de conectar.</summary>
    bool IsAvailable(RadioButton b) => b != TabDiscord || Hub.Discord.IsLinked;

    void ShowHideTabs()
    {
        bool changed = false;
        foreach (var b in Tabs.Children.OfType<RadioButton>())
        {
            var show = IsAvailable(b) && !Hub.Settings.HiddenTabs.Contains(KeyOf(b)) ? Visibility.Visible : Visibility.Collapsed;
            if (b.Visibility == show) continue;
            b.Visibility = show;
            changed = true;
        }
        if (changed) MoveTabMark(TabPos(_currentKey));       // as abas depois dela andaram
    }

    /// <summary>Esconde ou mostra uma aba. Falso = é a última à vista, e ela fica.</summary>
    public bool SetTabHidden(string key, bool hide)
    {
        var hidden = Hub.Settings.HiddenTabs;
        if (hide && ShownTabs().All(b => KeyOf(b) == key)) return false;
        hidden.Remove(key);
        if (hide) hidden.Add(key);
        Hub.Settings.Save();
        ShowHideTabs();
        return true;
    }

    // ---------- trocar de aba só passando o mouse ----------
    readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(170) };   // só cruzar por cima não troca
    RadioButton? _hoverTab;
    DateTime _expandedAt;
    List<string> _originalTabs = new();

    void PrepareTabs()
    {
        _originalTabs = Tabs.Children.OfType<RadioButton>().Select(KeyOf).ToList();
        foreach (var b in Tabs.Children.OfType<RadioButton>().Append(TabSettings))
        {
            b.MouseEnter += (s, _) =>
            {
                _hover.Stop();
                // ao abrir, o mouse já chega em cima das abas: espera você escolher uma
                if (!Hub.Settings.TabsOnHover || _state != IslandState.Expanded || (DateTime.UtcNow - _expandedAt).TotalMilliseconds < 500) return;
                _hoverTab = (RadioButton)s;
                _hover.Start();
            };
            b.MouseLeave += (_, _) => _hover.Stop();
        }
        _hover.Tick += (_, _) =>
        {
            _hover.Stop();
            bool writing = IsActive && Keyboard.FocusedElement is TextBox { Text.Length: > 0 };   // não interrompe quem está digitando
            if (_hoverTab == null || writing || Mouse.LeftButton == MouseButtonState.Pressed || _state != IslandState.Expanded) return;
            _hoverTab.IsChecked = true;
        };
        ApplyTabOrder();
    }

    // ---------- ordem das abas ----------
    static string KeyOf(RadioButton b) => b.Tag as string ?? "";
    List<RadioButton> ShownTabs() => Tabs.Children.OfType<RadioButton>().Where(b => b.Visibility == Visibility.Visible).ToList();

    /// <summary>Todas as abas na ordem atual, também as escondidas.</summary>
    public string[] TabKeys() => Tabs.Children.OfType<RadioButton>().Where(IsAvailable).Select(KeyOf).ToArray();

    /// <summary>Guarda a ordem escolhida e já arruma as abas. Vazia = ordem original.</summary>
    public void SetTabOrder(IEnumerable<string> keys)
    {
        Hub.Settings.TabOrder = keys.ToList();
        Hub.Settings.Save();
        ApplyTabOrder();
        MoveTabMark(TabPos(_currentKey));
    }

    void ApplyTabOrder()
    {
        var order = Hub.Settings.TabOrder;
        // aba que não está na lista (nova, ou o Discord desconectado) vai para o fim
        var sorted = Tabs.Children.OfType<RadioButton>()
            .OrderBy(b => order.IndexOf(KeyOf(b)) is >= 0 and var i ? i : 1000 + _originalTabs.IndexOf(KeyOf(b))).ToList();
        if (sorted.SequenceEqual(Tabs.Children.OfType<RadioButton>())) return;
        Tabs.Children.Clear();
        foreach (var b in sorted) Tabs.Children.Add(b);
    }

    int _tabAt = -1;

    /// <summary>Posição da aba no cabeçalho; Configurações e suas páginas vêm depois da última.</summary>
    int TabPos(string key)
    {
        var shown = ShownTabs();
        int i = shown.FindIndex(b => KeyOf(b) == key);
        return i >= 0 ? i : shown.Count + (key == "settings" ? 0 : 1);
    }

    void MoveTabMark(int at)
    {
        int count = ShownTabs().Count;
        bool shown = at < count, wasShown = _tabAt >= 0 && _tabAt < count;
        _tabAt = at;
        TabMark.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, TimeSpan.FromMilliseconds(160)));
        if (!shown) return;
        var move = new DoubleAnimation(at * 42, TimeSpan.FromMilliseconds(wasShown && ClaudeIsland.Controls.Fx.On ? 320 : 0))
        { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
        TabMarkMove.BeginAnimation(TranslateTransform.XProperty, move);
    }

    // =====================================================================
    //  Pílula
    // =====================================================================
    string _lastClock = "";
    void UpdateClock()
    {
        string now = DateTime.Now.ToString("HH:mm");
        if (now == _lastClock) return;       // só mexe na tela quando o minuto muda
        _lastClock = now;
        PillBattery.Text = now;
    }
}
