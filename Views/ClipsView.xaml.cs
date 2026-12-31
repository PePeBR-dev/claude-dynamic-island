using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

/// <summary>Um item do histórico, pronto para a tela.</summary>
public sealed class ClipRow
{
    public ClipItem Item { get; }
    public string Title { get; }
    public string Glyph { get; }
    public string When { get; }
    public bool IsImage => Item.Kind == ClipKind.Image;

    public ClipRow(ClipItem i)
    {
        Item = i;
        (Title, Glyph) = i.Kind switch
        {
            ClipKind.Image => ("Imagem", "\uE8B9"),
            ClipKind.Files => (i.Files.Length == 1 ? Name(i.Files[0]) : $"{Name(i.Files[0])} e mais {i.Files.Length - 1}", "\uE7C3"),
            ClipKind.Link => (i.Text.Trim(), "\uE71B"),
            _ => (Regex.Replace(i.Text.Length > 300 ? i.Text[..300] : i.Text, @"\s+", " ").Trim(), "\uE8C8")
        };
        var ago = DateTime.Now - i.Time;
        When = ago.TotalSeconds < 60 ? "agora" : ago.TotalMinutes < 60 ? $"{(int)ago.TotalMinutes} min"
             : i.Time.Date == DateTime.Today ? i.Time.ToString("HH:mm") : i.Time.ToString("dd/MM");
    }

    static string Name(string p) => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p;
}

/// <summary>O que você copiou, e os atalhos para as suas pastas.</summary>
public partial class ClipsView : UserControl, IIslandView
{
    public double PreferredHeight => 330;

    readonly DispatcherTimer _note = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer _ask = new() { Interval = TimeSpan.FromSeconds(4) };

    public ClipsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Hub.Clips.Changed -= ShowClips;
            Hub.Clips.Changed += ShowClips;
            ShowClips();
            ShowFolders();
            ClipScroll.ScrollToTop();
        };
        Unloaded += (_, _) => { Hub.Clips.Changed -= ShowClips; _note.Stop(); FolderInfo.Text = "Clique para abrir"; Ask(false); };
        _note.Tick += (_, _) => { _note.Stop(); ShowCount(); FolderInfo.Text = "Clique para abrir"; };
        _ask.Tick += (_, _) => Ask(false);
    }

    // ------------------------------------------------------------------
    //  Copiados
    // ------------------------------------------------------------------
    void ShowClips()
    {
        var rows = Hub.Clips.Items.Select(i => new ClipRow(i)).ToList();
        Clips.ItemsSource = rows;
        ClearBtn.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = Hub.Settings.ClipboardHistory
            ? "Nada por aqui ainda.\nCopie algo com Ctrl+C e aparece nesta lista."
            : "O histórico está desligado.\nLigue em Configurações.";
        if (!_note.IsEnabled) ShowCount();
        Ask(false);
    }

    void ShowCount()
    {
        int n = Hub.Clips.Items.Count;
        Info.Text = n == 0 ? "" : n == 1 ? "1 item · clique para copiar" : n + " itens · clique para copiar";
    }

    void Say(TextBlock where, string text)
    {
        where.Text = text;
        _note.Stop();
        _note.Start();
    }

    static ClipItem? ItemOf(object s) => ((s as FrameworkElement)?.DataContext as ClipRow)?.Item;

    async void Clip_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } i) return;
        Say(Info, await Hub.Clips.CopyAsync(i) ? "Copiado ✓ Agora é só colar com Ctrl+V" : "Não consegui copiar. Tente de novo.");
    }

    async void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } i) return;
        Say(Info, await Hub.Clips.PasteAsync(i) ? "Colado ✓" : "Copiado ✓ Cole com Ctrl+V onde quiser");
    }

    void Remove_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) Hub.Clips.Remove(i); }

    bool _asking;
    void Ask(bool on)
    {
        _asking = on;
        _ask.Stop();
        ClearBtn.Content = on ? "Apagar tudo?" : "Limpar";
        if (on) { ClearBtn.Background = Fx.B("#C23B3B"); _ask.Start(); } else ClearBtn.ClearValue(BackgroundProperty);
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!_asking) { Ask(true); return; }
        Hub.Clips.Clear();
    }

    // ------------------------------------------------------------------
    //  Pastas
    // ------------------------------------------------------------------
    void ShowFolders() => Folders.ItemsSource = FolderLinks.All().ToList();

    async void Folder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderLink f) return;
        try { if (!await FolderLinks.OpenAsync(f)) Say(FolderInfo, "Pasta não encontrada"); }
        catch { Say(FolderInfo, "Não consegui abrir"); }
    }

    void FolderRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FolderLink f) return;
        FolderLinks.Remove(f);
        ShowFolders();
    }

    bool _picking;
    async void FolderAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_picking) return;
        _picking = true;
        try
        {
            if (await FolderLinks.PickAsync() is not { } path) return;
            bool added = FolderLinks.Add(path);
            ShowFolders();
            Say(FolderInfo, added ? "Pasta adicionada ✓" : "Essa já está aqui");
        }
        catch { Say(FolderInfo, "Não consegui adicionar"); }
        finally { _picking = false; }
    }
}
