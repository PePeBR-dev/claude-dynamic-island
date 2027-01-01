using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClaudeIsland.Services;

namespace ClaudeIsland;

/// <summary>A janela do dock: pílula preta, pequena e centralizada na base da tela.</summary>
public partial class DockWindow : Window
{
    readonly DockService _svc;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    readonly DispatcherTimer _taskbarGuard = new() { Interval = TimeSpan.FromMilliseconds(100) };
    IntPtr _hwnd;
    int _tick;
    bool _fullscreenHidden;
    bool _autoHidden;
    bool _hasInitialSnapshot;
    readonly HashSet<string> _runningKeys = new(StringComparer.OrdinalIgnoreCase);

    TranslateTransform DockTransform => (TranslateTransform)Pill.RenderTransform;

    // arrastar para reposicionar
    const double DragThreshold = 6;
    DockItem? _downItem;
    FrameworkElement? _downContainer;
    Point _downPos;
    bool _dragging;
    int _dragFrom, _dragTo;
    double _slot, _left0;

    internal DockWindow(DockService svc)
    {
        _svc = svc;
        InitializeComponent();
        DataContext = svc;
        Pill.RenderTransform = new TranslateTransform();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // não aparece no Alt+Tab e não rouba o foco ao clicar
            int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW | 0x08000000);
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                handled = true;
                return (IntPtr)3;      // MA_NOACTIVATE: o clique vale, mas o foco fica onde estava
            });
        };
        SizeChanged += (_, _) => Reposition();
        _timer.Tick += (_, _) => OnTick();
        _taskbarGuard.Tick += (_, _) => { if (!_dragging) _svc.EnsureTaskbarHidden(); };
    }

    /// <summary>Começa a acompanhar as janelas abertas.</summary>
    public void Begin()
    {
        _svc.Refresh();
        Reposition();
        _timer.Start();
        _taskbarGuard.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _taskbarGuard.Stop();
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------
    void Reposition()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double bottom = SystemParameters.PrimaryScreenHeight;
        Left = (screenW - ActualWidth) / 2;
        Top = bottom - ActualHeight - 6;
    }

    bool _held;
    /// <summary>Segura o dock à vista enquanto o menu Iniciar está aberto. Devolve onde o dock está.</summary>
    public Rect HoldFor(bool open)
    {
        _held = open;
        if (open) SetAutoHidden(false);
        return new Rect(Left, Top, ActualWidth, ActualHeight);
    }

    public IntPtr Handle => _hwnd;

    /// <summary>Com o menu aberto, o fundo é o do menu: barra e menu viram uma peça só.</summary>
    public void OwnBackground(bool own)
    {
        Pill.Background = own ? Controls.Fx.B("#F2050507") : Controls.Fx.B("#01000000");
        Pill.BorderBrush = own ? Controls.Fx.B("#40FFFFFF") : System.Windows.Media.Brushes.Transparent;
    }

    void SetAutoHidden(bool hidden)
    {
        if (_autoHidden == hidden || _fullscreenHidden) return;
        _autoHidden = hidden;
        var move = new DoubleAnimation
        {
            To = hidden ? ActualHeight - 3 : 0,
            Duration = TimeSpan.FromMilliseconds(hidden ? 260 : 320),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation
        {
            To = hidden ? 0.08 : 1.0,
            Duration = TimeSpan.FromMilliseconds(hidden ? 220 : 280),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        DockTransform.BeginAnimation(TranslateTransform.YProperty, move);
        BeginAnimation(OpacityProperty, fade);
        IsHitTestVisible = !hidden;
    }

    void OnTick()
    {
        if (_dragging) return;
        _svc.KeepTaskbarHidden();
        _svc.Refresh(force: false);
        AnimateNewApps();

        // A barra do Windows é ocultada uma vez; não reescrevemos a work area em loop,
        // pois isso provoca notificações de layout repetidas no Explorer e nas janelas.
        if (_svc.FullscreenActive && !_fullscreenHidden)
        {
            _fullscreenHidden = true;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
            Hide();
            return;
        }
        else if (!_svc.FullscreenActive && _fullscreenHidden)
        {
            _fullscreenHidden = false;
            Show();
            Reposition();
            _autoHidden = false;
            DockTransform.BeginAnimation(TranslateTransform.YProperty, null);
            DockTransform.Y = 0;
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        }

        Native.GetCursorPos(out var cursor);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double screenW = SystemParameters.PrimaryScreenWidth;
        double mouseX = cursor.X / scale;
        double mouseY = cursor.Y / scale;
        bool nearBottom = mouseY >= screenH - 14;
        bool overDock = IsMouseOver;
        bool nearDockX = Math.Abs(mouseX - (Left + ActualWidth / 2)) <= Math.Max(ActualWidth / 2 + 90, 180);
        SetAutoHidden(!(nearBottom && nearDockX) && !overDock && !_held);

        if (++_tick % 8 == 0 && !_fullscreenHidden) DockService.ReassertTopmost(_hwnd);
    }

    // ------------------------------------------------------------------

    /// <summary>Anima o ícone quando um app passa de fechado para aberto.</summary>
    void AnimateNewApps()
    {
        var nowRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < _svc.Items.Count; i++)
        {
            var item = _svc.Items[i];
            if (!item.Running) continue;
            nowRunning.Add(item.Key);

            if (_hasInitialSnapshot || _runningKeys.Contains(item.Key)) continue;
            if (Strip.ItemContainerGenerator.ContainerFromIndex(i) is not Button button) continue;

            var motion = new TranslateTransform();
            button.RenderTransform = motion;
            var bounce = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(620),
                FillBehavior = FillBehavior.Stop
            };
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-15, KeyTime.FromPercent(0.22),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.48),
                new BounceEase { Bounces = 2, Bounciness = 2.2, EasingMode = EasingMode.EaseOut }));
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromPercent(0.72),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            motion.BeginAnimation(TranslateTransform.YProperty, bounce);
        }
        _runningKeys.Clear();
        foreach (var key in nowRunning) _runningKeys.Add(key);
        _hasInitialSnapshot = true;
    }

    //  Arrastar um ícone para escolher a posição (e fixar nela)
    // ------------------------------------------------------------------
    void Strip_Down(object sender, MouseButtonEventArgs e)
    {
        _downItem = null; _downContainer = null;
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject src) return;

        var c = ItemsControl.ContainerFromElement(Strip, src) as FrameworkElement;
        if (c == null) return;
        if (Strip.ItemContainerGenerator.ItemFromContainer(c) is DockItem { IsStart: true }) Hub.Start.ButtonPressed();
        if (Strip.ItemContainerGenerator.ItemFromContainer(c) is DockItem { IsStart: false, ExePath: not null } it)
        {
            _downItem = it;
            _downContainer = c;
            _downPos = e.GetPosition(Strip);
        }
    }

    void Strip_Move(object sender, MouseEventArgs e)
    {
        if (_downItem == null || _downContainer == null || e.LeftButton != MouseButtonState.Pressed) return;

        double dx = e.GetPosition(Strip).X - _downPos.X;
        if (!_dragging)
        {
            if (Math.Abs(dx) < DragThreshold) return;
            BeginDrag();
            if (!_dragging) return;
        }
        UpdateDrag(dx);
        e.Handled = true;
    }

    void Strip_Up(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        var it = _downItem;
        bool was = _dragging;
        int to = _dragTo;
        EndDrag();
        _downItem = null; _downContainer = null;

        if (was && it != null)
        {
            _svc.MoveTo(it, to);      // grava a posição e fixa o app nela
            e.Handled = true;
        }
    }

    void Strip_LostCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) EndDrag();     // ex.: Alt+Tab no meio do arrastar: cancela sem mover
    }

    void BeginDrag()
    {
        _dragFrom = _svc.Items.IndexOf(_downItem!);
        if (_dragFrom < 1 || _svc.Items.Count < 2) return;

        var c0 = Strip.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
        var c1 = Strip.ItemContainerGenerator.ContainerFromIndex(1) as FrameworkElement;
        if (c0 == null || c1 == null) return;

        _left0 = c0.TranslatePoint(new Point(0, 0), Strip).X;
        _slot = c1.TranslatePoint(new Point(0, 0), Strip).X - _left0;
        if (_slot < 8) return;

        _dragging = true;
        _dragTo = _dragFrom;
        Strip.CaptureMouse();                      // o botão perde o clique: soltar não "abre" o app
        Mouse.OverrideCursor = Cursors.SizeWE;
        Panel.SetZIndex(_downContainer!, 10);
    }

    void UpdateDrag(double dx)
    {
        int n = _svc.Items.Count;

        // o ícone arrastado segue o mouse, mas não sai da pílula nem passa por cima do Iniciar
        double minDx = (1 - _dragFrom) * _slot, maxDx = (n - 1 - _dragFrom) * _slot;
        SetShift(_downContainer!, Math.Clamp(dx, minDx, maxDx), animate: false);

        double center = _left0 + _dragFrom * _slot + _slot / 2 + dx;
        int to = Math.Clamp((int)Math.Floor((center - _left0) / _slot), 1, n - 1);
        if (to == _dragTo) return;
        _dragTo = to;

        // os vizinhos se afastam para abrir o espaço
        for (int i = 0; i < n; i++)
        {
            if (i == _dragFrom) continue;
            if (Strip.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;

            double shift = 0;
            if (_dragFrom < _dragTo && i > _dragFrom && i <= _dragTo) shift = -_slot;
            else if (_dragFrom > _dragTo && i >= _dragTo && i < _dragFrom) shift = _slot;
            SetShift(c, shift, animate: true);
        }
    }

    void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Mouse.OverrideCursor = null;

        for (int i = 0; i < _svc.Items.Count; i++)
        {
            if (Strip.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            c.RenderTransform = Transform.Identity;
            Panel.SetZIndex(c, 0);
        }
        if (Strip.IsMouseCaptured) Strip.ReleaseMouseCapture();
    }

    static void SetShift(FrameworkElement c, double x, bool animate)
    {
        var t = c.RenderTransform as TranslateTransform;
        if (t == null || t.IsFrozen) { t = new TranslateTransform(); c.RenderTransform = t; }

        if (animate)
            t.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(x, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuadraticEase() });
        else
        {
            t.BeginAnimation(TranslateTransform.XProperty, null);
            t.X = x;
        }
    }

    // ------------------------------------------------------------------
    static DockItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DockItem;

    void Item_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } it)
        {
            // Feedback visual estilo Dock do macOS: o ícone pulsa/salta ao abrir,
            // restaurar ou minimizar. A animação da janela em si é gerenciada pelo Windows.
            if (sender is FrameworkElement element) AnimateDockIcon(element);
            _svc.Click(it);
            _svc.Refresh();
        }
    }

    static void AnimateDockIcon(FrameworkElement element)
    {
        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        element.RenderTransformOrigin = new Point(0.5, 0.85);
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(430),
            FillBehavior = FillBehavior.Stop
        };
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(-9, KeyTime.FromPercent(0.22),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.52),
            new BounceEase { Bounces = 1, Bounciness = 1.7, EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(-2, KeyTime.FromPercent(0.76),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        transform.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    // clique do meio: abre outra janela do app
    void Item_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        if (ItemOf(sender) is { IsStart: false } it) { _svc.Launch(it); e.Handled = true; }
    }

    void Item_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemOf(sender) is not { } it) return;
        if (it.IsStart) { StartOptions(sender, e); return; }

        var menu = new ContextMenu { PlacementTarget = sender as UIElement, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };

        if (!it.Running && it.ExePath != null)
            menu.Items.Add(Entry("Abrir", () => _svc.Launch(it)));
        else if (it.Running && it.ExePath != null)
            menu.Items.Add(Entry("Abrir nova janela", () => _svc.Launch(it)));

        if (it.ExePath != null)
        {
            int idx = _svc.Items.IndexOf(it), last = _svc.Items.Count - 1;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (idx > 1)    menu.Items.Add(Entry("◀  Mover para a esquerda", () => _svc.Nudge(it, -1)));
            if (idx < last) menu.Items.Add(Entry("▶  Mover para a direita", () => _svc.Nudge(it, +1)));
            if (idx > 1)    menu.Items.Add(Entry("Mover para o início", () => _svc.MoveTo(it, 1)));
            if (idx < last) menu.Items.Add(Entry("Mover para o fim", () => _svc.MoveTo(it, last)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry(it.Pinned ? "Desafixar do dock" : "Fixar no dock", () => _svc.TogglePin(it)));
        }

        if (it.Running)
            menu.Items.Add(Entry(it.Windows.Count > 1 ? "Fechar todas as janelas" : "Fechar janela", () => _svc.CloseWindows(it)));

        if (menu.Items.Count > 0) menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Botão direito no Iniciar: os atalhos mais usados do Win+X.</summary>
    static void StartOptions(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        static void Run(string what)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what) { UseShellExecute = true }); } catch { }
        }
        var menu = new ContextMenu { PlacementTarget = sender as UIElement, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(Entry("Gerenciador de Tarefas", () => Run("taskmgr.exe")));
        menu.Items.Add(Entry("Configurações do Windows", () => Run("ms-settings:")));
        menu.Items.Add(Entry("Explorador de Arquivos", () => Run("explorer.exe")));
        menu.Items.Add(Entry("Aplicativos instalados", () => Run("ms-settings:appsfeatures")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Abrir o Iniciar original do Windows", DockService.OpenWindowsStart));
        menu.IsOpen = true;
    }

    static MenuItem Entry(string text, Action action)
    {
        var mi = new MenuItem { Header = text };
        mi.Click += (_, _) => action();
        return mi;
    }
}
