using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace ClaudeIsland.Services;

/// <summary>Um programa instalado, como aparece no menu Iniciar.</summary>
public sealed class StartApp : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public string Name { get; }
    public string Id { get; }                 // AUMID: serve para abrir, achar o ícone e guardar nos fixados
    public string Search { get; }             // nome sem acentos, para a busca
    /// <summary>O .exe (vazio em jogos da Steam e em alguns itens do Windows).</summary>
    public string? Exe { get; set; }

    ImageSource? _icon;
    bool _running;
    public ImageSource? Icon { get => _icon; set { _icon = value; Changed(nameof(Icon)); } }
    public bool Running { get => _running; set { if (_running != value) { _running = value; Changed(nameof(Running)); } } }

    public StartApp(string name, string id, string? exe) { Name = name; Id = id; Exe = exe; Search = StartMenuService.Plain(name); }
}

/// <summary>
/// O menu Iniciar da ilha: lista de programas, fixados, recentes e a tecla Windows.
/// Só funciona com o dock ligado; desligando, tudo volta ao menu original do Windows.
/// </summary>
internal sealed class StartMenuService
{
    public List<StartApp> Apps { get; private set; } = new();
    /// <summary>A lista mudou (carregou, ou um programa foi instalado/removido).</summary>
    public event Action? Changed;

    StartWindow? _win;
    bool _loading;
    DateTime _loadedAt = DateTime.MinValue;

    public bool IsOpen => _win?.IsOpen == true;
    static bool Enabled => Hub.Settings.DockEnabled && Hub.Settings.StartMenuEnabled;

    // ------------------------------------------------------------------
    //  Ligar / desligar
    // ------------------------------------------------------------------
    public void Apply()
    {
        if (Enabled) { WinKey.Start(OnWinKey); Load(4000); }
        else Shutdown();
    }

    public void Shutdown()
    {
        WinKey.Stop();
        try { _win?.Close(); } catch { }
        _win = null;
        Apps = new();
        _loadedAt = DateTime.MinValue;
    }

    static void OnWinKey() => Application.Current?.Dispatcher.BeginInvoke(() => Hub.Start.Toggle());

    bool? _openAtPress;

    /// <summary>O botão Iniciar foi apertado: guarda se o menu estava aberto (ele pode começar a fechar antes de soltar).</summary>
    public void ButtonPressed() => _openAtPress = IsOpen || _win?.JustLostFocus == true;

    /// <summary>Um clique abre, o seguinte fecha.</summary>
    public void ButtonClicked()
    {
        bool wasOpen = _openAtPress ?? IsOpen;
        _openAtPress = null;
        if (wasOpen) _win?.CloseMenu();
        else if (!IsOpen) Toggle();
    }

    public void Toggle()
    {
        if (!Enabled) { DockService.OpenWindowsStart(); return; }
        if (IsOpen) { _win!.CloseMenu(); return; }
        Load(0);
        foreach (var a in Apps) a.Running = a.Exe != null && Hub.Dock.IsRunning(a.Exe);
        _win ??= new StartWindow(this);
        _win.OpenMenu();
    }

