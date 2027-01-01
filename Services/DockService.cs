using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClaudeIsland.Services;

/// <summary>Um ícone do dock: um app aberto (com uma ou mais janelas), um app fixado, ou o botão Iniciar.</summary>
public sealed class DockItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    string _title = "";
    ImageSource? _icon;
    bool _running, _active, _pinned;

    public string Key { get; }
    public bool IsStart { get; init; }
    public string? ExePath { get; set; }
    public List<IntPtr> Windows { get; set; } = new();

    public string Title { get => _title; set => Set(ref _title, value); }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    public bool Running { get => _running; set => Set(ref _running, value); }
    public bool Active { get => _active; set => Set(ref _active, value); }
    public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    /// <summary>Falso enquanto o ícone é provisório (app da Store ainda sem o ícone real).</summary>
    public bool IconFinal { get; set; }

    public DockItem(string key) { Key = key; }
}

/// <summary>
/// Dock pequeno e centralizado (estilo Windows 11 / macOS): lista os apps abertos e fixados,
/// ativa/minimiza janelas e, se quiser, esconde a barra de tarefas do Windows.
/// </summary>
internal sealed class DockService
{
    // ------------------------------------------------------------------
    static class D
    {
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string? title);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint size);
    }

    const uint GW_OWNER = 4;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const uint WM_CLOSE = 0x0010, WM_GETICON = 0x007F;

    static readonly HashSet<string> BadClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow"
    };

    // ------------------------------------------------------------------
    // ------------------------------------------------------------------
    //  Ícone correto de apps da Store / UWP (WhatsApp, Configurações...)
    //  Pega o AppUserModelID da janela e pede o ícone ao shell (shell:AppsFolder\<AUMID>).
    // ------------------------------------------------------------------
    static class AppIcons
    {
        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx; public int cy; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, uint flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll")]
        static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore ppv);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint len, StringBuilder sb);

        // Log de diagnóstico: %TEMP%\ClaudeIsland_icons.log
        static readonly string LogPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ClaudeIsland_icons.log");
        public static void Log(string s)
        {
            try
            {
                var fi = new System.IO.FileInfo(LogPath);
                if (fi.Exists && fi.Length > 200_000) fi.Delete();
                System.IO.File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " " + s + "\n");
            }
            catch { }
        }

        /// <summary>AUMID do processo (apps empacotados: WinUI/UWP/Win32 da Store, ex.: WhatsApp).</summary>
        static string? ProcessAumid(uint pid)
        {
            if (pid == 0) return null;
            var h = D.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(260);
                uint len = (uint)sb.Capacity;
                int rc = GetApplicationUserModelId(h, ref len, sb);
                return rc == 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            catch { return null; }
            finally { D.CloseHandle(h); }
        }

        /// <summary>AUMID gravado na própria janela (ex.: janelas do ApplicationFrameHost).</summary>
        static string? PropertyAumid(IntPtr hwnd)
        {
            IPropertyStore? store = null;
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null) return null;
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                if (store.GetValue(ref key, out var v) != 0) return null;
                try { return v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : null; }
                finally { PropVariantClear(ref v); }
            }
            catch { return null; }
            finally { if (store != null && Marshal.IsComObject(store)) Marshal.ReleaseComObject(store); }
        }

        public static string? AumidOf(IntPtr hwnd)
        {
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            string? a = null;
            string src = "";

            // 1) Janela do ApplicationFrameHost (Configurações...): o app real é o processo do CoreWindow filho
            var core = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core != IntPtr.Zero)
            {
                Native.GetWindowThreadProcessId(core, out uint cpid);
                if (cpid != pid) { a = ProcessAumid(cpid); src = "corewindow"; }
            }
            // 2) AUMID gravado na janela
            if (a == null) { a = PropertyAumid(hwnd); src = "janela"; }
            // 3) Processo empacotado (WhatsApp e outros apps WinUI)
            if (a == null) { a = ProcessAumid(pid); src = "processo"; }

            Log("aumid hwnd=" + hwnd + " pid=" + pid + " -> " + (a ?? "(nenhum)") + " [" + src + "]");
            return a;
        }

        /// <summary>
        /// Ícone "sem placa" que vem dentro do pacote. O shell do Windows 10 devolve o ícone
        /// minúsculo em cima de um quadrado colorido; a barra de tarefas usa este aqui.
        /// </summary>
        static ImageSource? UnplatedOf(string aumid)
        {
            try
            {
                int bang = aumid.IndexOf('!');
                if (bang < 0) return null;
                var pkg = new global::Windows.Management.Deployment.PackageManager()
                    .FindPackagesForUser("", aumid[..bang]).FirstOrDefault();
                if (pkg == null) return null;

                var root = pkg.InstalledLocation.Path;
                var app = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(root, "AppxManifest.xml"))
                    .Descendants().FirstOrDefault(e => e.Name.LocalName == "Application" && (string?)e.Attribute("Id") == aumid[(bang + 1)..]);
                var logo = (string?)app?.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("Square44x44Logo");
                if (string.IsNullOrEmpty(logo)) return null;

                var stem = System.IO.Path.Combine(root, System.IO.Path.ChangeExtension(logo, null));
                foreach (int size in new[] { 64, 72, 80, 96, 256, 48, 40, 32 })
                {
                    var file = $"{stem}.targetsize-{size}_altform-unplated.png";
                    if (!System.IO.File.Exists(file)) continue;
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.UriSource = new Uri(file);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch (Exception ex) { Log("UnplatedOf erro aumid=" + aumid + ": " + ex.Message); }
            return null;
        }

        public static ImageSource? IconOf(string aumid, int px)
        {
            if (UnplatedOf(aumid) is { } clean) return clean;

            object? obj = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, ref iid, out obj);
                if (obj is not IShellItemImageFactory f) { Log("sem IShellItemImageFactory para " + aumid); return null; }

                var size = new SIZE { cx = px, cy = px };
                int hr = f.GetImage(size, 0x4 /* SIIGBF_ICONONLY */, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) hr = f.GetImage(size, 0x0 /* RESIZETOFIT */, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) { Log("GetImage falhou hr=0x" + hr.ToString("X8") + " aumid=" + aumid); return null; }

                var src = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                Log("icone ok aumid=" + aumid);
                return src;
            }
            catch (Exception ex) { Log("IconOf erro aumid=" + aumid + ": " + ex.Message); return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
            }
        }
    }

    // ------------------------------------------------------------------
    //  Apps que mudam de pasta a cada atualização (WhatsApp, Claude, Discord...)
    //  O caminho do .exe leva a versão; fixado assim, o ícone sumia depois de atualizar.
    // ------------------------------------------------------------------
    static class AppPaths
    {
        static readonly Regex Pkg = new(@"\\WindowsApps\\([^\\_]+)_[^\\]*_([^\\_]+)\\(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Squirrel = new(@"^(.+)\\app-\d[^\\]*\\(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Dictionary<string, (string? Path, string? Aumid, DateTime Expires)> Cache = new();

        public static bool IsPackaged(string exe) => Pkg.IsMatch(exe);

        /// <summary>Identidade do app sem a versão: a mesma antes e depois de atualizar.</summary>
        public static string KeyOf(string exe)
        {
            var m = Pkg.Match(exe);
            if (m.Success) return $"pkg:{m.Groups[1].Value}_{m.Groups[2].Value}\\{m.Groups[3].Value}".ToLowerInvariant();
            m = Squirrel.Match(exe);
            if (m.Success) return $"{m.Groups[1].Value}\\app-*\\{m.Groups[2].Value}".ToLowerInvariant();
            if (UpdaterTarget(exe) is { } real) return KeyOf(real);
            return exe.ToLowerInvariant();
        }

        /// <summary>Caminho atual do app (null = não está mais instalado) e o AUMID, se for app da Store.</summary>
        public static (string? Path, string? Aumid) Resolve(string exe)
        {
            var now = DateTime.UtcNow;
            if (Cache.TryGetValue(exe, out var c) && c.Expires > now) return (c.Path, c.Aumid);
            string? path = null, aumid = null;
            try { (path, aumid) = Find(exe); } catch { }
            Cache[exe] = (path, aumid, now.AddSeconds(30));
            return (path, aumid);
        }

        static (string?, string?) Find(string exe)
        {
            var m = Pkg.Match(exe);
            if (m.Success)
            {
                var family = m.Groups[1].Value + "_" + m.Groups[2].Value;
                foreach (var p in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser("", family))
                {
                    var entries = p.GetAppListEntries();
                    return (System.IO.Path.Combine(p.InstalledLocation.Path, m.Groups[3].Value),
                            entries.Count == 1 ? entries[0].AppUserModelId : null);
                }
                return (null, null);
            }

            if (UpdaterTarget(exe) is { } real) return (real, null);
            m = Squirrel.Match(exe);
            if (m.Success && Newest(m.Groups[1].Value, m.Groups[2].Value) is { } newest) return (newest, null);
            return (System.IO.File.Exists(exe) ? exe : null, null);
        }

        /// <summary>Nome do app da Store ("WhatsApp" em vez de "WhatsApp.Root").</summary>
        public static string? StoreName(string exe)
        {
            var m = Pkg.Match(exe);
            if (!m.Success) return null;
            try
            {
                var pkg = new global::Windows.Management.Deployment.PackageManager()
                    .FindPackagesForUser("", m.Groups[1].Value + "_" + m.Groups[2].Value).FirstOrDefault();
                var name = pkg?.DisplayName;
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch { return null; }
        }

        /// <summary>O atalho do Discord aponta para "Update.exe"; o app de verdade está em app-X\Discord.exe.</summary>
        static string? UpdaterTarget(string exe)
        {
            if (!exe.EndsWith("\\Update.exe", StringComparison.OrdinalIgnoreCase)) return null;
            var dir = System.IO.Path.GetDirectoryName(exe);
            return string.IsNullOrEmpty(dir) ? null : Newest(dir, System.IO.Path.GetFileName(dir) + ".exe");
        }

        static string? Newest(string root, string rel)
        {
            if (!System.IO.Directory.Exists(root)) return null;
            return System.IO.Directory.GetDirectories(root, "app-*")
                .OrderByDescending(d => Version.TryParse(System.IO.Path.GetFileName(d)[4..].Split('-')[0], out var v) ? v : new Version(0, 0))
                .Select(d => System.IO.Path.Combine(d, rel))
                .FirstOrDefault(System.IO.File.Exists);
        }
    }

    static bool SameApp(string a, string b) => AppPaths.KeyOf(a) == AppPaths.KeyOf(b);

    public ObservableCollection<DockItem> Items { get; } = new();

    /// <summary>Verdadeiro quando um app está em tela cheia (jogo, vídeo): o dock se esconde.</summary>
    public bool FullscreenActive { get; private set; }

    readonly uint _ownPid = (uint)Environment.ProcessId;
    readonly DockItem _start = new("__start") { IsStart = true, Title = "Iniciar" };
    readonly Dictionary<string, DockItem> _byKey = new();
    readonly List<string> _order = new();                               // ordem de aparição dos não fixados
    readonly Dictionary<uint, (string? Path, DateTime Expires)> _paths = new();
    readonly Dictionary<string, ImageSource?> _icons = new();
    readonly Dictionary<string, int> _iconTries = new();
    readonly Dictionary<string, string> _names = new();
    DockWindow? _win;
    bool _taskbarHiddenByUs;

    // ------------------------------------------------------------------
    //  Ligar / desligar
    // ------------------------------------------------------------------
    public void Apply()
    {
        var s = Hub.Settings;
        if (s.DockEnabled)
        {
            if (_win == null)
            {
                _win = new DockWindow(this);
                _win.Show();
            }
            _win.Begin();

            if (s.DockHideTaskbar) HideWindowsTaskbar(); else RestoreWindowsTaskbar();
            if (!s.DockSeeded)                       // primeira vez neste PC: traz os apps fixados na barra do Windows
            {
                s.DockSeeded = true;
                if (s.DockPinned.Count == 0) ImportTaskbarPins();
                s.Save();
            }
            Hub.Start.Apply();
        }
        else
        {
            Hub.Start.Shutdown();
            if (_win != null) { _win.Close(); _win = null; }
            Items.Clear(); _byKey.Clear(); _order.Clear(); _icons.Clear(); _iconTries.Clear(); _paths.Clear();
            RestoreWindowsTaskbar();
        }
    }

    public void Shutdown()
    {
        Hub.Start.Shutdown();
        try { _win?.Close(); } catch { }
        _win = null;
        RestoreWindowsTaskbar();
    }

    // ------------------------------------------------------------------
    //  Barra de tarefas do Windows
    // ------------------------------------------------------------------
    public void HideWindowsTaskbar()
    {
        var h = D.FindWindow("Shell_TrayWnd", null);
        if (h == IntPtr.Zero) return;

        var data = new Native.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = h
        };

        // Guarda o estado original da barra apenas uma vez, inclusive entre reinícios.
        if (!Hub.Settings.DockAppBarStateCaptured)
        {
            Hub.Settings.DockOriginalAppBarState = Native.SHAppBarMessage(Native.ABM_GETSTATE, ref data).ToUInt32();
            Hub.Settings.DockAppBarStateCaptured = true;
            Hub.Settings.Save();
        }

        // Usa o mecanismo nativo de auto-ocultação. Assim o Windows libera a área
        // ocupada pela taskbar para que janelas maximizadas usem toda a altura.
        uint targetState = Hub.Settings.DockOriginalAppBarState | Native.ABS_AUTOHIDE;
        data.lParam = new IntPtr((int)targetState);
        Native.SHAppBarMessage(Native.ABM_SETSTATE, ref data);

        // A auto-ocultação libera a área de trabalho, mas o Windows ainda faz a barra "subir"
        // quando o mouse encosta na base da tela — e ela aparecia por cima do dock.
        // Escondendo também a janela da barra, ela não aparece mais.
        Native.ShowWindow(h, Native.SW_HIDE);

        if (!_taskbarHiddenByUs || !Hub.Settings.DockTaskbarHidden)
        {
            _taskbarHiddenByUs = true;
            Hub.Settings.DockTaskbarHidden = true;
            Hub.Settings.Save();
        }
    }

    public void RestoreWindowsTaskbar()
    {
        if (!_taskbarHiddenByUs && !Hub.Settings.DockTaskbarHidden && !Hub.Settings.DockAppBarStateCaptured) return;

        var h = D.FindWindow("Shell_TrayWnd", null);
        if (h != IntPtr.Zero)
        {
            Native.ShowWindow(h, 5 /* SW_SHOW */);

            if (Hub.Settings.DockAppBarStateCaptured)
            {
                var data = new Native.APPBARDATA
                {
                    cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(),
                    hWnd = h,
                    lParam = new IntPtr((int)Hub.Settings.DockOriginalAppBarState)
                };
                Native.SHAppBarMessage(Native.ABM_SETSTATE, ref data);
            }
        }

        _taskbarHiddenByUs = false;
        Hub.Settings.DockTaskbarHidden = false;
        Hub.Settings.DockAppBarStateCaptured = false;
        Hub.Settings.DockOriginalAppBarState = 0;
        Hub.Settings.Save();
    }

    /// <summary>Reaplica a auto-ocultação nativa caso o Explorer reinicie ou altere o estado.</summary>
    public void KeepTaskbarHidden()
    {
        if (!Hub.Settings.DockHideTaskbar) return;

        var h = D.FindWindow("Shell_TrayWnd", null);
        if (h == IntPtr.Zero) return;

        if (!Hub.Settings.DockAppBarStateCaptured)
        {
            HideWindowsTaskbar();
            return;
        }

        var data = new Native.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = h
        };
        uint currentState = Native.SHAppBarMessage(Native.ABM_GETSTATE, ref data).ToUInt32();
        uint targetState = Hub.Settings.DockOriginalAppBarState | Native.ABS_AUTOHIDE;

        if ((currentState & Native.ABS_AUTOHIDE) == 0)
        {
            data.lParam = new IntPtr((int)targetState);
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref data);
        }

        if (Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_HIDE);
    }

    /// <summary>Verificação leve (chamada várias vezes por segundo): se o Windows mostrou a barra, esconde de novo.</summary>
    public void EnsureTaskbarHidden()
    {
        if (!Hub.Settings.DockHideTaskbar || !Hub.Settings.DockAppBarStateCaptured) return;
        var h = D.FindWindow("Shell_TrayWnd", null);
        if (h != IntPtr.Zero && Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_HIDE);
    }

    // ------------------------------------------------------------------
    //  Lista de janelas -> itens do dock
    // ------------------------------------------------------------------
    sealed class Group
    {
        public string Key = "", Title = "";
        public string? Exe;
        public List<IntPtr> Wins = new();
    }

    int _seenHash, _skipped;

    /// <param name="force">Falso = só remonta se as janelas mudaram (ou a cada ~10 s, para ícones e apps desinstalados).</param>
    public void Refresh(bool force = true)
    {
        var fg = D.GetForegroundWindow();
        FullscreenActive = IsFullscreen(fg);

        var groups = new Dictionary<string, Group>();
        var seen = new List<string>();
        var hash = new HashCode();
        hash.Add(fg);

        Native.EnumWindows((h, _) =>
        {
            if (!IsAppWindow(h, out uint pid)) return true;

            var exe = PathOf(pid);
            var title = TitleOf(h);
            hash.Add(h);
            hash.Add(title);
            string key;
            bool uwp = exe != null && exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
            if (uwp) key = "uwp:" + title.ToLowerInvariant();
            else if (exe != null) key = AppPaths.KeyOf(exe);
            else key = "pid:" + pid;

            if (!groups.TryGetValue(key, out var g))
            {
                groups[key] = g = new Group { Key = key, Title = title, Exe = (uwp || exe == null) ? null : exe };
                seen.Add(key);
            }
            g.Wins.Add(h);
            return true;
        }, IntPtr.Zero);

        int now = hash.ToHashCode();
        if (!force && now == _seenHash && ++_skipped < 12) return;
        _seenHash = now;
        _skipped = 0;

        // ---- monta a lista desejada: Iniciar, fixados, depois os outros em ordem de aparição
        var desired = new List<DockItem> { _start };
        var used = new HashSet<string>();

        foreach (var pinned in Hub.Settings.DockPinned.ToList())
        {
            var key = AppPaths.KeyOf(pinned);
            if (used.Contains(key)) continue;        // versão antiga do mesmo app
            groups.TryGetValue(key, out var g);
            var path = g?.Exe ?? AppPaths.Resolve(pinned).Path;
            // desinstalado: não mostra um espaço vazio (continua salvo e volta se for reinstalado)
            if (path == null || (g == null && !AppPaths.IsPackaged(path) && !System.IO.File.Exists(path))) continue;
            used.Add(key);
            desired.Add(Fill(key, path, g, true, fg));
        }

        _order.RemoveAll(k => !groups.ContainsKey(k) || used.Contains(k));
        foreach (var k in seen) if (!used.Contains(k) && !_order.Contains(k)) _order.Add(k);
        foreach (var k in _order)
        {
            used.Add(k);
            var g = groups[k];
            desired.Add(Fill(k, g.Exe, g, false, fg));
        }

        // ---- sincroniza a coleção com o mínimo de mudanças (evita piscar)
        for (int i = 0; i < desired.Count; i++)
        {
            var d = desired[i];
            if (i < Items.Count && ReferenceEquals(Items[i], d)) continue;
            int old = Items.IndexOf(d);
            if (old >= 0) Items.Move(old, i); else Items.Insert(i, d);
        }
        while (Items.Count > desired.Count) Items.RemoveAt(Items.Count - 1);

        foreach (var k in _byKey.Keys.Where(k => !used.Contains(k)).ToList()) _byKey.Remove(k);
    }

    DockItem Fill(string key, string? exe, Group? g, bool pinned, IntPtr fg)
    {
        if (!_byKey.TryGetValue(key, out var it)) _byKey[key] = it = new DockItem(key);

        it.Pinned = pinned;
        it.ExePath = g?.Exe ?? exe;
        it.Windows = g?.Wins ?? new List<IntPtr>();
        it.Running = g != null;
        it.Active = g != null && g.Wins.Contains(fg);

        string name = NameFor(it.ExePath, g?.Title);
        it.Title = (g != null && g.Wins.Count > 1) ? $"{name} — {g.Wins.Count} janelas" : name;

        if (it.Icon == null || (!it.IconFinal && g != null))
        {
            var ic = IconFor(key, it.ExePath, g?.Wins.FirstOrDefault() ?? IntPtr.Zero, out bool final);
            if (ic != null) it.Icon = ic;
            it.IconFinal = final;
        }
        return it;
    }

    // ------------------------------------------------------------------
    bool IsAppWindow(IntPtr h, out uint pid)
    {
        pid = 0;
        if (!Native.IsWindowVisible(h)) return false;
        if (D.GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;

        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        bool appWin = (ex & Native.WS_EX_APPWINDOW) != 0;
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWin) return false;
        if ((ex & WS_EX_NOACTIVATE) != 0 && !appWin) return false;

        Native.GetWindowThreadProcessId(h, out pid);
        if (pid == _ownPid) return false;

        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (D.GetWindowTextLength(h) == 0) return false;

        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, sb.Capacity);
        return !BadClasses.Contains(sb.ToString());
    }

    /// <summary>
    /// Tela cheia de verdade (jogo, vídeo em F11, apresentação). Uma janela apenas MAXIMIZADA
    /// não conta: com a barra do Windows em auto-ocultar ela cobre a tela toda, e antes isso
    /// era confundido com tela cheia e o dock sumia.
    /// </summary>
    public static bool IsFullscreenNow() => IsFullscreen(D.GetForegroundWindow());

    static bool IsFullscreen(IntPtr fg)
    {
        if (fg == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;

        var sb = new StringBuilder(64);
        Native.GetClassName(fg, sb, sb.Capacity);
        if (BadClasses.Contains(sb.ToString())) return false;

        if (!Native.GetWindowRect(fg, out var r)) return false;
        int sw = Native.GetSystemMetrics(0), sh = Native.GetSystemMetrics(1);
        bool coversScreen = r.Left <= 0 && r.Top <= 0 && r.Right >= sw && r.Bottom >= sh;
        if (!coversScreen) return false;

        // Janela com barra de título (maximizada normal) NUNCA é tela cheia.
        int style = Native.GetWindowLong(fg, Native.GWL_STYLE);
        bool hasCaption = (style & Native.WS_CAPTION) == Native.WS_CAPTION;
        if (hasCaption) return false;

        // 1) Sinal oficial do Windows: app em tela cheia deixa o estado BUSY / D3D / apresentação.
        try
        {
            if (Native.SHQueryUserNotificationState(out int state) == 0 &&
                (state == Native.QUNS_BUSY || state == Native.QUNS_RUNNING_D3D_FULL_SCREEN ||
                 state == Native.QUNS_PRESENTATION_MODE))
                return true;
        }
        catch { }

        // 2) Reserva: sem barra de título e não maximizada (jogos em janela sem borda etc.).
        bool maximized = (style & Native.WS_MAXIMIZE) != 0;
        return !maximized;
    }

    static string TitleOf(IntPtr h)
    {
        int n = D.GetWindowTextLength(h);
        if (n <= 0) return "";
        var sb = new StringBuilder(n + 1);
        D.GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    string? PathOf(uint pid)
    {
        var now = DateTime.UtcNow;
        if (_paths.TryGetValue(pid, out var c) && c.Expires > now) return c.Path;

        string? path = null;
        var h = D.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (D.QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
            }
            finally { D.CloseHandle(h); }
        }
        if (_paths.Count > 200) _paths.Clear();
        _paths[pid] = (path, now.AddMinutes(1));
        return path;
    }

    string NameFor(string? exe, string? windowTitle)
    {
        if (exe == null) return string.IsNullOrWhiteSpace(windowTitle) ? "App" : windowTitle;
        if (_names.TryGetValue(exe, out var n)) return n;
        if (AppPaths.StoreName(exe) is { } store) return _names[exe] = store;
        try
        {
            var d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            n = string.IsNullOrWhiteSpace(d) ? System.IO.Path.GetFileNameWithoutExtension(exe) : d.Trim();
        }
        catch { n = System.IO.Path.GetFileNameWithoutExtension(exe); }
        return _names[exe] = n;
    }

    ImageSource? IconFor(string key, string? exe, IntPtr win, out bool final)
    {
        final = true;
        if (_icons.TryGetValue(key, out var cached) && cached != null) return cached;

        // Apps da Store / UWP (WhatsApp, Configurações...): o .exe não tem o ícone certo, então pede ao
        // shell pelo AUMID: o do pacote instalado (vale com o app fechado) ou o da janela.
        bool packaged = string.IsNullOrEmpty(exe) || AppPaths.IsPackaged(exe);
        if (packaged)
        {
            int n = _iconTries.TryGetValue(key, out var t) ? t : 0;
            if (n < 10)
            {
                _iconTries[key] = n + 1;
                var aumid = string.IsNullOrEmpty(exe) ? null : AppPaths.Resolve(exe).Aumid;
                if (aumid == null && win != IntPtr.Zero) aumid = AppIcons.AumidOf(win);
                var ai = string.IsNullOrEmpty(aumid) ? null : AppIcons.IconOf(aumid, 64);
                if (ai != null) { _icons[key] = ai; return ai; }
                AppIcons.Log("sem icone key=" + key + " tentativa=" + (n + 1));
                final = false;
            }
        }
        ImageSource? icon = null;
        try
        {
            if (!string.IsNullOrEmpty(exe) && System.IO.File.Exists(exe))
            {
                using var ic = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (ic != null)
                    icon = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(40, 40));
            }
        }
        catch { }

        if (icon == null && win != IntPtr.Zero)
        {
            try
            {
                // sem caminho: pede o ícone à própria janela (ICON_BIG = 1)
                D.SendMessageTimeout(win, WM_GETICON, (IntPtr)1, IntPtr.Zero, 0x2 /* ABORTIFHUNG */, 120, out var hicon);
                if (hicon != IntPtr.Zero)
                    icon = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(40, 40));
            }
            catch { }
        }

        if (icon == null && final)                   // nunca deixa um espaço vazio: ícone genérico de app
        {
            try
            {
                icon = Imaging.CreateBitmapSourceFromHIcon(System.Drawing.SystemIcons.Application.Handle, Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(40, 40));
            }
            catch { }
        }

        icon?.Freeze();
        if (final) _icons[key] = icon;
        return icon;
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Importa atalhos da pasta de apps fixados do Windows. A ordem visual
    /// exata da taskbar não é exposta por uma API pública documentada; usamos
    /// ordem alfabética como aproximação.
    /// </summary>
    public int ImportTaskbarPins()
    {
        string folder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        if (!System.IO.Directory.Exists(folder)) return 0;

        object? shellObj = null;
        int added = 0;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return 0;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj == null) return 0;
            dynamic shell = shellObj;

            var imported = new List<string>();
            foreach (var file in System.IO.Directory.GetFiles(folder, "*.lnk")
                         .OrderBy(f => System.IO.Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase))
            {
                object? shortcutObj = null;
                try
                {
                    dynamic shortcut = shell.CreateShortcut(file);
                    shortcutObj = shortcut;
                    string target = (string)shortcut.TargetPath;
                    if (!string.IsNullOrWhiteSpace(target) && System.IO.File.Exists(target) &&
                        string.Equals(System.IO.Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase))
                        imported.Add(target);
                }
                catch { }
                finally
                {
                    if (shortcutObj != null && System.Runtime.InteropServices.Marshal.IsComObject(shortcutObj))
                        System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcutObj);
                }
            }

            foreach (var target in imported)
            {
                if (Hub.Settings.DockPinned.Any(p => SameApp(p, target)))
                    continue;
                Hub.Settings.DockPinned.Add(target);
                added++;
            }
            if (added > 0)
            {
                Hub.Settings.Save();
                Refresh();
            }
        }
        catch { }
        finally
        {
            if (shellObj != null && System.Runtime.InteropServices.Marshal.IsComObject(shellObj))
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shellObj);
        }
        return added;
    }

    //  Ações
    // ------------------------------------------------------------------
    public void Click(DockItem it)
    {
        if (it.IsStart) { Hub.Start.ButtonClicked(); return; }

        if (!it.Running || it.Windows.Count == 0) { Launch(it); return; }

        var fg = D.GetForegroundWindow();
        int idx = it.Windows.IndexOf(fg);
        if (idx >= 0)
        {
            if (it.Windows.Count == 1) Native.ShowWindow(fg, 6 /* SW_MINIMIZE */);
            else Focus(it.Windows[(idx + 1) % it.Windows.Count]);     // vários: passa para a próxima janela do app
        }
        else Focus(it.Windows[0]);
    }

    static void Focus(IntPtr h)
    {
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /* SW_RESTORE */);
        D.SetForegroundWindow(h);
    }

    public void Launch(DockItem it)
    {
        if (string.IsNullOrEmpty(it.ExePath)) return;
        try
        {
            var (path, aumid) = AppPaths.Resolve(it.ExePath);
            if (aumid != null) Process.Start("explorer.exe", "shell:AppsFolder\\" + aumid);
            else Process.Start(new ProcessStartInfo(path ?? it.ExePath) { UseShellExecute = true });
        }
        catch { }
    }

    public void CloseWindows(DockItem it)
    {
        foreach (var h in it.Windows) D.PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public void TogglePin(DockItem it)
    {
        if (string.IsNullOrEmpty(it.ExePath)) return;
        var list = Hub.Settings.DockPinned;
        if (list.RemoveAll(p => SameApp(p, it.ExePath)) == 0) list.Add(it.ExePath);   // tira também versões antigas
        Hub.Settings.Save();
        Refresh();
    }

    /// <summary>
    /// Coloca o app na posição <paramref name="index"/> do dock (0 = botão Iniciar, o primeiro app é 1)
    /// e o fixa ali: a ordem fica salva em DockPinned e o app mantém o lugar mesmo fechado.
    /// Um app aberto que ainda não estava fixado é fixado ao ser movido.
    /// </summary>
    public void MoveTo(DockItem it, int index)
    {
        if (it.IsStart || string.IsNullOrEmpty(it.ExePath)) return;

        var list = Hub.Settings.DockPinned;
        // Quem vai ficar logo depois dele? A lista salva pode ter itens que não aparecem no dock
        // (desinstalados, versões antigas), então a posição é achada pelo vizinho, não pelo número.
        var rest = Items.Where(x => !x.IsStart && !ReferenceEquals(x, it)).ToList();
        int at = Math.Max(0, index - 1);
        var next = at < rest.Count && rest[at].Pinned ? rest[at] : null;

        list.RemoveAll(p => SameApp(p, it.ExePath));
        int slot = next == null ? -1 : list.FindIndex(p => AppPaths.KeyOf(p) == next.Key);
        list.Insert(slot < 0 ? list.Count : slot, it.ExePath);
        Hub.Settings.Save();
        Refresh();
    }

    /// <summary>Move o app uma (ou mais) casas para a esquerda (delta &lt; 0) ou direita (delta &gt; 0) e o fixa.</summary>
    public void Nudge(DockItem it, int delta)
    {
        int i = Items.IndexOf(it);
        if (i < 1) return;
        MoveTo(it, Math.Clamp(i + delta, 1, Items.Count - 1));
    }

    /// <summary>Marca as teclas que a própria ilha simula, para o menu Iniciar novo não reagir a elas.</summary>
    public static readonly UIntPtr OwnKey = new(0x49534C41);

    /// <summary>Abre o menu Iniciar original do Windows (simula a tecla Windows).</summary>
    public static void OpenWindowsStart()
    {
        D.keybd_event(0x5B, 0, 1, OwnKey);
        D.keybd_event(0x5B, 0, 1 | 2, OwnKey);
    }

    // ---- usado pelo menu Iniciar da ilha ----
    public static string KeyOf(string exe) => AppPaths.KeyOf(exe);
    public static ImageSource? AppIcon(string aumid)
    {
        // Configurações só tem uma engrenagem minúscula em um quadrado grande: aproxima
        if (aumid.StartsWith("windows.immersivecontrolpanel", StringComparison.OrdinalIgnoreCase) &&
            AppIcons.IconOf(aumid, 256) is System.Windows.Media.Imaging.BitmapSource { PixelWidth: >= 128 } big)
        {
            int w = big.PixelWidth * 46 / 100;
            var crop = new System.Windows.Media.Imaging.CroppedBitmap(big, new Int32Rect((big.PixelWidth - w) / 2, (big.PixelHeight - w) / 2, w, w));
            crop.Freeze();
            return crop;
        }
        return AppIcons.IconOf(aumid, 64);
    }

    /// <summary>O .exe de um app da Store, a partir do AUMID.</summary>
    public static string? PackagedExe(string aumid)
    {
        try
        {
            int bang = aumid.IndexOf('!');
            var pkg = new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser("", aumid[..bang]).FirstOrDefault();
            if (pkg == null) return null;
            var root = pkg.InstalledLocation.Path;
            var exe = (string?)System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(root, "AppxManifest.xml")).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Application" && (string?)e.Attribute("Id") == aumid[(bang + 1)..])?.Attribute("Executable");
            return string.IsNullOrEmpty(exe) ? null : System.IO.Path.Combine(root, exe);
        }
        catch { return null; }
    }

    public bool IsRunning(string exe)
    {
        var key = AppPaths.KeyOf(exe);
        return Items.Any(i => i.Running && !i.IsStart && i.Key == key);
    }

    public bool IsPinned(string exe) => Hub.Settings.DockPinned.Any(p => SameApp(p, exe));

    public void TogglePin(string exe)
    {
        var list = Hub.Settings.DockPinned;
        if (list.RemoveAll(p => SameApp(p, exe)) == 0) list.Add(exe);
        Hub.Settings.Save();
        Refresh();
    }

    public IntPtr Handle => _win?.Handle ?? IntPtr.Zero;

    /// <summary>O menu abriu ou começou a fechar: o dock fica à vista e marca o botão Iniciar. Devolve onde o dock está.</summary>
    public Rect StartOpened(bool open)
    {
        _start.Running = _start.Active = open;
        return _win?.HoldFor(open) ?? new Rect(SystemParameters.PrimaryScreenWidth / 2 - 150, SystemParameters.PrimaryScreenHeight - 60, 300, 54);
    }

    /// <summary>A moldura do menu já está atrás do dock: o fundo passa a ser o dela.</summary>
    public void StartShown() => _win?.OwnBackground(false);

    /// <summary>O menu terminou de encolher: o dock volta a ter o próprio fundo.</summary>
    public void StartGone() => _win?.OwnBackground(true);
    /// <summary>Mantém o dock acima de outras janelas "sempre no topo".</summary>
    public static void ReassertTopmost(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }
}
