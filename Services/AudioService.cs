using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace ClaudeIsland.Services;

/// <summary>Um app (ou grupo de processos do mesmo app) no mixer de volume.</summary>
public sealed class AppVolume : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    readonly List<AudioSessionControl> _sessions = new();
    double _volume;
    bool _muted;

    public string Key { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }

    public AppVolume(string key, string name, ImageSource? icon) { Key = key; Name = name; Icon = icon; }

    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _volume) < 0.001) return;
            _volume = value;
            foreach (var s in _sessions) { try { s.SimpleAudioVolume.Volume = (float)value; } catch { } }
            Raise(nameof(Volume)); Raise(nameof(Percent));
        }
    }

    public bool Muted
    {
        get => _muted;
        set
        {
            if (_muted == value) return;
            _muted = value;
            foreach (var s in _sessions) { try { s.SimpleAudioVolume.Mute = value; } catch { } }
            Raise(nameof(Muted)); Raise(nameof(MuteGlyph));
        }
    }

    public int Percent => (int)Math.Round(_volume * 100);
    public string MuteGlyph => _muted ? "\uE74F" : "\uE767";
    public void ToggleMute() => Muted = !Muted;

    /// <summary>Atualiza a partir do sistema sem escrever de volta.</summary>
    internal void Release()
    {
        foreach (var s in _sessions) { try { s.Dispose(); } catch { } }
        _sessions.Clear();
    }

    internal void SetSessions(List<AudioSessionControl> sessions)
    {
        // os objetos COM da leitura anterior não servem mais: libera para não acumular memória
        foreach (var old in _sessions) if (!sessions.Contains(old)) { try { old.Dispose(); } catch { } }
        _sessions.Clear();
        _sessions.AddRange(sessions);
        try
        {
            var first = sessions[0].SimpleAudioVolume;
            double v = first.Volume; bool m = first.Mute;
            if (Math.Abs(v - _volume) >= 0.001) { _volume = v; Raise(nameof(Volume)); Raise(nameof(Percent)); }
            if (m != _muted) { _muted = m; Raise(nameof(Muted)); Raise(nameof(MuteGlyph)); }
        }
        catch { }
    }
}

