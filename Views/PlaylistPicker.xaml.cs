using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public enum CardState { None, Busy, Done, Already, Error }

/// <summary>Uma playlist na tela.</summary>
public sealed class PlaylistCard : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public SpotifyPlaylist Item { get; }
    public string Name => Item.Name;
    public ImageSource? Cover { get; }
    public CardState State { get; private set; }
    public string Note { get; private set; } = "";
    public int Added;                                     // para a contagem subir na hora
    public bool Last;

    public PlaylistCard(SpotifyPlaylist p)
    {
        Item = p;
        if (Uri.TryCreate(p.Image, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")
        {
            try
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.UriSource = u;
                b.DecodePixelWidth = 96;                  // capa pequena: gasta pouca memória
                b.EndInit();
                Cover = b;
            }
            catch { }
        }
    }

    public string Count
    {
        get
        {
            if (Item.Count < 0) return Last ? "Última usada" : "";
            int n = Item.Count + Added;
            return (Last ? "Última · " : "") + (n == 1 ? "1 música" : n + " músicas");
        }
    }

    public void Set(CardState s, string? note = null)
    {
        State = s;
        Note = note ?? Count;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
    }
}

/// <summary>Escolher em quais playlists do Spotify guardar a música que está tocando.</summary>
public partial class PlaylistPicker : UserControl
{
    public event Action? Closed;

    List<PlaylistCard> _all = new();
    SpotifyTrack? _track;
    int _load;                 // descarta respostas antigas

    public PlaylistPicker() => InitializeComponent();

    void Close_Click(object sender, RoutedEventArgs e) => Closed?.Invoke();

    // ------------------------------------------------------------------
    public async Task OpenAsync()
    {
        int me = ++_load;
        _track = null;
        _all.Clear();
        Cards.ItemsSource = null;
        Filter.Text = "";
        ShowError(null);
        ShowTrack(null);
        Tools.IsEnabled = false;
        var sp = Hub.Spotify;

        if (!sp.IsConnected)
        {
            Status.Text = sp.HasClientId
                ? "Falta autorizar o Spotify. Abra Configurações na ilha e clique em \"Salvar e conectar\"."
                : "O Spotify ainda não está configurado. Abra Configurações na ilha e cole o Client ID do seu app.";
            return;
        }

        Status.Text = "Carregando suas playlists…";
        try
        {
            var trackTask = sp.CurrentTrackAsync();
            var listTask = sp.PlaylistsAsync();
            await Task.WhenAll(trackTask, listTask);
            if (me != _load) return;
            _track = trackTask.Result;
            ShowTrack(_track);
            if (_track == null)
            {
                Status.Text = "Nada tocando no Spotify.\nToque uma música na sua conta e abra esta tela de novo.";
                return;
            }
            var last = Hub.Settings.SpotifyLastPlaylistId;
            _all = listTask.Result.OrderByDescending(p => p.Id == last).Select(p => new PlaylistCard(p) { Last = p.Id == last }).ToList();
            foreach (var c in _all) c.Set(CardState.None);
            Tools.IsEnabled = true;
            ApplyFilter();
            Fx.Enter(Cards, 0, 12, 0, 260);
        }
        catch (Exception ex) { if (me == _load) Status.Text = ex.Message; }
    }

    /// <summary>A música trocou com a tela aberta: passa a valer a nova, e as marcas de "adicionada" somem.</summary>
    public async Task TrackChangedAsync()
    {
        if (!Hub.Spotify.IsConnected) return;
        int me = ++_load;
        _track = null;                                    // nada é adicionado até saber qual é a nova
        ShowTrack(null);
        try
        {
            await Task.Delay(900);                        // a conta demora um instante para trocar
            if (me != _load) return;
            var t = await Hub.Spotify.CurrentTrackAsync();
            if (me != _load) return;
            if (_all.Count == 0) { await OpenAsync(); return; }
            _track = t;
            ShowTrack(t);
            foreach (var c in _all) c.Set(CardState.None);
        }
        catch (Exception ex) { if (me == _load) ShowError(ex.Message); }
    }

