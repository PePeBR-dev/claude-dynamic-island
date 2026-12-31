using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace ClaudeIsland.Services;

/// <summary>
/// Descobre se existe algum "app ou pasta" aberto na tela (janela visível, não minimizada).
/// Quando não há nenhuma, estamos no desktop "limpo" e a ilha fica visível.
/// </summary>
public sealed class WindowWatcher
{
    readonly uint _ownPid = (uint)Environment.ProcessId;
    readonly Dictionary<uint, (string Name, DateTime Expires)> _names = new();

    static readonly HashSet<string> BadClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow"
    };

    List<string>? _ignoredSrc;
    HashSet<string> _ignored = new();

    public bool AppWindowOpen { get; private set; }

    public void Refresh()
    {
        bool found = false;
        if (!ReferenceEquals(_ignoredSrc, Hub.Settings.IgnoredProcesses))
        {
            _ignoredSrc = Hub.Settings.IgnoredProcesses;
            _ignored = new HashSet<string>(_ignoredSrc, StringComparer.OrdinalIgnoreCase);
        }
        var ignored = _ignored;
        int sw = Native.GetSystemMetrics(0), sh = Native.GetSystemMetrics(1);
        var sb = new StringBuilder(256);

        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;

            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == _ownPid) return true;

            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            // janelas de ferramenta (tooltips, popups) não contam
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return true;
            // overlays "click-through" (Rainmeter, HUDs...) também não
            if ((ex & Native.WS_EX_TRANSPARENT) != 0 && (ex & Native.WS_EX_LAYERED) != 0) return true;

            // janelas "fantasma" de apps UWP / outras áreas de trabalho virtuais
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            sb.Clear();
            Native.GetClassName(h, sb, sb.Capacity);
            if (BadClasses.Contains(sb.ToString())) return true;

            if (!Native.GetWindowRect(h, out var r)) return true;
            int w = r.Right - r.Left, ht = r.Bottom - r.Top;
            if (w < 100 || ht < 40) return true;
            if (r.Right <= 0 || r.Bottom <= 0 || r.Left >= sw || r.Top >= sh) return true;

            if (ignored.Contains(ProcName(pid))) return true;

            found = true;
            return false; // para a enumeração
        }, IntPtr.Zero);

        AppWindowOpen = found;
    }

    string ProcName(uint pid)
    {
        var now = DateTime.UtcNow;
        if (_names.TryGetValue(pid, out var c) && c.Expires > now) return c.Name;
        string name = "";
        try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
        _names[pid] = (name, now.AddSeconds(30));
        if (_names.Count > 300) _names.Clear();
        return name;
    }
}
