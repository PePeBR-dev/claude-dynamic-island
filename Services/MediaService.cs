using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace ClaudeIsland.Services;

/// <summary>
/// Controle de mídia via sessão de mídia do Windows (SMTC). Funciona com o app do Spotify,
/// YouTube/Spotify Web no navegador, Apple Music, VLC etc. — sem precisar de chave de API.
/// </summary>
public sealed class MediaService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    string _artKey = "";

    string _title = "Nada tocando", _artist = "", _source = "";
    ImageSource? _art;
    bool _playing, _has;

    public string Title { get => _title; private set { _title = value; Raise(nameof(Title)); } }
    public string Artist { get => _artist; private set { _artist = value; Raise(nameof(Artist)); } }
    public string Album { get; private set; } = "";
    public string SourceName { get => _source; private set { _source = value; Raise(nameof(SourceName)); } }
    public ImageSource? Art { get => _art; private set { _art = value; Raise(nameof(Art)); } }
    public bool IsPlaying { get => _playing; private set { _playing = value; Raise(nameof(IsPlaying)); } }
    public bool HasMedia { get => _has; private set { _has = value; Raise(nameof(HasMedia)); } }

    static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

    readonly List<GlobalSystemMediaTransportControlsSession> _watched = new();
    readonly HashSet<string> _withAlbum = new();      // programas cuja mídia atual tem álbum
    int _refreshId;

    public async Task InitAsync()
    {
        // Logo depois do login o serviço de mídia do Windows pode ainda não estar pronto: tenta de novo.
        for (int i = 0; _mgr == null; i++)
        {
            try { _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
            catch { /* tenta de novo */ }
            if (_mgr != null) break;
            if (i >= 20) return;             // sem suporte a SMTC
            await Task.Delay(3000);
        }
        _mgr.SessionsChanged += (_, _) => Ui(WatchSessions);
        _mgr.CurrentSessionChanged += (_, _) => Ui(PickSession);
        WatchSessions();
    }

    static bool IsSpotify(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static bool IsPlayingNow(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    /// <summary>
    /// Acompanha TODAS as sessões, não só a escolhida: sem isso, dar play no Spotify com um vídeo
    /// do navegador selecionado não avisava a ilha, e ela continuava mostrando o navegador.
    /// </summary>
    void WatchSessions()
    {
        if (_mgr == null) return;
        try
        {
            var now = _mgr.GetSessions().ToList();
            foreach (var s in _watched)
            {
                try { s.PlaybackInfoChanged -= OnPlayback; s.MediaPropertiesChanged -= OnMedia; } catch { }
            }
            _watched.Clear();
            foreach (var s in now)
            {
                try { s.PlaybackInfoChanged += OnPlayback; s.MediaPropertiesChanged += OnMedia; _watched.Add(s); } catch { }
            }
        }
        catch { }
        foreach (var s in _watched.ToList()) _ = CheckAlbumAsync(s);
        PickSession();
    }

    void OnPlayback(GlobalSystemMediaTransportControlsSession s, object args) => Ui(PickSession);

    void OnMedia(GlobalSystemMediaTransportControlsSession s, object args) =>
        Ui(() =>
        {
            _ = CheckAlbumAsync(s);
            if (ReferenceEquals(s, _session)) _ = RefreshAsync();
        });

    static string IdOf(GlobalSystemMediaTransportControlsSession s)
    {
        try { return s.SourceAppUserModelId; } catch { return ""; }
    }

    /// <summary>
    /// YouTube e YouTube Music chegam pelo mesmo navegador. A diferença: música informa o álbum, vídeo não.
    /// </summary>
    async Task CheckAlbumAsync(GlobalSystemMediaTransportControlsSession s)
    {
        if (!Hub.Settings.OnlyMusicApps || IsSpotify(s)) return;
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            bool album = !string.IsNullOrWhiteSpace(props.AlbumTitle);
            if (album ? _withAlbum.Add(IdOf(s)) : _withAlbum.Remove(IdOf(s))) PickSession();
        }
        catch { }
    }

    bool IsMusic(GlobalSystemMediaTransportControlsSession s)
    {
        var id = IdOf(s);
        return IsSpotify(s) || _withAlbum.Contains(id) ||
               id.Contains("youtube", StringComparison.OrdinalIgnoreCase) && id.Contains("music", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A opção "só Spotify e YouTube Music" mudou.</summary>
    public void OnlyMusicChanged()
    {
        foreach (var s in _watched.ToList()) _ = CheckAlbumAsync(s);
        PickSession();
    }

    void PickSession()
    {
        if (_mgr == null) return;
        try
        {
            GlobalSystemMediaTransportControlsSession? pick = null;

            var list = Hub.Settings.OnlyMusicApps ? _watched.Where(IsMusic).ToList() : _watched;
            var spot = Hub.Settings.PreferSpotify ? list.FirstOrDefault(IsSpotify) : null;
            if (spot != null && (IsPlayingNow(spot) || !list.Any(IsPlayingNow))) pick = spot;
            else pick = list.FirstOrDefault(IsPlayingNow)
                        ?? (_session != null && list.Contains(_session) ? _session : list.FirstOrDefault());

            bool changed = !ReferenceEquals(pick, _session);
            _session = pick;
            if (changed || pick == null || !HasMedia) _ = RefreshAsync();
            else IsPlaying = IsPlayingNow(pick);      // só play/pause: não precisa reler título e capa
        }
        catch { }
    }

    async Task RefreshAsync()
    {
        int id = ++_refreshId;                        // uma leitura mais nova cancela esta
        var s = _session;
        if (s == null)
        {
            HasMedia = false; IsPlaying = false;
            Title = "Nada tocando"; Artist = ""; SourceName = ""; Art = null; _artKey = "";
            return;
        }

        // Ao trocar de faixa, o Spotify avisa antes de a capa (e às vezes o título) estar pronta.
        // Relê algumas vezes para não ficar com a capa da música anterior ou sem capa.
        int[] waits = { 0, 300, 900, 2000 };
        for (int i = 0; i < waits.Length; i++)
        {
            if (waits[i] > 0) await Task.Delay(waits[i]);
            if (id != _refreshId) return;
            try
            {
                var props = await s.TryGetMediaPropertiesAsync();
                if (id != _refreshId) return;

                IsPlaying = IsPlayingNow(s);
                SourceName = FriendlyName(s.SourceAppUserModelId);
                bool hasTitle = !string.IsNullOrWhiteSpace(props.Title);
                if (!hasTitle && i < waits.Length - 1) continue;

                var key = $"{s.SourceAppUserModelId}|{props.Title}|{props.Artist}|{props.AlbumTitle}";
                Album = props.AlbumTitle ?? "";
                Title = hasTitle ? props.Title : "Sem título";
                Artist = props.Artist ?? "";
                HasMedia = true;

                var art = props.Thumbnail == null ? null : await LoadThumb(props.Thumbnail, IsSpotify(s));
                if (id != _refreshId) return;
                if (art != null) { Art = art; _artKey = key; }
                else if (key != _artKey) Art = null;  // faixa nova ainda sem capa: não mostra a antiga

                // o Windows às vezes não entrega capa nenhuma: pede ao próprio Spotify, se estiver conectado
                if (i == 1 && Art == null && hasTitle && IsSpotify(s) && Hub.Spotify.IsConnected)
                {
                    art = await SpotifyArtAsync(props.Title, props.Artist ?? "");
                    if (id != _refreshId) return;
                    if (art != null) { Art = art; _artKey = key; }
                }
            }
            catch { /* sessão ocupada ou fechando: tenta de novo */ }
        }
    }

    static async Task<ImageSource?> SpotifyArtAsync(string title, string artist)
    {
        try
        {
            var url = await Hub.Spotify.CoverAsync(title, artist);
            if (url.Length == 0) return null;
            using var ms = new MemoryStream(await SpotifyService.DownloadAsync(url));
            return Shrink(BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad));
        }
        catch { return null; }                        // sem internet ou login vencido: fica sem capa, como antes
    }

    static ImageSource Shrink(BitmapSource bmp)
    {
        double scale = 128.0 / Math.Max(bmp.PixelWidth, bmp.PixelHeight);
        if (scale < 1) bmp = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
        var final = new WriteableBitmap(bmp);         // cópia pequena: solta a imagem original da memória
        final.Freeze();
        return final;
    }

    static async Task<ImageSource?> LoadThumb(Windows.Storage.Streams.IRandomAccessStreamReference reference, bool spotify)
    {
        try
        {
            using var ras = await reference.OpenReadAsync();
            using var stream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            BitmapSource bmp = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (spotify) bmp = CropSpotifyFrame(bmp);
            return Shrink(bmp);
        }
        catch { return null; }
    }

    /// <summary>
    /// No Windows 10 o Spotify manda a capa (234x234) dentro de um quadro de 300x300, com margens
    /// transparentes nos lados e uma faixa com o logo embaixo. Recorta só a capa.
    /// </summary>
    static BitmapSource CropSpotifyFrame(BitmapSource src)
    {
        if (src.PixelWidth != 300 || src.PixelHeight != 300) return src;
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new byte[4];
        foreach (int x in new[] { 10, 289 })
        {
            bgra.CopyPixels(new Int32Rect(x, 117, 1, 1), px, 4, 0);
            if (px[3] != 0) return src;               // sem margem transparente: já é a capa inteira
        }
        return new CroppedBitmap(bgra, new Int32Rect(34, 1, 232, 232));
    }
    static string FriendlyName(string id)
    {
        var l = id.ToLowerInvariant();
        if (l.Contains("spotify")) return "Spotify";
        if (l.Contains("chrome")) return "Chrome";
        if (l.Contains("msedge")) return "Edge";
        if (l.Contains("firefox")) return "Firefox";
        if (l.Contains("zunemusic") || l.Contains("media.player")) return "Media Player";
        var i = id.IndexOf('!'); if (i >= 0) id = id[(i + 1)..];
        i = id.IndexOf('_'); if (i > 0) id = id[..i];
        return id.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Linha do tempo ----------
    public (double Position, double Duration) GetTimeline()
    {
        var s = _session;
        if (s == null) return (0, 0);
        try
        {
            var t = s.GetTimelineProperties();
            double dur = (t.EndTime - t.StartTime).TotalSeconds;
            double pos = (t.Position - t.StartTime).TotalSeconds;
            if (IsPlaying && t.LastUpdatedTime.Year > 2000) pos += (DateTimeOffset.Now - t.LastUpdatedTime).TotalSeconds;
            if (dur > 0) pos = Math.Clamp(pos, 0, dur);
            return (Math.Max(0, pos), Math.Max(0, dur));
        }
        catch { return (0, 0); }
    }

    // ---------- Comandos ----------
    public async Task PlayPauseAsync() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
    public async Task NextAsync() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }
    public async Task PrevAsync() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }
    public async Task SeekAsync(double seconds)
    {
        try { if (_session != null) await _session.TryChangePlaybackPositionAsync((long)(seconds * 10_000_000)); } catch { }
    }
}
