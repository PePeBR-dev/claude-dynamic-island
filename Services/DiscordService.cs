using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed record DiscordPerson(string Id, string Name, string Avatar, bool Muted, bool Deafened);

/// <summary>
/// Conversa com o Discord aberto neste PC (RPC local, por named pipe): canal de voz atual, quem está nele,
/// quem está falando, mudo, ensurdecer e sair. Login PKCE, sem segredo guardado no app.
/// O Discord só libera isso para o dono do app criado no portal dele (ou para os testadores desse app).
/// Tudo roda na thread da tela; só a espera do pipe e da rede é assíncrona.
/// </summary>
public sealed class DiscordService : INotifyPropertyChanged
{
    public const string RedirectUri = "http://127.0.0.1";
    static readonly string[] Scopes = { "rpc", "identify", "rpc.voice.read", "rpc.voice.write" };
    const string CameraScope = "rpc.video.write";
    static readonly string[] ChannelEvents = { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP" };
    static readonly HttpClient Http = MakeHttp();

    // trocáveis nos testes
    internal static string PipeName = "discord-ipc-";
    internal static string TokenUrl = "https://discord.com/api/v10/oauth2/token";
    internal static Func<bool> DiscordRunning = () =>
        new[] { "Discord", "DiscordPTB", "DiscordCanary" }.Any(n =>
        {
            var list = Process.GetProcessesByName(n);
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        });
    internal static TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    sealed class RpcException(string message) : Exception(message);
    sealed class LoginExpiredException() : Exception("O login do Discord venceu. Clique em Reconectar.");

    NamedPipeClientStream? _pipe;
    readonly SemaphoreSlim _write = new(1, 1);
    readonly Dictionary<string, TaskCompletionSource<JsonElement>> _waiting = new();
    readonly HashSet<string> _speaking = new();
    TaskCompletionSource<bool>? _ready;
    CancellationTokenSource? _loop;
    string? _subscribed;          // canal cujos eventos estamos ouvindo
    bool _refreshing, _refreshAgain;

    public bool HasClientId => Hub.Settings.DiscordClientId.Trim().Length > 0;
    /// <summary>Você já autorizou a ilha (o Discord pode estar fechado agora).</summary>
    public bool IsLinked => Hub.Settings.DiscordRefresh.Length > 0;
    /// <summary>Falando com o Discord neste momento.</summary>
    public bool IsOnline { get; private set; }
    public string UserName { get; private set; } = "";
    public string ChannelId { get; private set; } = "";
    public string ChannelName { get; private set; } = "";
    public bool InChannel => ChannelId.Length > 0;
    public bool Muted { get; private set; }
    public bool Deafened { get; private set; }
    /// <summary>O Discord deixou a ilha ligar e desligar a câmera.</summary>
    public bool CanUseCamera { get; private set; }
    /// <summary>Estimativa: o Discord não informa a câmera, então vale desligada ao entrar e troca a cada clique na ilha.</summary>
    public bool CameraOn { get; private set; }
    public string LastError { get; private set; } = "";
    public IReadOnlyList<DiscordPerson> People { get; private set; } = Array.Empty<DiscordPerson>();
    public bool IsSpeaking(string id) => _speaking.Contains(id);

    static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ClaudeIsland/1.0 (+https://github.com/PePeBR-dev/claude-dynamic-island)");
        return h;
    }

    // ------------------------------------------------------------------
    //  Ligar / desligar
    // ------------------------------------------------------------------
    /// <summary>Ao abrir a ilha: se já foi autorizada, fica conectada e reconecta quando o Discord reabrir.</summary>
    public void Start()
    {
        if (!IsLinked || _loop != null) return;
        _loop = new CancellationTokenSource();
        _ = KeepConnectedAsync(_loop.Token);
    }

    /// <summary>Primeira autorização: o próprio Discord mostra a janela "Autorizar".</summary>
    public async Task<(bool Ok, string Message)> ConnectAsync()
    {
        var id = Hub.Settings.DiscordClientId.Trim();
        if (id.Length == 0) return (false, "Cole o Client ID do Discord primeiro.");
        if (!id.All(char.IsAsciiDigit)) return (false, "O Client ID do Discord só tem números. Confira se copiou o campo certo.");
        StopLoop();
        try
        {
            if (!await OpenAsync(id, CancellationToken.None)) return (false, "Abra o Discord neste PC e tente de novo.");

            var verifier = B64Url(RandomNumberGenerator.GetBytes(48));
            Task<JsonElement> Ask(string[] scopes) => SendAsync("AUTHORIZE", new
            {
                client_id = id,
                scopes,
                code_challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                code_challenge_method = "S256"
            }, timeoutSeconds: 180);

            JsonElement auth;
            try { auth = await Ask(Scopes.Append(CameraScope).ToArray()); }
            catch (RpcException ex) when (ex.Message.Contains("scope", StringComparison.OrdinalIgnoreCase))
            {
                auth = await Ask(Scopes);             // sem a permissão da câmera, o resto continua funcionando
            }
            var code = Str(auth, "code");
            if (code.Length == 0) return Fail("O Discord não devolveu a autorização.");

            await TokenAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri,
                ["client_id"] = id, ["code_verifier"] = verifier
            });
            await LoginAsync();
            LastError = "";
            _loop = new CancellationTokenSource();
            _ = KeepConnectedAsync(_loop.Token);      // a partir daqui cuida da reconexão
            return (true, "Conectado ✓");
        }
        catch (Exception ex) { return Fail(Explain(ex)); }

