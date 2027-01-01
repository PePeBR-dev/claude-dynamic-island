using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed record SpotifyPlaylist(string Id, string Name, string Image = "", int Count = -1);
public sealed record SpotifyTrack(string Uri, string Name, string Artist);
public sealed record SpotifyDevice(string Id, string Name, string Type, bool Active);

/// <summary>
/// Spotify Web API (login "PKCE", sem segredo guardado no app). Usado para adicionar a música que
/// está tocando a uma playlist. Precisa de um app gratuito no painel de desenvolvedores do Spotify.
/// </summary>
public sealed class SpotifyService
{
    public const string RedirectUri = "http://127.0.0.1:8888/callback";
    const string Scopes = "user-read-currently-playing user-read-playback-state user-modify-playback-state user-library-read playlist-read-private playlist-read-collaborative playlist-modify-public playlist-modify-private";
    static string Api = "https://api.spotify.com/v1";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    string? _access;
    DateTime _expires = DateTime.MinValue;
    string? _userId;
    List<SpotifyPlaylist>? _cache;
    DateTime _cacheAt = DateTime.MinValue;

    public bool HasClientId => !string.IsNullOrWhiteSpace(Hub.Settings.SpotifyClientId);
    public bool IsConnected => !string.IsNullOrEmpty(Hub.Settings.SpotifyRefresh);

