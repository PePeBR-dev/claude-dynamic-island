using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ClaudeIsland.Services;

/// <summary>
/// Atalho global (funciona com qualquer programa em foco). Um toque começa a ouvir;
/// ao ficar em silêncio (ou um novo toque) ele envia e a IA responde.
/// </summary>
internal static class HotkeyService
{
    const int WM_HOTKEY = 0x0312;
    const int HotkeyId = 0x4C49;
    const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    static IntPtr _hwnd;
    static bool _hooked;

    public static event Action? Pressed;

    /// <summary>Liga o gancho de mensagens da janela (chamar uma vez, depois que o handle existe).</summary>
    public static void Attach(Window w)
    {
        _hwnd = new WindowInteropHelper(w).Handle;
        if (_hooked || _hwnd == IntPtr.Zero) return;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _hooked = true;
    }

    /// <summary>(Re)registra o atalho conforme as configurações. Devolve false se outro programa já usa a tecla.</summary>
    public static bool Apply(Window w)
    {
        if (_hwnd == IntPtr.Zero) Attach(w);
        if (_hwnd == IntPtr.Zero) return false;

        UnregisterHotKey(_hwnd, HotkeyId);
        var s = Hub.Settings;
        if (!s.HotkeyEnabled || s.HotkeyVk == 0) return true;
        return RegisterHotKey(_hwnd, HotkeyId, (uint)s.HotkeyMods | MOD_NOREPEAT, (uint)s.HotkeyVk);
    }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    /// <summary>Texto amigável, ex.: "Ctrl+Alt+Espaço" ou "Pause/Break".</summary>
    public static string Describe(int mods, int vk)
    {
        var sb = new StringBuilder();
        if ((mods & 2) != 0) sb.Append("Ctrl+");
        if ((mods & 1) != 0) sb.Append("Alt+");
        if ((mods & 4) != 0) sb.Append("Shift+");
        if ((mods & 8) != 0) sb.Append("Win+");

        var k = KeyInterop.KeyFromVirtualKey(vk);
        sb.Append(k switch
        {
            Key.Pause => "Pause/Break",
            Key.Scroll => "Scroll Lock",
            Key.Apps => "Menu",
            Key.Space => "Espaço",
            Key.Snapshot => "Print Screen",
            _ => k.ToString()
        });
        return sb.ToString();
    }
}
