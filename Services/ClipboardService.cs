using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClaudeIsland.Services;

public enum ClipKind { Text, Link, Image, Files }

/// <summary>Uma coisa que você copiou.</summary>
public sealed class ClipItem
{
    public ClipKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string[] Files { get; init; } = Array.Empty<string>();
    public byte[]? Png { get; init; }
    public BitmapSource? Thumb { get; init; }
    public string Key { get; init; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
}

/// <summary>
/// Histórico do que foi copiado (textos, links, imagens e arquivos). Fica só na memória: some ao fechar a ilha.
/// O que gerenciadores de senha marcam como secreto não entra.
/// </summary>
internal sealed class ClipboardService
{
    const int WM_CLIPBOARDUPDATE = 0x031D, MaxItems = 40, MaxImages = 12, MaxText = 200_000, MaxPng = 25_000_000;

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    public List<ClipItem> Items { get; } = new();
    public event Action? Changed;

    readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(120) };
    IntPtr _hwnd, _lastApp;
    bool _listening;
    int _tries, _epoch;

    public ClipboardService() => _settle.Tick += async (_, _) => { _settle.Stop(); await ReadAsync(); };

    public void Attach(IntPtr hwnd)
    {
        _hwnd = hwnd;
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            // alguns apps avisam várias vezes por cópia: espera assentar
            if (msg == WM_CLIPBOARDUPDATE) { _tries = 0; _settle.Stop(); _settle.Start(); }
            return IntPtr.Zero;
        });
        Apply();
    }

    /// <summary>Liga ou desliga conforme as Configurações. Desligar também apaga o que estava guardado.</summary>
    public void Apply()
    {
        bool on = Hub.Settings.ClipboardHistory;
        if (on && !_listening && _hwnd != IntPtr.Zero) _listening = AddClipboardFormatListener(_hwnd);
        else if (!on)
        {
            if (_listening) { RemoveClipboardFormatListener(_hwnd); _listening = false; }
            _settle.Stop();
            Clear();
        }
    }

    /// <summary>Guarda qual app estava na frente, para o botão "colar" saber para onde voltar.</summary>
    public void NoteForeground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || h == _lastApp) return;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid != (uint)Environment.ProcessId) _lastApp = h;
    }

    // ------------------------------------------------------------------
    //  Ler
    // ------------------------------------------------------------------
    async Task ReadAsync()
    {
        if (!_listening) return;
        try
        {
            if (Clipboard.GetDataObject() is { } d) await CaptureAsync(d);
        }
        catch (Exception ex) when (ex is ExternalException or OutOfMemoryException)
        {
            // outro programa está usando a área de transferência: tenta mais algumas vezes
            if (++_tries < 6) _settle.Start();
        }
        catch { }                                          // conteúdo quebrado: ignora
    }

    static bool IsSecret(IDataObject d)
    {
        if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || d.GetDataPresent("Clipboard Viewer Ignore")) return true;
        // 0 = o app pediu para ficar fora do histórico
        return d.GetDataPresent("CanIncludeInClipboardHistory") &&
               d.GetData("CanIncludeInClipboardHistory") is MemoryStream m && m.Length >= 4 && BitConverter.ToInt32(m.ToArray(), 0) == 0;
    }

    public async Task CaptureAsync(IDataObject d)
    {
        if (IsSecret(d)) return;
        int epoch = _epoch;

        if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            Add(new ClipItem { Kind = ClipKind.Files, Files = files, Key = "f:" + string.Join("|", files) });
            return;
        }
        if (d.GetDataPresent(DataFormats.UnicodeText) && d.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0)
        {
            if (text.Length > MaxText) return;
            var t = text.Trim();
            bool link = !t.Any(char.IsWhiteSpace) && Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
            Add(new ClipItem { Kind = link ? ClipKind.Link : ClipKind.Text, Text = text, Key = "t:" + text });
            return;
        }

        // imagem: o formato PNG preserva a transparência; sem ele, usa o bitmap comum
        byte[]? png = d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream s ? s.ToArray() : null;
        BitmapSource? bmp = null;
        if (png == null && d.GetDataPresent(DataFormats.Bitmap) && d.GetData(DataFormats.Bitmap) is BitmapSource b)
        {
            bmp = new WriteableBitmap(new FormatConvertedBitmap(b, System.Windows.Media.PixelFormats.Bgr24, null, 0));
            bmp.Freeze();
        }
        if (png == null && bmp == null) return;
        var item = await Task.Run(() =>
        {
            if (png == null)
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp!));
                using var o = new MemoryStream();
                enc.Save(o);
                png = o.ToArray();
            }
            return png.Length > MaxPng ? null : new ClipItem
            {
                Kind = ClipKind.Image, Png = png, Thumb = Decode(png, 120), Key = "i:" + Convert.ToHexString(SHA256.HashData(png))
            };
        });
        if (item != null && epoch == _epoch) Add(item);     // limpou enquanto convertia: não volta
    }

    static BitmapSource Decode(byte[] png, int height)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        if (height > 0) b.DecodePixelHeight = height;
        b.StreamSource = new MemoryStream(png);
        b.EndInit();
        b.Freeze();
        return b;
    }

    void Add(ClipItem item)
    {
        Items.RemoveAll(x => x.Key == item.Key);            // copiou de novo: só sobe para o topo
        Items.Insert(0, item);
        if (Items.Count > MaxItems) Items.RemoveRange(MaxItems, Items.Count - MaxItems);
        foreach (var old in Items.Where(x => x.Kind == ClipKind.Image).Skip(MaxImages).ToList()) Items.Remove(old);
        Changed?.Invoke();
    }

    public void Remove(ClipItem item) { if (Items.Remove(item)) Changed?.Invoke(); }

    public void Clear()
    {
        _epoch++;
        if (Items.Count == 0) return;
        Items.Clear();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------
    //  Copiar de volta / colar
    // ------------------------------------------------------------------
    public static DataObject ToData(ClipItem item)
    {
        var d = new DataObject();
        switch (item.Kind)
        {
            case ClipKind.Files:
                var list = new System.Collections.Specialized.StringCollection();
                list.AddRange(item.Files);
                d.SetFileDropList(list);
                break;
            case ClipKind.Image:
                d.SetData("PNG", new MemoryStream(item.Png!), false);
                d.SetImage(Decode(item.Png!, 0));
                break;
            default:
                d.SetText(item.Text, TextDataFormat.UnicodeText);
                break;
        }
        return d;
    }

    public async Task<bool> CopyAsync(ClipItem item)
    {
        var data = ToData(item);
        for (int i = 0; i < 6; i++)
        {
            try { Clipboard.SetDataObject(data, true); return true; }
            catch (ExternalException) { await Task.Delay(60); }
        }
        return false;
    }

    /// <summary>Copia e já cola no app em que você estava. Falso = só copiou (não havia onde colar).</summary>
    public async Task<bool> PasteAsync(ClipItem item)
    {
        if (!await CopyAsync(item)) return false;
        var target = _lastApp;
        if (target == IntPtr.Zero || !IsWindow(target)) return false;
        var cls = new System.Text.StringBuilder(64);
        Native.GetClassName(target, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;

        SetForegroundWindow(target);
        for (int i = 0; i < 20 && GetForegroundWindow() != target; i++) await Task.Delay(25);
        await Task.Delay(60);
        if (GetForegroundWindow() != target) return false;   // nunca cola em uma janela que não é a esperada
        keybd_event(0x11, 0, 0, DockService.OwnKey);
        keybd_event(0x56, 0, 0, DockService.OwnKey);
        keybd_event(0x56, 0, 2, DockService.OwnKey);
        keybd_event(0x11, 0, 2, DockService.OwnKey);
        return true;
    }
}
