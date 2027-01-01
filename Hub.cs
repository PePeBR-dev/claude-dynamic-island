using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ClaudeIsland.Services;
using Microsoft.Win32;

namespace ClaudeIsland;

/// <summary>Cada aba da ilha informa a altura de conteúdo que precisa.</summary>
public interface IIslandView
{
    double PreferredHeight { get; }
}

/// <summary>Ponto central onde ficam os serviços (singletons simples).</summary>
internal static class Hub
{
    public static AppSettings Settings { get; } = AppSettings.Load();
    public static MediaService Media { get; private set; } = null!;
    public static LyricsService Lyrics { get; private set; } = null!;
    public static AudioService Audio { get; private set; } = null!;
    public static StatsService Stats { get; private set; } = null!;
    public static WeatherService Weather { get; private set; } = null!;
    public static AgendaService Agenda { get; private set; } = null!;
    public static ClaudeService Claude { get; private set; } = null!;
    public static VoiceService Voice { get; private set; } = null!;
    public static CallService Call { get; private set; } = null!;
    public static SpotifyService Spotify { get; private set; } = null!;
    public static DiscordService Discord { get; private set; } = null!;
    public static DockService Dock { get; private set; } = null!;
    public static StartMenuService Start { get; private set; } = null!;
    public static ClipboardService Clips { get; private set; } = null!;
    public static WifiService Wifi { get; private set; } = null!;
    public static WallpaperService Wallpaper { get; private set; } = null!;
    public static GameService Game { get; private set; } = null!;

    public static void Init()
    {
        Media = new MediaService();
        Lyrics = new LyricsService();
        Audio = new AudioService();
        Stats = new StatsService();
        Weather = new WeatherService();
        Agenda = new AgendaService();
        Claude = new ClaudeService();
        Voice = new VoiceService();
        Call = new CallService();
        Spotify = new SpotifyService();
        Discord = new DiscordService();
        Dock = new DockService();
        Start = new StartMenuService();
        Clips = new ClipboardService();
        Wifi = new WifiService();
        Wallpaper = new WallpaperService();
        Game = new GameService();

        _ = Media.InitAsync();
        _ = Weather.StartAsync();
        Discord.Start();                                     // só faz algo se você já conectou o Discord
        // Google Agenda só é conectado quando alguém precisa (economiza RAM: as bibliotecas do Google são pesadas)
    }

    // ---------- Contexto que vai junto com as perguntas ao Claude ----------
    public static async Task<string> BuildContextAsync(string userText)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Contexto atual do usuário (use apenas se for relevante para a pergunta):");
        sb.AppendLine($"- Data e hora: {DateTime.Now:dddd, d 'de' MMMM 'de' yyyy, HH:mm}");

        if (!string.IsNullOrEmpty(Weather.City))
            sb.AppendLine($"- Clima em {Weather.City}: {Weather.Description}, {Weather.Temp}");

        if (Media.HasMedia)
            sb.AppendLine($"- Música ({(Media.IsPlaying ? "tocando" : "pausada")}): {Media.Title} — {Media.Artist} [{Media.SourceName}]");

        await Agenda.EnsureConnectedAsync();
        if (Agenda.IsConnected)
        {
            try
            {
                var ev = await Agenda.GetEventsAsync(DateTime.Today, DateTime.Today.AddDays(2));
                if (ev.Count == 0) sb.AppendLine("- Agenda (hoje e amanhã): sem compromissos");
                else
                {
                    sb.AppendLine("- Agenda (hoje e amanhã):");
                    foreach (var e in ev.Take(12))
                        sb.AppendLine($"  • {(e.AllDay ? e.Start.ToString("dd/MM") + " dia todo" : e.Start.ToString("dd/MM HH:mm"))} — {e.Title}");
                }
            }
            catch { /* agenda indisponível, segue sem ela */ }
        }

        if (Regex.IsMatch(userText, @"\b(pc|computador|cpu|ram|gpu|mem[oó]ria|desempenho|lento|disco|rede|internet)\b", RegexOptions.IgnoreCase))
        {
            Stats.Start();
            try
            {
                for (int i = 0; i < 8 && Stats.Last == null; i++) await Task.Delay(400);
            }
            finally { Stats.Stop(); }

            var s = Stats.Last;
            if (s != null)
            {
                sb.AppendLine($"- Desempenho do PC: CPU {s.Cpu:0}%" + (s.CpuTemp is double t ? $" ({t:0} °C)" : "") +
                              $", RAM {s.RamUsedGb:0.0}/{s.RamTotalGb:0} GB ({s.RamPercent:0}%)" +
                              (s.Gpu is double g ? $", GPU {g:0}%" : "") +
                              $", disco {s.DiskPercent:0}% usado, rede ↓{s.DownMbps:0.0} ↑{s.UpMbps:0.0} Mbps");
            }
        }
        return sb.ToString();
    }

    // ---------- Iniciar com o Windows ----------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsStartupEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return k?.GetValue("ClaudeIsland") != null;
        }
        catch { return false; }
    }

    public static void SetStartup(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (k == null) return;
            if (on) k.SetValue("ClaudeIsland", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("ClaudeIsland", false);
        }
        catch { }
    }
}