        (bool, string) Fail(string m) { Close(); Start(); return (false, m); }   // um login antigo que ainda valha volta a funcionar
    }

    public void Disconnect()
    {
        StopLoop();
        Forget();
        LastError = "";
        Changed();
    }

    static void Forget()
    {
        Hub.Settings.DiscordRefresh = "";
        Hub.Settings.DiscordAccess = "";
        Hub.Settings.Save();
    }

    void StopLoop()
    {
        _loop?.Cancel();
        _loop = null;
        Close();
    }

    async Task KeepConnectedAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!IsOnline && DiscordRunning())
                {
                    try
                    {
                        if (await OpenAsync(Hub.Settings.DiscordClientId.Trim(), ct))
                        {
                            await LoginAsync();
                            LastError = "";
                            Changed();
                        }
                    }
                    catch (LoginExpiredException ex)
                    {
                        if (ct.IsCancellationRequested) return;
                        Forget();
                        StopLoop();
                        LastError = ex.Message;
                        Changed();
                        return;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { Close(); LastError = Explain(ex); Changed(); }
                }
                await Task.Delay(RetryDelay, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Abre o pipe do Discord e faz o aperto de mão. Falso = não há Discord aberto.</summary>
    async Task<bool> OpenAsync(string clientId, CancellationToken ct)
    {
        Close();
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", PipeName + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await pipe.ConnectAsync(150, ct); }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { pipe.Dispose(); continue; }
            catch { pipe.Dispose(); throw; }

            _pipe = pipe;
            var ready = _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = ReadLoopAsync(pipe);
            await WriteAsync(pipe, 0, JsonSerializer.Serialize(new { v = 1, client_id = clientId }));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            return true;
        }
        return false;
    }

    async Task LoginAsync()
    {
        var me = await SendAsync("AUTHENTICATE", new { access_token = await AccessTokenAsync() });
        if (me.TryGetProperty("user", out var u)) UserName = DisplayName(u);
        CanUseCamera = me.TryGetProperty("scopes", out var granted) && granted.ValueKind == JsonValueKind.Array &&
                       granted.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == CameraScope);

        await SendAsync("SUBSCRIBE", new { }, "VOICE_CHANNEL_SELECT");
        await SendAsync("SUBSCRIBE", new { }, "VOICE_SETTINGS_UPDATE");
        ReadVoiceSettings(await SendAsync("GET_VOICE_SETTINGS", new { }));
        IsOnline = true;
        await RefreshChannelAsync();
    }

    // ------------------------------------------------------------------
    //  Botões
    // ------------------------------------------------------------------
    public Task ToggleMuteAsync() => DoAsync("SET_VOICE_SETTINGS", new { mute = !Muted });
    public Task ToggleDeafAsync() => DoAsync("SET_VOICE_SETTINGS", new { deaf = !Deafened });
    /// <summary>Liga ou desliga. O Discord não informa se a câmera está ligada, só aceita a troca.</summary>
    public async Task ToggleCameraAsync()
    {
        if (!await DoAsync("TOGGLE_VIDEO", new { })) return;
        CameraOn = !CameraOn;
        Changed();
    }
    public Task LeaveAsync() => DoAsync("SELECT_VOICE_CHANNEL", new { channel_id = (string?)null });

    /// <returns>Verdadeiro se o Discord aceitou o comando.</returns>
    async Task<bool> DoAsync(string cmd, object args)
    {
        if (!IsOnline) return false;
        bool accepted = false;
        try
        {
            var r = await SendAsync(cmd, args);
            accepted = true;
            LastError = "";
            if (cmd == "SET_VOICE_SETTINGS") ReadVoiceSettings(r);
            else await RefreshChannelAsync();
        }
        catch (Exception ex) { LastError = Explain(ex); }
        Changed();
        return accepted;
    }

    // ------------------------------------------------------------------
    //  Canal de voz
    // ------------------------------------------------------------------
    async Task RefreshChannelAsync()
    {
        if (_refreshing) { _refreshAgain = true; return; }     // vários avisos juntos viram uma consulta só
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                var c = await SendAsync("GET_SELECTED_VOICE_CHANNEL", new { });
                var id = Str(c, "id");
                if (id != _subscribed) await FollowAsync(id);
                if (id != ChannelId) CameraOn = false;
                ChannelId = id;
                ChannelName = id.Length == 0 ? "" : Str(c, "name") is { Length: > 0 } n ? n : "Chamada";
                People = ReadPeople(c);
                _speaking.RemoveWhere(s => People.All(p => p.Id != s));
                Changed();
            } while (_refreshAgain);
        }
        finally { _refreshing = false; }
    }

    async Task FollowAsync(string id)
    {
        var old = _subscribed;
        _subscribed = id;
        _speaking.Clear();
        foreach (var ev in ChannelEvents)
        {
            if (!string.IsNullOrEmpty(old))
                try { await SendAsync("UNSUBSCRIBE", new { channel_id = old }, ev); } catch (RpcException) { }
            if (id.Length > 0) await SendAsync("SUBSCRIBE", new { channel_id = id }, ev);
        }
    }

    static List<DiscordPerson> ReadPeople(JsonElement channel)
    {
        var list = new List<DiscordPerson>();
        if (channel.ValueKind != JsonValueKind.Object || !channel.TryGetProperty("voice_states", out var states) ||
            states.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in states.EnumerateArray())
        {
            if (!s.TryGetProperty("user", out var u)) continue;
            s.TryGetProperty("voice_state", out var v);
            var id = Str(u, "id");
            var hash = Str(u, "avatar");
            var nick = Str(s, "nick");
            list.Add(new DiscordPerson(id, nick.Length > 0 ? nick : DisplayName(u),
                hash.Length > 0 ? $"https://cdn.discordapp.com/avatars/{id}/{hash}.png?size=128"
                    : $"https://cdn.discordapp.com/embed/avatars/{(ulong.TryParse(id, out var n) ? (n >> 22) % 6 : 0)}.png",   // sem foto: a padrão do Discord
                Bool(v, "self_mute") || Bool(v, "mute"), Bool(v, "self_deaf") || Bool(v, "deaf")));
        }
        return list;
    }

    void ReadVoiceSettings(JsonElement d)
    {
        // só o que veio: o Discord pode mandar respostas parciais
        if (Has(d, "deaf")) Deafened = Bool(d, "deaf");
        if (Has(d, "mute")) Muted = Bool(d, "mute");
    }

    async Task OnEventAsync(string ev, JsonElement d)
    {
        try
        {
            switch (ev)
            {
                case "VOICE_SETTINGS_UPDATE": ReadVoiceSettings(d); Changed(); break;
                case "SPEAKING_START": if (_speaking.Add(Str(d, "user_id"))) Changed(); break;
                case "SPEAKING_STOP": if (_speaking.Remove(Str(d, "user_id"))) Changed(); break;
                case "VOICE_CHANNEL_SELECT" or "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE" or "VOICE_STATE_DELETE":
                    if (IsOnline) await RefreshChannelAsync();
                    break;
            }
        }
        catch (Exception ex) { LastError = Explain(ex); Changed(); }
    }

    // ------------------------------------------------------------------
    //  Mensagens: [tipo:int32][tamanho:int32][json]
    // ------------------------------------------------------------------
    async Task<JsonElement> SendAsync(string cmd, object args, string? evt = null, int timeoutSeconds = 10)
    {
        var pipe = _pipe ?? throw new IOException("o Discord foi fechado.");
        var nonce = Guid.NewGuid().ToString();
        var tcs = _waiting[nonce] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await WriteAsync(pipe, 1, evt == null
                ? JsonSerializer.Serialize(new { nonce, cmd, args })
                : JsonSerializer.Serialize(new { nonce, cmd, evt, args }));
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        }
        finally { _waiting.Remove(nonce); }
    }

    async Task WriteAsync(Stream pipe, int op, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var buf = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf, op);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), body.Length);
        body.CopyTo(buf, 8);
        await _write.WaitAsync();
        try { await pipe.WriteAsync(buf); await pipe.FlushAsync(); }
        finally { _write.Release(); }
    }

    async Task ReadLoopAsync(NamedPipeClientStream pipe)
    {
        string reason = "o Discord foi fechado.";
        try
        {
            var head = new byte[8];
            while (true)
            {
                await pipe.ReadExactlyAsync(head);
                int op = BinaryPrimitives.ReadInt32LittleEndian(head), len = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
                if (len is < 0 or > 16 * 1024 * 1024) throw new IOException("resposta inesperada do Discord.");
                var body = new byte[len];
                await pipe.ReadExactlyAsync(body);

                if (op == 3) { await WriteAsync(pipe, 4, Encoding.UTF8.GetString(body)); continue; }
                if (op is not (1 or 2)) continue;
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (op == 2) { if (Str(root, "message") is { Length: > 0 } m) reason = m; break; }

                var data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
                string evt = Str(root, "evt"), nonce = Str(root, "nonce");
                if (nonce.Length > 0 && _waiting.TryGetValue(nonce, out var tcs))
                {
                    if (evt == "ERROR") tcs.TrySetException(new RpcException(Str(data, "message")));
                    else tcs.TrySetResult(data);
                }
                else if (evt == "READY") _ready?.TrySetResult(true);
                else if (Str(root, "cmd") == "DISPATCH") _ = OnEventAsync(evt, data);   // não pode travar a leitura
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
        catch (Exception ex) { reason = ex.Message; }
        if (ReferenceEquals(pipe, _pipe)) { Close(reason); Changed(); }
    }

    void Close(string reason = "a conexão foi encerrada.")
    {
        var pipe = _pipe;
        _pipe = null;
        IsOnline = false;
        _subscribed = null;
        ChannelId = ChannelName = "";
        CameraOn = false;
        People = Array.Empty<DiscordPerson>();
        _speaking.Clear();
        var ex = new IOException(reason);
        _ready?.TrySetException(ex);
        _ = _ready?.Task.Exception;                 // já tratado por quem esperava
        _ready = null;
        foreach (var w in _waiting.Values.ToArray()) { w.TrySetException(ex); _ = w.Task.Exception; }
        pipe?.Dispose();
    }

    // ------------------------------------------------------------------
    //  Token
    // ------------------------------------------------------------------
    async Task<string> AccessTokenAsync()
    {
        var s = Hub.Settings;
        if (s.DiscordAccess.Length > 0 && DateTime.UtcNow < s.DiscordExpires) return s.DiscordAccess;
        await TokenAsync(new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = s.DiscordRefresh, ["client_id"] = s.DiscordClientId.Trim()
        });
        return s.DiscordAccess;
    }

    static async Task TokenAsync(Dictionary<string, string> form)
    {
        using var resp = await Http.PostAsync(TokenUrl, new FormUrlEncodedContent(form));
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            if (body.Contains("invalid_client"))
                throw new RpcException("ligue a opção Public Client na página OAuth2 do seu app no portal do Discord.");
            if (body.Contains("invalid_grant") && form["grant_type"] == "refresh_token") throw new LoginExpiredException();
            if (body.Contains("redirect_uri") || body.Contains("invalid_grant"))
                throw new RpcException($"confira se o Redirect do app no portal do Discord é exatamente {RedirectUri}");
            throw new RpcException($"o Discord respondeu com erro {(int)resp.StatusCode}.");
        }
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        var s = Hub.Settings;
        s.DiscordAccess = Str(r, "access_token");
        if (Str(r, "refresh_token") is { Length: > 0 } refresh) s.DiscordRefresh = refresh;
        s.DiscordExpires = DateTime.UtcNow.AddSeconds((r.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 604800) - 300);
        s.Save();
    }

    // ------------------------------------------------------------------
    static string Explain(Exception ex) => ex switch
    {
        TimeoutException => "o Discord demorou demais para responder.",
        HttpRequestException or TaskCanceledException => "sem conexão com o site do Discord.",
        _ when ex.Message.Contains("Invalid Client ID", StringComparison.OrdinalIgnoreCase) => "esse Client ID não existe no Discord.",
        _ => ex.Message
    };

    static string DisplayName(JsonElement u) => Str(u, "global_name") is { Length: > 0 } g ? g : Str(u, "username");
    static bool Has(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out _);
    static bool Bool(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    static string Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
