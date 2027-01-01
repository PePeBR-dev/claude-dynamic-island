using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeIsland.Services;

public enum HideMode { Auto, AlwaysVisible, AlwaysHidden }

public sealed class AppSettings
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeIsland");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public string ApiKeyProtected { get; set; } = "";
    public string Model { get; set; } = "claude-sonnet-5-5";
    public bool ShareContext { get; set; } = true;
    public string City { get; set; } = "";
    /// <summary>Chave da Google Weather API (Google Cloud), protegida com DPAPI. Vazia = usa o Open-Meteo.</summary>
    public string GoogleWeatherKeyProtected { get; set; } = "";
    public bool PreferSpotify { get; set; } = true;
    /// <summary>Só Spotify e YouTube Music aparecem na música; vídeos e outros sons são ignorados.</summary>
    public bool OnlyMusicApps { get; set; }
    /// <summary>Mostra a música tocando na ilha fechada e um aviso rápido ao trocar de faixa.</summary>
    public bool MusicInPill { get; set; } = true;
    /// <summary>Some por completo enquanto um jogo ou vídeo está em tela cheia.</summary>
    public bool HideInFullscreen { get; set; } = true;
    /// <summary>Painel da letra aberto na aba de música.</summary>
    public bool ShowLyrics { get; set; } = false;
    /// <summary>Deixa a IA executar comandos no PC (abrir apps/sites, música, volume) quando o usuário pede.</summary>
    public bool AllowPcActions { get; set; } = true;

    // Plano de energia ativo antes de ligar o Modo Jogo (vazio = modo desligado).
    public string GamePrevScheme { get; set; } = "";

    // ---------- Várias IAs ----------
    /// <summary>O Claude Code deste PC está com a conta do Claude conectada.</summary>
    public bool ClaudeCodeConnected { get; set; } = false;
    /// <summary>Chaves de API por IA (id → chave protegida com DPAPI). O Claude também aceita a chave antiga (ApiKeyProtected).</summary>
    public Dictionary<string, string> KeysProtected { get; set; } = new();
    public Dictionary<string, string> Models { get; set; } = new();
    public string ActiveProvider { get; set; } = "claude";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AiMode AiMode { get; set; } = AiMode.Manual;

    // ---------- Spotify (adicionar a playlist) ----------
    public string SpotifyClientId { get; set; } = "";
    public string SpotifyRefreshProtected { get; set; } = "";
    public string SpotifyLastPlaylistId { get; set; } = "";
    /// <summary>ID da playlist aberta quando você pede "abra minha playlist" (vazio = a IA pergunta qual).</summary>
    public string SpotifyDefaultPlaylist { get; set; } = "";

    // ---------- Discord (canal de voz) ----------
    public string DiscordClientId { get; set; } = "";
    public string DiscordRefreshProtected { get; set; } = "";
    public string DiscordAccessProtected { get; set; } = "";
    public DateTime DiscordExpires { get; set; } = DateTime.MinValue;

    [JsonIgnore]
    public string DiscordRefresh { get => Unprotect(DiscordRefreshProtected); set => DiscordRefreshProtected = Protect(value); }
    [JsonIgnore]
    public string DiscordAccess { get => Unprotect(DiscordAccessProtected); set => DiscordAccessProtected = Protect(value); }

    [JsonIgnore]
    public string GoogleWeatherKey
    {
        get
        {
            var k = Unprotect(GoogleWeatherKeyProtected);
            return string.IsNullOrWhiteSpace(k) ? (Environment.GetEnvironmentVariable("GOOGLE_WEATHER_API_KEY") ?? "") : k;
        }
        set => GoogleWeatherKeyProtected = Protect(value?.Trim() ?? "");
    }

    [JsonIgnore]
    public string SpotifyRefresh
    {
        get => Unprotect(SpotifyRefreshProtected);
        set => SpotifyRefreshProtected = Protect(value);
    }

    // ---------- Dock (barra de tarefas pequena e centralizada) ----------
    public bool DockEnabled { get; set; } = false;
    public bool DockHideTaskbar { get; set; } = true;
    /// <summary>Marca interna: a barra do Windows foi escondida por nós (para restaurar se o app fechar de forma abrupta).</summary>
    public bool DockTaskbarHidden { get; set; } = false;
    // Estado original da AppBar para restaurar a preferência do usuário ao desligar o dock.
    public uint DockOriginalAppBarState { get; set; } = 0;
    public bool DockAppBarStateCaptured { get; set; } = false;
    public List<string> DockPinned { get; set; } = new();
    /// <summary>O dock já recebeu, uma vez, os apps fixados na barra do Windows.</summary>
    public bool DockSeeded { get; set; } = false;
    // ---------- Menu Iniciar da ilha (precisa do dock ligado) ----------
    public bool StartMenuEnabled { get; set; } = true;
    public bool StartSeeded { get; set; } = false;
    public List<string> StartPinned { get; set; } = new();
    public List<string> StartRecent { get; set; } = new();

    // ---------- Abas ----------
    /// <summary>Parar o mouse em cima de uma aba já abre, sem clicar.</summary>
    public bool TabsOnHover { get; set; }
    /// <summary>Ordem escolhida das abas (vazia = original).</summary>
    public List<string> TabOrder { get; set; } = new();
    /// <summary>Abas que você escondeu.</summary>
    public List<string> HiddenTabs { get; set; } = new();

    // ---------- Copiados e pastas ----------
    /// <summary>Guarda (só na memória) o que você copia, para a aba Copiados.</summary>
    public bool ClipboardHistory { get; set; } = true;
    public bool FoldersSeeded { get; set; } = false;
    public List<FolderLink> Folders { get; set; } = new();

    // ---------- Wallpaper Engine ----------
    public string WallpaperExe { get; set; } = "";
    public List<string> WallpaperRecent { get; set; } = new();

    // ---------- Voz ----------
    public bool VoiceAutoSend { get; set; } = true;
    public bool VoiceAutoStop { get; set; } = true;
    public string VoiceLanguage { get; set; } = "pt";
    /// <summary>-1 = microfone padrão do Windows; 0, 1, 2… = dispositivo específico.</summary>
    public int VoiceDevice { get; set; } = -1;
    /// <summary>Atalho global para falar. Padrão: Pause/Break (VK 0x13), sem modificadores (1=Alt, 2=Ctrl, 4=Shift, 8=Win).</summary>
    public bool HotkeyEnabled { get; set; } = true;
    public int HotkeyVk { get; set; } = 0x13;
    public int HotkeyMods { get; set; } = 0;
    /// <summary>O atalho inicia/encerra uma chamada (conversa contínua). Falso = uma pergunta por vez, como antes.</summary>
    public bool HotkeyCall { get; set; } = true;
    /// <summary>Voz do Windows usada na chamada (vazio = a primeira do idioma).</summary>
    public string CallVoice { get; set; } = "";


    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HideMode HideMode { get; set; } = HideMode.Auto;

    /// <summary>Processos cujas janelas NÃO contam como "app aberto" (overlays, widgets etc.).</summary>
    public List<string> IgnoredProcesses { get; set; } = new()
    {
        "TextInputHost", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
        "Widgets", "WidgetService", "LockApp", "Rainmeter"
    };

    [JsonIgnore]
    public string ApiKey
    {
        get
        {
            var k = Unprotect(ApiKeyProtected);
            return string.IsNullOrWhiteSpace(k) ? (Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") ?? "") : k;
        }
        set => ApiKeyProtected = Protect(value);
    }

    // ---------- acesso por IA ----------
    public string GetKey(string id)
    {
        if (id == "claudecode") return ClaudeCodeConnected ? "login" : "";   // usa login, não chave
        if (KeysProtected.TryGetValue(id, out var blob))
        {
            var k = Unprotect(blob);
            if (!string.IsNullOrWhiteSpace(k)) return k;
        }
        if (id == "claude") return ApiKey;   // chave antiga + variável de ambiente
        return Environment.GetEnvironmentVariable(AiCatalog.Get(id).EnvVar) ?? "";
    }

    public bool HasKey(string id) => !string.IsNullOrWhiteSpace(GetKey(id));

    public void SetKey(string id, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) KeysProtected.Remove(id);
        else KeysProtected[id] = Protect(value.Trim());
        if (id == "claude" && string.IsNullOrWhiteSpace(value)) ApiKeyProtected = "";
    }

    public string GetModel(string id)
    {
        if (id == "claude") return string.IsNullOrWhiteSpace(Model) ? AiCatalog.Claude.DefaultModel : Model;
        return Models.TryGetValue(id, out var m) && !string.IsNullOrWhiteSpace(m) ? m : AiCatalog.Get(id).DefaultModel;
    }

    public void SetModel(string id, string value)
    {
        value = value.Trim();
        if (id == "claude") { Model = value; return; }
        if (value.Length == 0) Models.Remove(id); else Models[id] = value;
    }

    /// <summary>Lista de IAs a tentar, na ordem. Modo automático: grátis primeiro; manual: só a escolhida.</summary>
    public List<(AiProvider Provider, string Key, string Model)> BuildChain()
    {
        var ids = AiMode == AiMode.Auto ? AiCatalog.AutoOrder : new[] { ActiveProvider };
        var list = new List<(AiProvider, string, string)>();
        foreach (var id in ids)
        {
            var key = GetKey(id);
            if (string.IsNullOrWhiteSpace(key)) continue;
            list.Add((AiCatalog.Get(id), key, GetModel(id)));
        }
        return list;
    }

    static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    static string Unprotect(string blob)
    {
        if (string.IsNullOrEmpty(blob)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(blob), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return ""; }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
