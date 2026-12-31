using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland;

/// <summary>Um item clicável do menu: um programa, ou uma ação (pesquisar na internet).</summary>
public sealed class StartTile : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public StartApp? App { get; init; }
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public string Glyph { get; init; } = "";
    public Action? Run { get; init; }

    bool _selected;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); }
    }
}

/// <summary>O menu Iniciar: sai de cima do dock, com o mesmo visual.</summary>
public partial class StartWindow : Window
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool noWake);

    readonly StartMenuService _svc;
    readonly DispatcherTimer _askTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    List<StartTile> _nav = new();        // itens da tela atual, na ordem das setas
    int _cols = 6, _sel = -1;
    bool _allBuilt;
    Button? _asked;

    public bool IsOpen { get; private set; }

    internal StartWindow(StartMenuService svc)
    {
        _svc = svc;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            HwndSource.FromHwnd(h)?.AddHook(StayBehindDock);
        };
        Deactivated += (_, _) =>
        {
            // logo ao abrir, o Windows pode devolver o foco ao app da frente: pega de volta em vez de fechar
            if (IsOpen && (DateTime.UtcNow - _openedAt).TotalMilliseconds < 450)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsOpen) { TakeFocus(); SearchBox.Focus(); } });
            else if (IsOpen) { _lostFocusAt = DateTime.UtcNow; CloseMenu(); }
        };
        PreviewKeyDown += OnKey;
        _askTimer.Tick += (_, _) => AskPower(null);
        _svc.Changed += OnAppsChanged;

        var user = Environment.UserName;
        UserText.Text = user;
        UserLetter.Text = user.Length > 0 ? user[..1].ToUpper() : "?";
    }

    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr hwnd, after; public int x, y, cx, cy; public uint flags; }

    /// <summary>O menu fica sempre logo atrás do dock, para os ícones aparecerem por cima dele.</summary>
    static IntPtr StayBehindDock(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x0046 /* WM_WINDOWPOSCHANGING */) return IntPtr.Zero;
        var p = Marshal.PtrToStructure<WINDOWPOS>(l);
        var dock = Hub.Dock.Handle;
        if ((p.flags & 0x0004 /* NOZORDER */) == 0 && dock != IntPtr.Zero)
        {
            p.after = dock;
            Marshal.StructureToPtr(p, l, false);
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _svc.Changed -= OnAppsChanged;
        _askTimer.Stop();
        IsOpen = false;
        Hub.Dock.StartOpened(false);
        Hub.Dock.StartGone();
        base.OnClosed(e);
    }

    void OnAppsChanged()
    {
        _allBuilt = false;
        if (!IsOpen) return;
        FillHome();
        if (AllPage.IsVisible) BuildAll();
        if (SearchBox.Text.Trim().Length > 0) FillFind();
    }

    // ------------------------------------------------------------------
    //  Abrir / fechar
    // ------------------------------------------------------------------
    public void OpenMenu()
    {
        IsOpen = true;
        SearchBox.Text = "";
        ShowFooter(false);
        ShowPage(HomePage);
        var d = DateTime.Now.ToString("dddd, d 'de' MMMM");
        DateText.Text = char.ToUpper(d[0]) + d[1..];

        _dock = Hub.Dock.StartOpened(true);                // o dock aparece e fica enquanto o menu está aberto
        Width = Math.Max(640, _dock.Width);
        Height = Math.Min(540, _dock.Top - 40) + _dock.Height;
        Left = _dock.Left + (_dock.Width - Width) / 2;
        Top = _dock.Bottom - Height;
        Body.Margin = new Thickness(0, 0, 0, _dock.Height);
        FillHome();

        _openedAt = DateTime.UtcNow;
        Show();
        Activate();
        TakeFocus();
        SearchBox.Focus();
        // só anima depois da primeira imagem pronta; assim o começo do movimento nunca é pulado
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsOpen) return;
            Hub.Dock.StartShown();
            Animate(true);
            Fx.Enter(HomePage, 0, 26, 60, 280);
        });
    }

    DateTime _openedAt, _lostFocusAt;

    /// <summary>Fechou agora mesmo porque o clique foi fora dele.</summary>
    public bool JustLostFocus => (DateTime.UtcNow - _lostFocusAt).TotalMilliseconds < 250;

    /// <summary>Monta a janela fora da tela, uma vez, para a primeira abertura já ser rápida.</summary>
    public void Prepare()
    {
        FillHome();
        Body.Opacity = 0;
        Frame.Width = 300; Frame.Height = 56;
        Left = -5000; Top = 0;
        ShowActivated = false;
        Show();
        Hide();
        ShowActivated = true;
    }

    /// <summary>O Windows às vezes segura o foco no app da frente; assim dá para digitar logo que o menu abre.</summary>
    void TakeFocus()
    {
        var me = new WindowInteropHelper(this).Handle;
        var fg = GetForegroundWindow();
        if (fg == me) return;
        uint mine = GetCurrentThreadId(), other = Native.GetWindowThreadProcessId(fg, out _);
        bool joined = other != 0 && other != mine && AttachThreadInput(mine, other, true);
        try { SetForegroundWindow(me); }
        finally { if (joined) AttachThreadInput(mine, other, false); }
        if (GetForegroundWindow() == me) return;
        keybd_event(0xE8, 0, 0, DockService.OwnKey);        // tecla sem função: o Windows passa a aceitar a troca de foco
        keybd_event(0xE8, 0, 2, DockService.OwnKey);
        SetForegroundWindow(me);
    }

    public void CloseMenu()
    {
        if (!IsOpen) return;
        IsOpen = false;
        AskPower(null);
        Hub.Dock.StartOpened(false);
        Animate(false);
    }

    Rect _dock;                                            // onde está a barra: o menu nasce e termina nela
    readonly RectangleGeometry _clip = new();

    /// <summary>A barra cresce para cima até virar o menu; ao fechar, encolhe de volta até ser só a barra.</summary>
    void Animate(bool open)
    {
        double w = open ? Width : _dock.Width, h = open ? Height : _dock.Height;
        // recorte do conteúdo: acompanha a moldura, para nada aparecer fora dela
        Rect Area(double ww, double hh) => new((Width - ww) / 2, Height - hh, ww, hh);
        Body.Clip = _clip;

        if (!Fx.On)
        {
            Frame.Width = w; Frame.Height = h; _clip.Rect = Area(w, h); Body.Opacity = 1;
            if (!open) { Hub.Dock.StartGone(); Hide(); }
            return;
        }

        var ms = TimeSpan.FromMilliseconds(open ? 320 : 200);
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseInOut };
        double fromW = open && !_moving ? _dock.Width : Frame.ActualWidth, fromH = open && !_moving ? _dock.Height : Frame.ActualHeight;
        int run = ++_run;
        _moving = true;
        var grow = new DoubleAnimation(fromH, h, ms) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (run != _run) return;                       // abriu ou fechou de novo no meio do caminho
            _moving = false;
            if (!IsOpen) { Hub.Dock.StartGone(); Hide(); }
        };
        Frame.BeginAnimation(HeightProperty, grow);
        Frame.BeginAnimation(WidthProperty, new DoubleAnimation(fromW, w, ms) { EasingFunction = ease });
        _clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(Area(fromW, fromH), Area(w, h), ms) { EasingFunction = ease });
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 260 : 130)));
    }

    bool _moving;
    int _run;
    // ------------------------------------------------------------------
    //  Telas
    // ------------------------------------------------------------------
    static StartTile Tile(StartApp a, string sub = "") => new() { App = a, Title = a.Name, Sub = sub };

    void FillHome()
    {
        var pins = _svc.Resolve(Hub.Settings.StartPinned).Select(a => Tile(a)).ToList();
        var recent = _svc.Resolve(Hub.Settings.StartRecent).Where(a => !_svc.IsPinned(a)).Take(3).Select(a => Tile(a)).ToList();
        PinList.ItemsSource = pins;
        RecentList.ItemsSource = recent;
        RecentPart.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (HomePage.IsVisible || !IsVisible) SetNav(pins, (int)((Width - 40) / 98));
    }

    void BuildAll()
    {
        var groups = _svc.Apps.GroupBy(a => a.Search.Length > 0 && char.IsLetter(a.Search[0]) ? a.Search[..1].ToUpper() : "#")
            .Select(g => new KeyValuePair<string, List<StartTile>>(g.Key, g.Select(a => Tile(a)).ToList())).ToList();
        AllList.ItemsSource = groups;
        AllTitle.Text = $"Todos os apps ({_svc.Apps.Count})";
        _allBuilt = true;
        SetNav(new(), 1);
    }

    void FillFind()
    {
        var text = SearchBox.Text.Trim();
        var apps = _svc.Find(text, 8);
        var list = apps.Select((a, i) => Tile(a, a.Running ? "Aberto" : i == 0 ? "Enter para abrir" : "")).ToList();
        list.Add(new StartTile
        {
            Title = $"Pesquisar “{text}” na internet", Glyph = "\uE774",
            Run = () => Shell("https://www.google.com/search?q=" + Uri.EscapeDataString(text))
        });
        list.Add(new StartTile
        {
            Title = $"Procurar “{text}” nos seus arquivos", Glyph = "\uE8B7",
            Run = () => Shell("search-ms:query=" + Uri.EscapeDataString(text) + "&crumb=location:"
                              + Uri.EscapeDataString(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        });
        FindList.ItemsSource = list;
        FindPage.ScrollToTop();
        SetNav(list, 1);
        Select(0);
    }

    void ShowPage(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { HomePage, AllPage, FindPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
    }

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        bool any = SearchBox.Text.Trim().Length > 0;
        Hint.Visibility = SearchBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (any) { FillFind(); ShowPage(FindPage); }
        else if (FindPage.Visibility == Visibility.Visible) { ShowPage(HomePage); FillHome(); }
    }

    void All_Click(object sender, RoutedEventArgs e)
    {
        if (!_allBuilt) BuildAll();
        AllScroll.ScrollToTop();
        SetNav(new(), 1);
        ShowPage(AllPage);
        Fx.Enter(AllPage, 40, 0, 0, 240);
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(HomePage);
        FillHome();
        Fx.Enter(HomePage, -40, 0, 0, 240);
    }

    // ------------------------------------------------------------------
    //  Teclado
    // ------------------------------------------------------------------
    void SetNav(List<StartTile> items, int cols)
    {
        Select(-1);
        _nav = items;
        _cols = cols;
    }

    void Select(int i)
    {
        if (_sel >= 0 && _sel < _nav.Count) _nav[_sel].Selected = false;
        _sel = i >= 0 && i < _nav.Count ? i : -1;
        if (_sel < 0) return;
        _nav[_sel].Selected = true;
        var list = _cols == 1 ? FindList : PinList;
        (list.ItemContainerGenerator.ContainerFromIndex(_sel) as FrameworkElement)?.BringIntoView();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool typing = SearchBox.Text.Length > 0;
        switch (e.Key)
        {
            case Key.Escape:
                if (FootPower.Visibility == Visibility.Visible) ShowFooter(false);
                else if (typing) SearchBox.Text = "";
                else if (AllPage.Visibility == Visibility.Visible) Back_Click(this, e);
                else CloseMenu();
                break;
            case Key.Enter:
                if (_sel < 0) return;
                Run(_nav[_sel]);
                break;
            case Key.Down: Step(_sel < 0 ? 1 : _cols); break;
            case Key.Up: Step(-_cols); break;
            case Key.Right when !typing: Step(1); break;
            case Key.Left when !typing: Step(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    void Step(int by)
    {
        if (_nav.Count == 0)
        {
            if (AllPage.Visibility == Visibility.Visible) AllScroll.ScrollToVerticalOffset(AllScroll.VerticalOffset + Math.Sign(by) * 60);
            return;
        }
        int to = _sel < 0 ? 0 : _sel + by;
        if (to >= 0 && to < _nav.Count) Select(to);
        else if (by > 1 && _sel / _cols < (_nav.Count - 1) / _cols) Select(_nav.Count - 1);      // última fileira incompleta
    }

    // ------------------------------------------------------------------
    //  Cliques
    // ------------------------------------------------------------------
    static StartTile? TileOf(object sender) => (sender as FrameworkElement)?.DataContext as StartTile;

    void Run(StartTile t)
    {
        CloseMenu();
        if (t.App != null) _svc.Launch(t.App);
        else t.Run?.Invoke();
    }

    void Tile_Click(object sender, RoutedEventArgs e) { if (TileOf(sender) is { } t) Run(t); }

    void Tile_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (TileOf(sender)?.App is not { } a) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = sender as UIElement };
        void Add(string text, Action act) { var m = new MenuItem { Header = text }; m.Click += (_, _) => act(); menu.Items.Add(m); }

        Add("Abrir", () => Run(Tile(a)));
        menu.Items.Add(new Separator());
        if (_svc.IsPinned(a))
        {
            var pins = _svc.Resolve(Hub.Settings.StartPinned);
            int i = pins.IndexOf(a);
            if (i > 0) Add("Mover para a esquerda", () => _svc.MovePin(a, i - 1));
            if (i < pins.Count - 1) Add("Mover para a direita", () => _svc.MovePin(a, i + 1));
            if (i > 0) Add("Mover para o início", () => _svc.MovePin(a, 0));
        }
        Add(_svc.IsPinned(a) ? "Desafixar do Iniciar" : "Fixar no Iniciar", () => _svc.TogglePin(a));
        if (a.Exe != null) Add(Hub.Dock.IsPinned(a.Exe) ? "Desafixar do dock" : "Fixar no dock", () => Hub.Dock.TogglePin(a.Exe));
        menu.IsOpen = true;
    }

    static void Shell(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); } catch { }
    }

    void Files_Click(object sender, RoutedEventArgs e) { CloseMenu(); Shell("explorer.exe"); }
    void Settings_Click(object sender, RoutedEventArgs e) { CloseMenu(); Shell("ms-settings:"); }

    // ------------------------------------------------------------------
    //  Energia
    // ------------------------------------------------------------------
    void ShowFooter(bool power)
    {
        AskPower(null);
        FootMain.Visibility = power ? Visibility.Collapsed : Visibility.Visible;
        FootPower.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
        if (power) Fx.Enter(FootPower, 30, 0, 0, 220);
    }

    void Power_Click(object sender, RoutedEventArgs e) => ShowFooter(true);
    void PowerBack_Click(object sender, RoutedEventArgs e) => ShowFooter(false);

    /// <summary>Desligar e reiniciar pedem um segundo clique: um toque sem querer não fecha tudo.</summary>
    void AskPower(Button? b)
    {
        _askTimer.Stop();
        _asked = b;
        RestartBtn.Content = "Reiniciar"; RestartBtn.ClearValue(BackgroundProperty);
        OffBtn.Content = "Desligar"; OffBtn.ClearValue(BackgroundProperty);
        if (b == null) return;
        b.Content = b == OffBtn ? "Desligar agora?" : "Reiniciar agora?";
        b.Background = Fx.B("#C23B3B");
        _askTimer.Start();
    }

    void PowerDo_Click(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        var what = (string)b.Tag;
        if (what is "restart" or "off" && _asked != b) { AskPower(b); return; }
        CloseMenu();
        switch (what)
        {
            case "lock": LockWorkStation(); break;
            case "sleep": SetSuspendState(false, false, false); break;
            case "restart": PowerOff("/r"); break;
            case "off": PowerOff("/s"); break;
        }
    }

    static void PowerOff(string how)
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", how + " /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
    }
}