public sealed class AudioService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    readonly MMDeviceEnumerator _enum = new();
    readonly Dictionary<string, AppVolume> _items = new();
    readonly Dictionary<string, ImageSource?> _icons = new();
    readonly DispatcherTimer _timer;
    MMDevice? _device;
    double _master;
    bool _masterMuted;
    string _deviceName = "";

    public ObservableCollection<AppVolume> Sessions { get; } = new();

    public AudioService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    /// <summary>Só atualiza a lista de apps/volumes enquanto a ilha está aberta.</summary>
    public void SetActive(bool on)
    {
        if (on) { Refresh(); _timer.Start(); }
        else { _timer.Stop(); ReleaseSessions(); }
    }

    /// <summary>Ilha fechada: solta os objetos COM de cada app e o cache de processos (a lista é remontada ao abrir).</summary>
    void ReleaseSessions()
    {
        foreach (var item in _items.Values) item.Release();
        _items.Clear();
        Sessions.Clear();
        _pidCache.Clear();
    }

    public string DeviceName { get => _deviceName; private set { _deviceName = value; Raise(nameof(DeviceName)); } }

    public double MasterVolume
    {
        get => _master;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _master) < 0.002) return;
            _master = value;
            try
            {
                if (_device != null)
                {
                    _device.AudioEndpointVolume.MasterVolumeLevelScalar = (float)value;
                    if (value > 0 && _masterMuted) { _device.AudioEndpointVolume.Mute = false; _masterMuted = false; Raise(nameof(MasterMuted)); Raise(nameof(MasterGlyph)); }
                }
            }
            catch { }
            Raise(nameof(MasterVolume)); Raise(nameof(MasterPercent));
        }
    }

    public int MasterPercent => (int)Math.Round(_master * 100);
    public bool MasterMuted => _masterMuted;
    public string MasterGlyph => _masterMuted ? "\uE74F" : "\uE767";

    public void ToggleMasterMute()
    {
        try
        {
            if (_device == null) return;
            _masterMuted = !_masterMuted;
            _device.AudioEndpointVolume.Mute = _masterMuted;
            Raise(nameof(MasterMuted)); Raise(nameof(MasterGlyph));
        }
        catch { }
    }

    /// <summary>Relê volume geral e mudo direto do dispositivo (usado quando a IA mexe no volume com a ilha fechada).</summary>
    public void SyncMaster()
    {
        try
        {
            if (_device == null) { Refresh(); return; }
            var ev = _device.AudioEndpointVolume;
            _master = ev.MasterVolumeLevelScalar;
            _masterMuted = ev.Mute;
            Raise(nameof(MasterVolume)); Raise(nameof(MasterPercent));
            Raise(nameof(MasterMuted)); Raise(nameof(MasterGlyph));
        }
        catch { }
    }

    void Refresh()
    {
        try
        {
            var def = _enum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (_device == null || _device.ID != def.ID)
            {
                _device?.Dispose();
                _device = def;
                DeviceName = def.FriendlyName;
            }
            else def.Dispose();

            // volume geral
            var ev = _device.AudioEndpointVolume;
            double m = ev.MasterVolumeLevelScalar;
            bool muted = ev.Mute;
            if (Math.Abs(m - _master) >= 0.002) { _master = m; Raise(nameof(MasterVolume)); Raise(nameof(MasterPercent)); }
            if (muted != _masterMuted) { _masterMuted = muted; Raise(nameof(MasterMuted)); Raise(nameof(MasterGlyph)); }

            // volume por app
            _device.AudioSessionManager.RefreshSessions();
            var coll = _device.AudioSessionManager.Sessions;
            var groups = new Dictionary<string, List<AudioSessionControl>>();
            var meta = new Dictionary<string, (string Name, ImageSource? Icon)>();

            for (int i = 0; i < coll.Count; i++)
            {
                var s = coll[i];
                try
                {
                    if (s.State == AudioSessionState.AudioSessionStateExpired) continue;
                    string key, name; ImageSource? icon = null;
                    if (s.IsSystemSoundsSession) { key = "__system"; name = "Sons do sistema"; }
                    else
                    {
                        (name, icon) = DescribeCached((int)s.GetProcessID);
                        key = name;
                    }
                    if (!groups.TryGetValue(key, out var list)) { groups[key] = list = new(); meta[key] = (name, icon); }
                    list.Add(s);
                }
                catch { }
            }

            foreach (var k in _items.Keys.Where(k => !groups.ContainsKey(k)).ToList())
            {
                _items[k].Release();
                Sessions.Remove(_items[k]);
                _items.Remove(k);
            }

            foreach (var kv in groups)
            {
                if (!_items.TryGetValue(kv.Key, out var item))
                {
                    item = new AppVolume(kv.Key, meta[kv.Key].Name, meta[kv.Key].Icon);
                    _items[kv.Key] = item;
                    int idx = 0;
                    while (idx < Sessions.Count && string.Compare(Sessions[idx].Name, item.Name, StringComparison.CurrentCultureIgnoreCase) < 0) idx++;
                    Sessions.Insert(idx, item);
                }
                item.SetSessions(kv.Value);
            }
        }
        catch { /* sem dispositivo de áudio no momento */ }
    }

    readonly Dictionary<int, (string Name, ImageSource? Icon)> _pidCache = new();

    (string Name, ImageSource? Icon) DescribeCached(int pid)
    {
        if (_pidCache.TryGetValue(pid, out var c)) return c;
        if (_pidCache.Count > 64) _pidCache.Clear();
        return _pidCache[pid] = Describe(pid);
    }

    (string Name, ImageSource? Icon) Describe(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            ImageSource? icon = null;
            try
            {
                var path = p.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path))
                {
                    var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc)) name = desc;
                    if (!_icons.TryGetValue(name, out icon)) _icons[name] = icon = IconFor(path);
                }
            }
            catch { }
            return (name, icon);
        }
        catch { return ($"Processo {pid}", null); }
    }

    static ImageSource? IconFor(string path)
    {
        try
        {
            using var ic = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (ic == null) return null;
            var bs = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(32, 32));
            bs.Freeze();
            return bs;
        }
        catch { return null; }
    }
}
