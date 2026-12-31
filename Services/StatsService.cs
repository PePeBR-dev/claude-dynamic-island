using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows;
using LibreHardwareMonitor.Hardware;

namespace ClaudeIsland.Services;

public sealed record StatsSnapshot(
    double Cpu, double? CpuTemp,
    double RamPercent, double RamUsedGb, double RamTotalGb,
    double? Gpu, double? GpuUsedGb, double? GpuTotalGb,
    double DiskPercent, double DiskUsedGb, double DiskTotalGb,
    double DownMbps, double UpMbps);

/// <summary>Coleta CPU/GPU/RAM/disco/rede. Só roda enquanto alguém (a aba de desempenho) estiver "assinando".</summary>
public sealed class StatsService
{
    public event Action<StatsSnapshot>? Updated;
    public StatsSnapshot? Last { get; private set; }

    readonly object _lock = new();
    Timer? _timer;
    int _users;

    Computer? _pc;
    bool _opened;
    IHardware? _cpu, _gpu;
    ISensor? _cpuLoad, _cpuTemp, _gpuLoad, _gpuUsed, _gpuTotal;

    long _lastRx, _lastTx;
    DateTime _lastNet = DateTime.MinValue;

    public void Start()
    {
        if (Interlocked.Increment(ref _users) == 1)
            _timer = new Timer(_ => Tick(), null, 0, 1000);
    }

    public void Stop()
    {
        if (Interlocked.Decrement(ref _users) <= 0)
        {
            _users = 0;
            _timer?.Dispose();
            _timer = null;
            System.Threading.Tasks.Task.Run(CloseHardware);   // libera sensores/drivers (vários MB)
        }
    }

    void CloseHardware()
    {
        lock (_lock)
        {
            if (Volatile.Read(ref _users) > 0) return;   // alguém voltou a usar
            try { _pc?.Close(); } catch { }
            _pc = null; _cpu = null; _gpu = null;
            _cpuLoad = _cpuTemp = _gpuLoad = _gpuUsed = _gpuTotal = null;
            _opened = false;
            _lastNet = DateTime.MinValue;
        }
    }

    void EnsureHardware()
    {
        if (_opened) return;
        _opened = true;
        try
        {
            _pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            _pc.Open();

            foreach (var h in _pc.Hardware)
            {
                h.Update();
                if (h.HardwareType == HardwareType.Cpu && _cpu == null)
                {
                    _cpu = h;
                    foreach (var s in h.Sensors)
                    {
                        if (s.SensorType == SensorType.Load && s.Name == "CPU Total") _cpuLoad = s;
                        if (s.SensorType == SensorType.Temperature &&
                            (s.Name.Contains("Package") || s.Name.Contains("Tctl") || s.Name.Contains("Core Max")))
                            _cpuTemp ??= s;
                    }
                    _cpuTemp ??= h.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature);
                }
            }

            // prefere GPU dedicada (Nvidia/AMD) à integrada Intel
            var gpu = _pc.Hardware.FirstOrDefault(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
                      ?? _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);
            if (gpu != null)
            {
                _gpu = gpu;
                gpu.Update();
                _gpuLoad = gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "GPU Core")
                           ?? gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name.Contains("3D"))
                           ?? gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load);
                _gpuUsed = gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "GPU Memory Used")
                           ?? gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name.Contains("Memory Used"));
                _gpuTotal = gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == "GPU Memory Total")
                            ?? gpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name.Contains("Memory Total"));
            }
        }
        catch { /* sem sensores — mostramos só RAM/disco/rede */ }
    }

    void Tick()
    {
        if (!Monitor.TryEnter(_lock)) return;
        try
        {
            EnsureHardware();
            try { _cpu?.Update(); } catch { }
            try { _gpu?.Update(); } catch { }

            double cpu = _cpuLoad?.Value ?? 0;
            double? cpuTemp = _cpuTemp?.Value;
            double? gpu = _gpuLoad?.Value;
            double? gpuUsed = _gpuUsed?.Value is float u ? u / 1024.0 : null;
            double? gpuTotal = _gpuTotal?.Value is float t ? t / 1024.0 : null;

            // RAM
            var ms = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
            Native.GlobalMemoryStatusEx(ref ms);
            double ramTotal = ms.ullTotalPhys / 1073741824.0;
            double ramUsed = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;

            // Disco do sistema
            double dPct = 0, dUsed = 0, dTotal = 0;
            try
            {
                var di = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                dTotal = di.TotalSize / 1073741824.0;
                dUsed = (di.TotalSize - di.TotalFreeSpace) / 1073741824.0;
                dPct = dTotal > 0 ? dUsed / dTotal * 100 : 0;
            }
            catch { }

            // Rede
            long rx = 0, tx = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived; tx += st.BytesSent;
                }
                catch { }
            }
            var now = DateTime.UtcNow;
            double down = 0, up = 0;
            if (_lastNet != DateTime.MinValue)
            {
                double dt = Math.Max(0.1, (now - _lastNet).TotalSeconds);
                down = Math.Max(0, (rx - _lastRx) * 8 / 1e6 / dt);
                up = Math.Max(0, (tx - _lastTx) * 8 / 1e6 / dt);
            }
            _lastRx = rx; _lastTx = tx; _lastNet = now;

            var snap = new StatsSnapshot(cpu, cpuTemp, ms.dwMemoryLoad, ramUsed, ramTotal,
                gpu, gpuUsed, gpuTotal, dPct, dUsed, dTotal, down, up);

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                Last = snap;
                Updated?.Invoke(snap);
            });
        }
        catch { }
        finally { Monitor.Exit(_lock); }
    }
}