    // ------------------------------------------------------------------
    //  Login
    // ------------------------------------------------------------------
    public async Task<(bool Ok, string Message)> ConnectAsync()
    {
        if (!HasClientId) return (false, "Cole o Client ID do Spotify primeiro.");
        var clientId = Hub.Settings.SpotifyClientId.Trim();

        var verifier = RandomUrlSafe(64);
        var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = RandomUrlSafe(16);

        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:8888/");
        try { listener.Start(); }
        catch (Exception ex) { return (false, "Não consegui abrir a porta 8888 para o login: " + ex.Message); }

        try
        {
            var url = "https://accounts.spotify.com/authorize" +
                      $"?client_id={Uri.EscapeDataString(clientId)}&response_type=code" +
                      $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                      $"&scope={Uri.EscapeDataString(Scopes)}&state={state}" +
                      $"&code_challenge_method=S256&code_challenge={challenge}";
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { return (false, "Não consegui abrir o navegador."); }

            string? code = null, error = null;
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (code == null && error == null)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return (false, "Tempo esgotado. Tente conectar de novo.");

                var ctxTask = listener.GetContextAsync();
                if (await Task.WhenAny(ctxTask, Task.Delay(remaining)) != ctxTask)
                    return (false, "Tempo esgotado. Tente conectar de novo.");

                var ctx = await ctxTask;
                var q = ctx.Request.QueryString;
                if (q["code"] != null || q["error"] != null)
                {
                    if (q["state"] != state) { await Reply(ctx, "Pedido inválido. Feche esta aba e tente de novo."); continue; }
                    code = q["code"]; error = q["error"];
                    await Reply(ctx, error == null
                        ? "Spotify conectado! Pode fechar esta aba e voltar para a ilha."
                        : "O acesso foi negado. Pode fechar esta aba.");
                }
                else await Reply(ctx, "");   // favicon etc.
            }
            if (error != null) return (false, "Acesso negado no Spotify.");

            using var doc = await TokenRequestAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code!,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = clientId,
                ["code_verifier"] = verifier
            });
            StoreToken(doc.RootElement);
            _userId = null; _cache = null;
            return (true, "Conectado ✓");
        }
        catch (Exception ex) { return (false, "Falha ao conectar: " + ex.Message); }
        finally { try { listener.Stop(); } catch { } }
    }

    public void Disconnect()
    {
        Hub.Settings.SpotifyRefresh = "";
        Hub.Settings.Save();
        _access = null; _userId = null; _cache = null;
    }

    static async Task Reply(HttpListenerContext ctx, string text)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(
                "<!doctype html><meta charset=utf-8><body style='font-family:Segoe UI,sans-serif;background:#111;color:#fff;" +
                "display:grid;place-items:center;height:100vh;margin:0'><h2>" + WebUtility.HtmlEncode(text) + "</h2>");
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch { }
    }

    // ------------------------------------------------------------------
    //  Token
    // ------------------------------------------------------------------
    async Task<JsonDocument> TokenRequestAsync(Dictionary<string, string> form)
    {
        using var resp = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(body, (int)resp.StatusCode));
        return JsonDocument.Parse(body);
    }

    void StoreToken(JsonElement root)
    {
        _access = root.GetProperty("access_token").GetString();
        int secs = root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
        _expires = DateTime.UtcNow.AddSeconds(secs - 60);
        if (root.TryGetProperty("refresh_token", out var r) && !string.IsNullOrEmpty(r.GetString()))
        {
            Hub.Settings.SpotifyRefresh = r.GetString()!;
            Hub.Settings.Save();
        }
    }

    async Task<string> AccessTokenAsync()
    {
        if (_access != null && DateTime.UtcNow < _expires) return _access;

        var refresh = Hub.Settings.SpotifyRefresh;
        if (string.IsNullOrEmpty(refresh) || !HasClientId)
            throw new InvalidOperationException("Spotify não conectado. Conecte em ⚙️ Configurações.");

        using var doc = await TokenRequestAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refresh,
            ["client_id"] = Hub.Settings.SpotifyClientId.Trim()
        });
        StoreToken(doc.RootElement);
        return _access!;
    }

    // ------------------------------------------------------------------
    //  Chamadas à API
    // ------------------------------------------------------------------
    async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpMethod method, string path, object? json = null)
    {
        using var req = new HttpRequestMessage(method, path.StartsWith("http") ? path : Api + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync());
        if (json != null) req.Content = new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    /// <summary>A música que está tocando agora na sua conta (null se nada estiver tocando).</summary>
    public async Task<SpotifyTrack?> CurrentTrackAsync()
    {
        var (status, body) = await CallAsync(HttpMethod.Get, "/me/player/currently-playing");
        if (status == HttpStatusCode.NoContent || string.IsNullOrWhiteSpace(body)) return null;
        if (status != HttpStatusCode.OK) throw new InvalidOperationException(Friendly(body, status));

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) return null;

        var uri = item.TryGetProperty("uri", out var u) ? u.GetString() : null;
        if (uri == null || !uri.StartsWith("spotify:track:", StringComparison.Ordinal)) return null;   // anúncio / podcast

        var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var artist = "";
        if (item.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array && arts.GetArrayLength() > 0 &&
            arts[0].TryGetProperty("name", out var an)) artist = an.GetString() ?? "";
        return new SpotifyTrack(uri, name, artist);
    }

    /// <summary>Endereço da capa da música (vazio se não achar). Usado quando o Windows não entrega a capa.</summary>
    public async Task<string> CoverAsync(string title, string artist)
    {
        var (status, body) = await CallAsync(HttpMethod.Get, "/me/player/currently-playing");
        if (status == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("item", out var item) && CoverOf(item, title) is { Length: > 0 } url) return url;
        }

        // pausada há muito tempo, ou a conta ainda está na música anterior: procura pelo nome
        var q = Uri.EscapeDataString($"track:\"{title}\" artist:\"{artist}\"");
        (status, body) = await CallAsync(HttpMethod.Get, $"/search?type=track&limit=5&q={q}");
        if (status != HttpStatusCode.OK) return "";
        using var found = JsonDocument.Parse(body);
        if (!found.RootElement.TryGetProperty("tracks", out var t) || !t.TryGetProperty("items", out var items)) return "";
        foreach (var i in items.EnumerateArray())
            if (CoverOf(i, title) is { Length: > 0 } url) return url;
        return "";
    }

    static string CoverOf(JsonElement track, string title) =>
        track.ValueKind == JsonValueKind.Object &&
        track.TryGetProperty("name", out var n) && string.Equals(n.GetString(), title, StringComparison.OrdinalIgnoreCase) &&
        track.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.Object ? SmallImage(album) : "";

    public static Task<byte[]> DownloadAsync(string url) => Http.GetByteArrayAsync(url);

    /// <summary>Playlists que você pode editar (suas ou colaborativas).</summary>
    public async Task<List<SpotifyPlaylist>> PlaylistsAsync(bool force = false)
    {
        if (!force && _cache != null && (DateTime.UtcNow - _cacheAt).TotalSeconds < 90) return _cache;

        if (_userId == null)
        {
            var (st, body) = await CallAsync(HttpMethod.Get, "/me");
            if (st == HttpStatusCode.OK)
            {
                using var d = JsonDocument.Parse(body);
                _userId = d.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
            }
            else if (st == HttpStatusCode.Unauthorized || st == HttpStatusCode.Forbidden)
                throw new InvalidOperationException(Friendly(body, st));
        }

        var list = new List<SpotifyPlaylist>();
        string? next = "/me/playlists?limit=50";
        for (int page = 0; next != null && page < 6; page++)
        {
            var (status, body) = await CallAsync(HttpMethod.Get, next);
            if (status != HttpStatusCode.OK) throw new InvalidOperationException(Friendly(body, status));

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("items", out var items))
            {
                foreach (var p in items.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var id = p.TryGetProperty("id", out var i) ? i.GetString() : null;
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (id == null || name == null) continue;

                    bool collab = p.TryGetProperty("collaborative", out var c) && c.ValueKind == JsonValueKind.True;
                    string? owner = p.TryGetProperty("owner", out var o) && o.TryGetProperty("id", out var oi) ? oi.GetString() : null;
                    if (_userId != null && owner != _userId && !collab) continue;   // só dá para editar as suas

                    list.Add(new SpotifyPlaylist(id, name, SmallImage(p), CountOf(p)));
                }
            }
            next = root.TryGetProperty("next", out var nx) && nx.ValueKind == JsonValueKind.String ? nx.GetString() : null;
        }

        _cache = list; _cacheAt = DateTime.UtcNow;
        return list;
    }

    /// <summary>A menor capa que ainda fica nítida em 44 px.</summary>
    static string SmallImage(JsonElement p)
    {
        if (!p.TryGetProperty("images", out var imgs) || imgs.ValueKind != JsonValueKind.Array) return "";
        string best = "";
        int bestW = int.MaxValue;
        foreach (var i in imgs.EnumerateArray())
        {
            var url = i.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (string.IsNullOrEmpty(url)) continue;
            int w = i.TryGetProperty("width", out var we) && we.ValueKind == JsonValueKind.Number ? we.GetInt32() : 640;
            if (best.Length == 0 || (w >= 90 && w < bestW)) { best = url; bestW = w >= 90 ? w : int.MaxValue; }
        }
        return best;
    }

    static int CountOf(JsonElement p)
    {
        foreach (var key in new[] { "items", "tracks" })          // nome novo e nome antigo
            if (p.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.Object &&
                t.TryGetProperty("total", out var n) && n.ValueKind == JsonValueKind.Number) return n.GetInt32();
        return -1;
    }

    /// <summary>A música já está na playlist? Olha até 1.000 faixas; se o Spotify não responder, segue como "não".</summary>
    public async Task<bool> ContainsAsync(string playlistId, string trackUri)
    {
        try
        {
            string route = "items";
            for (int page = 0; page < 10; page++)
            {
                var query = $"?limit=100&offset={page * 100}";
                var (status, body) = await CallAsync(HttpMethod.Get, $"/playlists/{playlistId}/{route}{query}");
                if (page == 0 && status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                {
                    route = "tracks";
                    (status, body) = await CallAsync(HttpMethod.Get, $"/playlists/{playlistId}/{route}{query}");
                }
                if (status != HttpStatusCode.OK) return false;
                if (body.Contains("\"" + trackUri + "\"", StringComparison.Ordinal)) return true;
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("next", out var nx) || nx.ValueKind != JsonValueKind.String) return false;
            }
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
        catch (JsonException) { }
        return false;
    }

    /// <summary>Cria uma playlist particular na sua conta.</summary>
    public async Task<SpotifyPlaylist> CreatePlaylistAsync(string name)
    {
        var payload = new { name, @public = false };
        var (status, body) = await CallAsync(HttpMethod.Post, "/me/playlists", payload);
        if (status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed && _userId != null)
            (status, body) = await CallAsync(HttpMethod.Post, $"/users/{Uri.EscapeDataString(_userId)}/playlists", payload);
        if (status != HttpStatusCode.Created && status != HttpStatusCode.OK)
            throw new InvalidOperationException(Friendly(body, status));
        using var doc = JsonDocument.Parse(body);
        _cache = null;
        return new SpotifyPlaylist(doc.RootElement.GetProperty("id").GetString()!, name, "", 0);
    }

    public async Task AddToPlaylistAsync(string playlistId, string trackUri)
    {
        var payload = new { uris = new[] { trackUri } };
        // Em 2026 o Spotify renomeou /tracks para /items; tenta o novo e cai no antigo se não existir.
        var (status, body) = await CallAsync(HttpMethod.Post, $"/playlists/{playlistId}/items", payload);
        if (status == HttpStatusCode.NotFound || status == HttpStatusCode.MethodNotAllowed)
            (status, body) = await CallAsync(HttpMethod.Post, $"/playlists/{playlistId}/tracks", payload);

        if (status != HttpStatusCode.Created && status != HttpStatusCode.OK)
            throw new InvalidOperationException(Friendly(body, status));
        _cache = null;                                             // a contagem de músicas mudou
    }

    // ------------------------------------------------------------------
    //  Reprodução (comandos da IA): precisa de Spotify Premium e das permissões novas
    // ------------------------------------------------------------------
    static void OpenApp()
    {
        try { Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true }); } catch { }
    }

    static string PlayerError(string body, HttpStatusCode status)
    {
        var msg = ErrorText(body, (int)status);
        if (msg.Contains("scope", StringComparison.OrdinalIgnoreCase))
            return "o Spotify precisa de novas permissões: abra ⚙ Configurações → Spotify, clique em Reconectar e autorize de novo.";
        if (msg.Contains("premium", StringComparison.OrdinalIgnoreCase))
            return "o Spotify só deixa controlar a reprodução de fora do app com conta Premium.";
        if (status == HttpStatusCode.NotFound)
            return "o Spotify não tem um dispositivo ativo. Abra o app e tente de novo.";
        return Friendly(body, status);
    }

    public async Task<List<SpotifyDevice>> DevicesAsync()
    {
        var (status, body) = await CallAsync(HttpMethod.Get, "/me/player/devices");
        if (status != HttpStatusCode.OK) throw new InvalidOperationException(PlayerError(body, status));

        var list = new List<SpotifyDevice>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("devices", out var arr))
        {
            foreach (var d in arr.EnumerateArray())
            {
                var id = d.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
                if (id == null) continue;   // dispositivo restrito
                var name = d.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var type = d.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                bool active = d.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.True;
                list.Add(new SpotifyDevice(id, name, type, active));
            }
        }
        return list;
    }

    /// <summary>Acha o Spotify do computador (abre o app e espera se preciso) e devolve o id do dispositivo.</summary>
    async Task<string> EnsureDeviceAsync(CancellationToken ct)
    {
        for (int i = 0; i < 25; i++)
        {
            ct.ThrowIfCancellationRequested();
            var devs = await DevicesAsync();
            var d = devs.FirstOrDefault(x => x.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase))
                    ?? devs.FirstOrDefault(x => x.Active)
                    ?? devs.FirstOrDefault();
            if (d != null) return d.Id;
            if (i == 0) OpenApp();
            await Task.Delay(1000, ct);
        }
        throw new InvalidOperationException("não achei o Spotify aberto. Abra o app e tente de novo.");
    }

    async Task PlayUrisAsync(string deviceId, List<string> uris)
    {
        var path = "/me/player/play?device_id=" + Uri.EscapeDataString(deviceId);
        var (status, body) = await CallAsync(HttpMethod.Put, path, new { uris });
        if (status == HttpStatusCode.NotFound)   // o dispositivo pode levar um instante para "acordar"
        {
            await Task.Delay(1500);
            (status, body) = await CallAsync(HttpMethod.Put, path, new { uris });
        }
        if (status != HttpStatusCode.NoContent && status != HttpStatusCode.OK && status != HttpStatusCode.Accepted)
            throw new InvalidOperationException(PlayerError(body, status));
    }

    /// <summary>Toca as músicas curtidas (até 50 na fila, em ordem ou embaralhadas).</summary>
    public async Task<string> PlayLikedAsync(bool shuffle, CancellationToken ct = default)
    {
        var device = await EnsureDeviceAsync(ct);

        var (status, body) = await CallAsync(HttpMethod.Get, "/me/tracks?limit=1");
        if (status != HttpStatusCode.OK) throw new InvalidOperationException(PlayerError(body, status));
        int total;
        using (var d0 = JsonDocument.Parse(body))
            total = d0.RootElement.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
        if (total == 0) throw new InvalidOperationException("você ainda não tem músicas curtidas");

        int offset = shuffle && total > 50 ? Random.Shared.Next(0, total - 49) : 0;
        (status, body) = await CallAsync(HttpMethod.Get, $"/me/tracks?limit=50&offset={offset}");
        if (status != HttpStatusCode.OK) throw new InvalidOperationException(PlayerError(body, status));

        var uris = new List<string>();
        using (var doc = JsonDocument.Parse(body))
        {
            if (doc.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var it in items.EnumerateArray())
                {
                    if (it.TryGetProperty("track", out var tr) && tr.ValueKind == JsonValueKind.Object &&
                        tr.TryGetProperty("uri", out var u) && u.GetString() is string s &&
                        s.StartsWith("spotify:track:", StringComparison.Ordinal))
                        uris.Add(s);
                }
            }
        }
        if (uris.Count == 0) throw new InvalidOperationException("não consegui ler suas músicas curtidas");

        if (shuffle) Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(uris));

        await PlayUrisAsync(device, uris);
        return shuffle
            ? $"Tocando suas curtidas em ordem aleatória ({uris.Count} músicas na fila)"
            : $"Tocando suas músicas curtidas ({uris.Count} na fila)";
    }

    /// <summary>Inicia a reprodução de uma playlist pelo contexto Spotify.</summary>
    public async Task<string> PlayPlaylistAsync(string playlistId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
            throw new InvalidOperationException("faltou informar a playlist");

        var device = await EnsureDeviceAsync(ct);
        var path = "/me/player/play?device_id=" + Uri.EscapeDataString(device);
        var contextUri = "spotify:playlist:" + playlistId;
        var (status, body) = await CallAsync(HttpMethod.Put, path, new { context_uri = contextUri });
        if (status == HttpStatusCode.NotFound)
        {
            await Task.Delay(1500, ct);
            (status, body) = await CallAsync(HttpMethod.Put, path, new { context_uri = contextUri });
        }
        if (status != HttpStatusCode.NoContent && status != HttpStatusCode.OK && status != HttpStatusCode.Accepted)
            throw new InvalidOperationException(PlayerError(body, status));

        return "Reproduzindo sua playlist no Spotify.";
    }

    /// <summary>Procura uma música/artista e toca o primeiro resultado.</summary>
    public async Task<string> PlaySearchAsync(string query, CancellationToken ct = default)
    {
        var device = await EnsureDeviceAsync(ct);

        var (status, body) = await CallAsync(HttpMethod.Get, "/search?type=track&limit=5&q=" + Uri.EscapeDataString(query));
        if (status != HttpStatusCode.OK) throw new InvalidOperationException(PlayerError(body, status));

        string? uri = null, name = null, artist = null;
        using (var doc = JsonDocument.Parse(body))
        {
            if (doc.RootElement.TryGetProperty("tracks", out var tracks) &&
                tracks.TryGetProperty("items", out var items))
            {
                foreach (var it in items.EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) continue;
                    var u = it.TryGetProperty("uri", out var ue) ? ue.GetString() : null;
                    if (u == null || !u.StartsWith("spotify:track:", StringComparison.Ordinal)) continue;
                    uri = u;
                    name = it.TryGetProperty("name", out var ne) ? ne.GetString() : null;
                    if (it.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array && arts.GetArrayLength() > 0 &&
                        arts[0].TryGetProperty("name", out var an)) artist = an.GetString();
                    break;
                }
            }
        }
        if (uri == null) throw new InvalidOperationException($"não achei “{query}” no Spotify");

        await PlayUrisAsync(device, new List<string> { uri });
        return $"Tocando {name}" + (string.IsNullOrEmpty(artist) ? "" : " — " + artist);
    }

    // ------------------------------------------------------------------
    static string Friendly(string body, HttpStatusCode status)
    {
        var msg = ErrorText(body, (int)status);
        return status switch
        {
            HttpStatusCode.Unauthorized => "Sessão do Spotify expirada. Reconecte em ⚙️ Configurações. (" + msg + ")",
            HttpStatusCode.Forbidden => "O Spotify recusou (403). Em modo de desenvolvimento, seu e-mail precisa estar em " +
                                        "\"User Management\" do app e o dono do app precisa ter Premium. (" + msg + ")",
            HttpStatusCode.TooManyRequests => "Muitos pedidos ao Spotify. Espere um pouco. (" + msg + ")",
            _ => msg
        };
    }

    static string ErrorText(string json, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m)) return m.GetString() ?? $"HTTP {status}";
                if (e.ValueKind == JsonValueKind.String)
                {
                    var d = r.TryGetProperty("error_description", out var ed) ? ed.GetString() : null;
                    return d != null ? $"{e.GetString()}: {d}" : e.GetString() ?? $"HTTP {status}";
                }
            }
        }
        catch { }
        return $"HTTP {status}";
    }

    static string RandomUrlSafe(int bytes) => B64Url(RandomNumberGenerator.GetBytes(bytes));

    static string B64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