    // ------------------------------------------------------------------
    //  Lista de programas (a mesma do Windows: shell:AppsFolder)
    // ------------------------------------------------------------------
    void Load(int delay)
    {
        if (_loading || (DateTime.UtcNow - _loadedAt).TotalSeconds < 60) return;
        _loading = true;
        var old = Apps.ToDictionary(a => a.Id, a => a);
        var first = Hub.Settings.StartPinned.Concat(Hub.Settings.StartRecent).ToHashSet();
        var ui = Application.Current.Dispatcher;
        var t = new Thread(() =>
        {
            try
            {
                if (delay > 0) Thread.Sleep(delay);
                var list = ReadApps(old);
                ui.Invoke(() =>
                {
                    bool same = list.Count == Apps.Count && list.All(a => old.TryGetValue(a.Id, out var o) && ReferenceEquals(o, a));
                    if (same) return;
                    Apps = list;
                    SeedPins();
                    foreach (var p in Hub.Settings.StartPinned) first.Add(p);
                    Changed?.Invoke();
                    if (_win == null && Enabled) { _win = new StartWindow(this); _win.Prepare(); }
                });
                // ícones: primeiro os que aparecem na tela inicial
                foreach (var a in list.Where(a => a.Icon == null).OrderByDescending(a => first.Contains(a.Id)).ToList())
                {
                    var icon = DockService.AppIcon(a.Id);
                    if (icon != null) ui.BeginInvoke(() => a.Icon = icon);
                }
                _loadedAt = DateTime.UtcNow;
            }
            catch { }
            finally { _loading = false; }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Lista de programas" };
        t.SetApartmentState(ApartmentState.STA);          // o shell do Windows exige
        t.Start();
    }

    static List<StartApp> ReadApps(Dictionary<string, StartApp> old)
    {
        var list = new List<StartApp>();
        var seen = new HashSet<string>();
        object shellObj = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        try
        {
            dynamic shell = shellObj;
            foreach (dynamic it in shell.NameSpace("shell:AppsFolder").Items())
            {
                string name = ((string)it.Name).Trim(), id = (string)it.Path;
                if (name.Length == 0 || id.Length == 0 || !seen.Add(id)) continue;
                if (old.TryGetValue(id, out var known) && known.Name == name) { list.Add(known); continue; }

                string target = it.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "";
                if (IsJunk(name, target)) continue;
                string? exe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;
                if (exe == null && id == "Microsoft.Windows.Explorer")
                    exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (exe == null && target.Length == 0 && id.Contains('!')) exe = DockService.PackagedExe(id);
                list.Add(new StartApp(name, id, exe));
            }
        }
        finally { Marshal.FinalReleaseComObject(shellObj); }
        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Desinstaladores, manuais e links de site não são programas.</summary>
    static bool IsJunk(string name, string target)
    {
        var n = Plain(name);
        if (n.StartsWith("desinstalar") || n.StartsWith("uninstall")) return true;
        if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true;
        return Path.GetExtension(target).ToLowerInvariant() is ".txt" or ".chm" or ".html" or ".htm" or ".pdf" or ".url" or ".rtf";
    }

    // ------------------------------------------------------------------
    //  Fixados e recentes
    // ------------------------------------------------------------------
    static readonly string[] Extras =
    {
        "Valve.Steam.Client", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        "Microsoft.Windows.Explorer", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
        "Microsoft.WindowsStore_8wekyb3d8bbwe!App"
    };

    /// <summary>Na primeira vez, os fixados começam com os apps que já estão no dock.</summary>
    void SeedPins()
    {
        var s = Hub.Settings;
        if (s.StartSeeded || Apps.Count == 0) return;
        var ids = new List<string>();
        foreach (var exe in s.DockPinned)
        {
            var key = DockService.KeyOf(exe);
            var file = Path.GetFileName(exe);
            var app = Apps.FirstOrDefault(a => a.Exe != null && DockService.KeyOf(a.Exe) == key)
                   ?? Apps.FirstOrDefault(a => a.Exe != null && string.Equals(Path.GetFileName(a.Exe), file, StringComparison.OrdinalIgnoreCase)
                                               && file.ToLowerInvariant() is not ("main.exe" or "update.exe"));
            if (app != null && !ids.Contains(app.Id)) ids.Add(app.Id);
        }
        foreach (var x in Extras) if (!ids.Contains(x) && Apps.Any(a => a.Id == x)) ids.Add(x);
        s.StartPinned = ids.Take(18).ToList();
        s.StartSeeded = true;
        s.Save();
    }

    public List<StartApp> Resolve(IEnumerable<string> ids)
        => ids.Select(id => Apps.FirstOrDefault(a => a.Id == id)).Where(a => a != null).Select(a => a!).ToList();

    public bool IsPinned(StartApp a) => Hub.Settings.StartPinned.Contains(a.Id);

    public void TogglePin(StartApp a)
    {
        var l = Hub.Settings.StartPinned;
        if (!l.Remove(a.Id)) l.Add(a.Id);
        Hub.Settings.Save();
        Changed?.Invoke();
    }

    /// <summary>Troca de lugar com o vizinho visível (itens desinstalados na lista salva são pulados).</summary>
    public void MovePin(StartApp a, int to)
    {
        var l = Hub.Settings.StartPinned;
        var visible = Resolve(l).Select(x => x.Id).ToList();
        if (!visible.Contains(a.Id)) return;
        visible.Remove(a.Id);
        visible.Insert(Math.Clamp(to, 0, visible.Count), a.Id);
        var missing = l.Where(id => !visible.Contains(id)).ToList();
        l.Clear();
        l.AddRange(visible);
        l.AddRange(missing);
        Hub.Settings.Save();
        Changed?.Invoke();
    }

    public void Launch(StartApp a)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"shell:AppsFolder\\" + a.Id + "\"") { UseShellExecute = true }); }
        catch { return; }
        var r = Hub.Settings.StartRecent;
        r.Remove(a.Id);
        r.Insert(0, a.Id);
        if (r.Count > 12) r.RemoveRange(12, r.Count - 12);
        Hub.Settings.Save();
    }

    // ------------------------------------------------------------------
    //  Busca
    // ------------------------------------------------------------------
    public static string Plain(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString().Trim();
    }

    public List<StartApp> Find(string text, int max)
    {
        var q = Plain(text);
        if (q.Length == 0) return new();
        return Apps.Select(a => (App: a, Score: Score(a, q))).Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.App.Name.Length).Take(max).Select(x => x.App).ToList();
    }

    int Score(StartApp a, string q)
    {
        int s = a.Search == q ? 100 : a.Search.StartsWith(q, StringComparison.Ordinal) ? 80
              : a.Search.Contains(" " + q, StringComparison.Ordinal) ? 60 : a.Search.Contains(q, StringComparison.Ordinal) ? 30
              : a.Exe != null && Path.GetFileNameWithoutExtension(a.Exe).StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 25 : 0;
        if (s > 0 && (IsPinned(a) || Hub.Settings.StartRecent.Contains(a.Id))) s += 12;       // o que você usa vem antes
        return s;
    }

    // ------------------------------------------------------------------
    //  Tecla Windows sozinha. Win+D, Win+E, Win+L etc. continuam iguais.
    //  O gancho só olha se outra tecla foi apertada junto; nada é guardado.
    // ------------------------------------------------------------------
    static class WinKey
    {
        delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, Proc p, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? n);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        static Thread? _thread;
        static uint _tid;
        static Proc? _proc;                // referência viva: o Windows chama de volta
        static Action? _pressed;
        static bool _alone;

        public static void Start(Action pressed)
        {
            _pressed = pressed;
            if (_thread != null) return;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _tid = GetCurrentThreadId();
                _proc = Hook;
                var h = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _proc, GetModuleHandle(null), 0);
                GetReady(ready);
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                if (h != IntPtr.Zero) UnhookWindowsHookEx(h);
            }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Tecla Windows" };
            _thread.Start();
            ready.Wait(2000);
        }

        static void GetReady(ManualResetEventSlim e) => e.Set();

        public static void Stop()
        {
            if (_thread == null) return;
            PostThreadMessage(_tid, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
            _thread = null;
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        static IntPtr Hook(int code, IntPtr w, IntPtr l)
        {
            if (code == 0)
            {
                var k = Marshal.PtrToStructure<KBD>(l);
                if (k.extra != DockService.OwnKey)
                {
                    bool win = k.vk is 0x5B or 0x5C, down = (int)w is 0x100 or 0x104;
                    if (win && down)
                    {
                        if (!Down((int)k.vk)) _alone = !Down(0x10) && !Down(0x11) && !Down(0x12);     // sem Shift, Ctrl ou Alt
                    }
                    else if (down) _alone = false;
                    else if (win && _alone)
                    {
                        _alone = false;
                        // em jogo ou vídeo em tela cheia, deixa o Windows agir como sempre
                        if (!DockService.IsFullscreenNow())
                        {
                            // uma tecla sem função antes de soltar: assim o Windows não abre o menu dele
                            keybd_event(0xE8, 0, 0, DockService.OwnKey);
                            keybd_event(0xE8, 0, 2, DockService.OwnKey);
                            keybd_event((byte)k.vk, 0, 1 | 2, DockService.OwnKey);
                            _pressed?.Invoke();
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }
    }
}
