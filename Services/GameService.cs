using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ClaudeIsland.Services;

public sealed record ProcRam(string Name, int Count, long Bytes, bool IsProtected, bool IsSelf, double Cpu = 0);

/// <summary>
/// "Modo Jogo": mostra quem usa a RAM, libera memória de programas em segundo plano, coloca o Windows em
/// plano de energia de alto desempenho e dá prioridade ao Minecraft (javaw). Não é overclock de hardware.
/// </summary>
public sealed class GameService
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    const uint PROCESS_SET_QUOTA = 0x0100, PROCESS_QUERY_INFORMATION = 0x0400;

    /// <summary>Processos do Windows/antivírus que nunca são mexidos nem listados com botão de fechar.</summary>
    static readonly HashSet<string> Guarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost",
        "dwm", "explorer", "fontdrvhost", "Memory Compression", "MsMpEng", "NisSrv", "SecurityHealthService",
        "sihost", "ctfmon", "RuntimeBroker", "audiodg", "taskhostw", "SearchHost", "StartMenuExperienceHost"
    };

    /// <summary>Apps de áudio/voz/gravação: nunca têm a memória reduzida (isso faria o som falhar).</summary>
    static readonly HashSet<string> KeepWarm = new(StringComparer.OrdinalIgnoreCase)
    {
        "Spotify", "Discord", "vlc", "obs64", "obs32", "Music.UI", "Teams", "ms-teams", "Zoom", "WhatsApp", "Telegram"
    };

    /// <summary>Processos do jogo: recebem prioridade e nunca têm a memória reduzida.</summary>
    static readonly string[] GameNames = { "javaw", "java", "Minecraft.Windows", "Minecraft", "MinecraftLauncher" };

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };

    public GameService()
    {
        _timer.Tick += (_, _) => BoostGame();
        if (IsOn) _timer.Start();      // o modo continua ligado se o app foi reaberto
    }

    /// <summary>Ligado = guardamos o plano de energia anterior para poder restaurar.</summary>
    public bool IsOn => !string.IsNullOrEmpty(Hub.Settings.GamePrevScheme);

    // ------------------------------------------------------------------ memória
    public (long Total, long Avail) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.ullTotalPhys, (long)m.ullAvailPhys) : (0, 0);
    }

    public long SelfBytes()
    {
        using var p = Process.GetCurrentProcess();
        return p.WorkingSet64;
    }

    Dictionary<int, TimeSpan> _prevCpu = new();
    DateTime _prevAt = DateTime.MinValue;

    /// <summary>Quem mais usa RAM e CPU (somando os processos com o mesmo nome, ex.: Chrome) e o uso total de CPU.</summary>
    public (List<ProcRam> ByRam, List<ProcRam> ByCpu, double TotalCpu) Snapshot(int nRam = 6, int nCpu = 3)
    {
        var now = DateTime.UtcNow;
        double elapsedMs = _prevAt == DateTime.MinValue ? 0 : (now - _prevAt).TotalMilliseconds;
        var cur = new Dictionary<int, TimeSpan>();
        var groups = new Dictionary<string, (int Count, long Bytes, double Cpu)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                double cpu = 0;
                try
                {
                    var t = p.TotalProcessorTime;
                    cur[p.Id] = t;
                    if (elapsedMs > 200 && _prevCpu.TryGetValue(p.Id, out var before))
                        cpu = (t - before).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount) * 100.0;
                }
                catch { /* processo protegido: sem CPU */ }

                groups.TryGetValue(p.ProcessName, out var g);
                groups[p.ProcessName] = (g.Count + 1, g.Bytes + p.WorkingSet64, g.Cpu + Math.Max(0, cpu));
            }
            catch { }
            finally { p.Dispose(); }
        }
        _prevCpu = cur; _prevAt = now;

        string self = Process.GetCurrentProcess().ProcessName;
        ProcRam Make(KeyValuePair<string, (int Count, long Bytes, double Cpu)> kv) =>
            new(kv.Key, kv.Value.Count, kv.Value.Bytes, Guarded.Contains(kv.Key),
                string.Equals(kv.Key, self, StringComparison.OrdinalIgnoreCase), kv.Value.Cpu);

        var byRam = groups.OrderByDescending(kv => kv.Value.Bytes).Take(nRam).Select(Make).ToList();
        var byCpu = groups.Where(kv => kv.Key != "Idle").OrderByDescending(kv => kv.Value.Cpu).Take(nCpu).Select(Make).ToList();
        double total = Math.Min(100, groups.Where(kv => kv.Key != "Idle").Sum(kv => kv.Value.Cpu));
        return (byRam, byCpu, total);
    }

    /// <summary>Fecha todos os processos com esse nome. Devolve quantos foram fechados.</summary>
    public int Kill(string name)
    {
        if (Guarded.Contains(name)) return 0;
        int n = 0;
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { p.Kill(); n++; } catch { }
            finally { p.Dispose(); }
        }
        return n;
    }

    /// <summary>
    /// Devolve ao Windows a memória "parada" de programas em segundo plano (eles pegam de volta o que precisam,
    /// quando precisam). Poupa o jogo, a janela em uso e os processos do sistema. Devolve os MB liberados.
    /// </summary>
    public async Task<long> FreeRamAsync()
    {
        long before = Memory().Avail;
        await Task.Run(() =>
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint fg);
            int self = Environment.ProcessId;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self || p.Id == fg || p.Id <= 4) continue;
                    if (Guarded.Contains(p.ProcessName) || KeepWarm.Contains(p.ProcessName) || GameNames.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)) continue;
                    var h = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION, false, (uint)p.Id);
                    if (h == IntPtr.Zero) continue;
                    try { EmptyWorkingSet(h); } finally { CloseHandle(h); }
                }
                catch { }
                finally { p.Dispose(); }
            }
        });
        await Task.Delay(700);
        long after = Memory().Avail;
        return Math.Max(0, (after - before) / (1024 * 1024));
    }

    // ------------------------------------------------------------------ modo jogo
    /// <summary>Dá prioridade "acima do normal" ao Minecraft (não "alta": em CPU de 4 núcleos, alta deixa música e áudio sem tempo de processador) (se estiver aberto). Devolve quantos processos receberam.</summary>
    public int BoostGame()
    {
        int n = 0;
        foreach (var name in GameNames)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    // o launcher não precisa de prioridade; só o jogo
                    if (name.Equals("MinecraftLauncher", StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.PriorityClass != ProcessPriorityClass.AboveNormal) { p.PriorityClass = ProcessPriorityClass.AboveNormal; }
                    n++;
                }
                catch { }
                finally { p.Dispose(); }
            }
        return n;
    }

    void ResetGamePriority()
    {
        foreach (var name in GameNames)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.PriorityClass = ProcessPriorityClass.Normal; } catch { }
                finally { p.Dispose(); }
            }
    }

    static string Run(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            })!;
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return o;
        }
        catch { return ""; }
    }

    static readonly Regex Guid36 = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    public async Task<(bool Ok, string Message)> EnableAsync()
    {
        var result = await Task.Run<(bool Ok, string Message)>(() =>
        {
            try
            {
                var cur = Guid36.Match(Run("powercfg", "/getactivescheme")).Value;
                var list = Run("powercfg", "/list");

                // procura "Alto desempenho" / "Desempenho máximo" / "High performance" / "Ultimate"
                string? target = null;
                foreach (var line in list.Split('\n'))
                    if (Regex.IsMatch(line, "alto desempenho|high performance|desempenho m|ultimate", RegexOptions.IgnoreCase))
                    { target = Guid36.Match(line).Value; if (target.Length > 0) break; }

                if (string.IsNullOrEmpty(target))   // alguns PCs não trazem o plano: cria o "Desempenho máximo"
                    target = Guid36.Match(Run("powercfg", "-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61")).Value;

                if (!string.IsNullOrEmpty(target) && !string.Equals(target, cur, StringComparison.OrdinalIgnoreCase))
                    Run("powercfg", "/setactive " + target);

                Hub.Settings.GamePrevScheme = string.IsNullOrEmpty(cur) ? "none" : cur;
                Hub.Settings.Save();
                return (true, "");
            }
            catch (Exception ex) { return (false, ex.Message); }
        });

        if (result.Ok) { BoostGame(); _timer.Start(); }
        return result;
    }

    public async Task<(bool Ok, string Message)> DisableAsync()
    {
        var prev = Hub.Settings.GamePrevScheme;
        await Task.Run(() =>
        {
            if (Guid36.IsMatch(prev)) Run("powercfg", "/setactive " + prev);
        });
        Hub.Settings.GamePrevScheme = "";
        Hub.Settings.Save();
        _timer.Stop();
        ResetGamePriority();
        return (true, "");
    }
}