    void ShowTrack(SpotifyTrack? t)
    {
        TrackName.Text = t?.Name ?? "Adicionar a uma playlist";
        TrackArtist.Text = t?.Artist ?? "";
        TrackArt.ImageSource = Hub.Media.Art;
    }

    void ShowError(string? text)
    {
        ErrorText.Text = text ?? "";
        ErrorText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------------
    //  Busca e nova playlist
    // ------------------------------------------------------------------
    void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = Filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (Tools.IsEnabled) ApplyFilter();
    }

    void ApplyFilter()
    {
        var q = StartMenuService.Plain(Filter.Text);
        var show = q.Length == 0 ? _all.ToList() : _all.Where(c => StartMenuService.Plain(c.Name).Contains(q, StringComparison.Ordinal)).ToList();
        Cards.ItemsSource = show;
        Scroll.ScrollToTop();
        NewBtn.Content = q.Length == 0 ? "+  Nova playlist" : "+  Criar com esse nome";
        Status.Text = show.Count > 0 ? "" : _all.Count == 0
            ? "Você ainda não tem playlists.\nEscreva um nome acima e clique em \"Criar com esse nome\"."
            : "Nenhuma playlist com esse nome.\nClique em \"Criar com esse nome\" para fazer uma nova.";
    }

    async void Filter_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter adiciona quando a busca deixou uma só na tela
        if (e.Key != Key.Enter || Cards.ItemsSource is not List<PlaylistCard> { Count: 1 } one || Filter.Text.Trim().Length == 0) return;
        e.Handled = true;
        await AddAsync(one[0]);
    }

    async void New_Click(object sender, RoutedEventArgs e)
    {
        var name = Filter.Text.Trim();
        if (name.Length == 0)
        {
            FilterHint.Text = "Escreva o nome da nova playlist…";
            Filter.Focus();
            return;
        }
        if (_track == null) return;
        NewBtn.IsEnabled = false;
        ShowError(null);
        try
        {
            var p = await Hub.Spotify.CreatePlaylistAsync(name);
            var card = new PlaylistCard(p);
            _all.Insert(0, card);
            Filter.Text = "";
            FilterHint.Text = "Buscar playlist…";
            ApplyFilter();
            await AddAsync(card);
        }
        catch (Exception ex) { ShowError("Não consegui criar a playlist: " + ex.Message); }
        finally { NewBtn.IsEnabled = true; }
    }

    // ------------------------------------------------------------------
    //  Adicionar
    // ------------------------------------------------------------------
    async void Card_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PlaylistCard c) await AddAsync(c);
    }

    async Task AddAsync(PlaylistCard c)
    {
        if (_track is not { } t || c.State is CardState.Busy or CardState.Done) return;
        bool again = c.State == CardState.Already;         // segundo clique: quer repetida mesmo
        ShowError(null);
        c.Set(CardState.Busy, again ? "Adicionando…" : "Conferindo…");
        try
        {
            if (!again && await Hub.Spotify.ContainsAsync(c.Item.Id, t.Uri))
            {
                if (ReferenceEquals(_track, t)) c.Set(CardState.Already, "Já está aí. Repetir?");
                else c.Set(CardState.None);
                return;
            }
            await Hub.Spotify.AddToPlaylistAsync(c.Item.Id, t.Uri);
            c.Added++;
            if (ReferenceEquals(_track, t)) c.Set(CardState.Done, "Adicionada"); else c.Set(CardState.None);
            Hub.Settings.SpotifyLastPlaylistId = c.Item.Id;
            Hub.Settings.Save();
        }
        catch (Exception ex)
        {
            c.Set(CardState.Error, "Falhou. De novo?");
            ShowError(ex.Message);
        }
    }
}
