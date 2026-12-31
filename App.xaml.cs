using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using ClaudeIsland.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ClaudeIsland;

public partial class App : Application
{
    public static bool Exiting { get; private set; }

    Mutex? _mutex;
    Forms.NotifyIcon? _tray;
    MainWindow? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "ClaudeIsland.exe --sair": fecha a ilha aberta do jeito certo, devolvendo a barra do Windows (usado pelo instalador)
        if (Array.IndexOf(e.Args, "--sair") >= 0)
        {
            try { using var ev = EventWaitHandle.OpenExisting(ExitEvent); ev.Set(); } catch { }
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "ClaudeIsland.SingleInstance", out bool created);
        if (!created) { Shutdown(); return; }

        // Português do Brasil em datas, números e bindings
        var pt = new CultureInfo("pt-BR");
        CultureInfo.DefaultThreadCurrentCulture = pt;
        CultureInfo.DefaultThreadCurrentUICulture = pt;
        Thread.CurrentThread.CurrentCulture = pt;
        Thread.CurrentThread.CurrentUICulture = pt;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("pt-BR")));

        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                File.AppendAllText(Path.Combine(AppSettings.Dir, "erro.log"), $"{DateTime.Now:s}\n{args.Exception}\n\n");
            }
            catch { }
            args.Handled = true;
        };

        Hub.Init();
        _main = new MainWindow();
        _main.Show();
        CreateTray();
        _exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEvent);
        ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, true);
        Hub.Dock.Apply();                                    // dock opcional (desligado por padrão)
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Hub.Dock.Shutdown();   // devolve a barra do Windows se fechar
    }

    const string ExitEvent = "ClaudeIsland.Sair";
    EventWaitHandle? _exit;

    void Quit()
    {
        Exiting = true;
        if (_tray != null) _tray.Visible = false;
        Shutdown();
    }

    void CreateTray()
    {
        _tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Claude Island", Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Visibilidade: automática (some quando há app aberto)", null, (_, _) => SetMode(HideMode.Auto));
        menu.Items.Add("Visibilidade: sempre visível", null, (_, _) => SetMode(HideMode.AlwaysVisible));
        menu.Items.Add("Visibilidade: sempre escondida (só no mouse)", null, (_, _) => SetMode(HideMode.AlwaysHidden));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Sair", null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
    }

    static void SetMode(HideMode m)
    {
        Hub.Settings.HideMode = m;
        Hub.Settings.Save();
    }

    /// <summary>Ícone da bandeja: o logo do Claude.</summary>
    static Drawing.Icon MakeIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            using var src = GetResourceStream(new Uri("/ClaudeIsland;component/Resources/claude.png", UriKind.Relative)).Stream;
            using var logo = Drawing.Image.FromStream(src);
            g.DrawImage(logo, 1, 1, 30, 30);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Hub.Dock?.Shutdown();
        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
