using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed record LyricLine(double Time, string Text);

/// <summary>Resultado da busca. Synced = as linhas têm tempo; senão é só o texto corrido.</summary>
public sealed record Lyrics(List<LyricLine> Lines, bool Synced, string Message);

/// <summary>
/// Letras do LRCLIB (gratuito, sem chave). Só consulta com o painel de letra aberto e envia
/// apenas título, artista, álbum e duração da faixa.
/// </summary>
public sealed class LyricsService
{
    const string Api = "https://lrclib.net/api";
    static readonly HttpClient Http = MakeClient();
    static readonly Regex Stamp = new(@"\[(\d+):(\d{1,2}(?:[.:]\d+)?)\]", RegexOptions.Compiled);
    readonly Dictionary<string, Lyrics> _cache = new();

    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("ClaudeIsland/1.0");
        return c;
    }

    public async Task<Lyrics> GetAsync(string title, string artist, string album, double duration)
    {
        int secs = (int)Math.Round(duration);
        var key = $"{title}|{artist}|{secs}";
        if (_cache.TryGetValue(key, out var hit)) return hit;

        Lyrics result;
        try { result = await FindAsync(title, artist, album, secs); }
        catch { return new Lyrics(new(), false, "Não consegui buscar a letra agora. Verifique a internet."); }   // não guarda falha de rede

        if (_cache.Count > 30) _cache.Clear();
        return _cache[key] = result;
    }

    static async Task<Lyrics> FindAsync(string title, string artist, string album, int secs)
    {
        Lyrics? plain = null;

        // 1) busca exata (o serviço confere a duração)
        if (secs > 1 && artist.Length > 0)
        {
            var body = await GetJsonAsync($"/get?track_name={E(title)}&artist_name={E(artist)}&album_name={E(album)}&duration={secs}");
            if (body != null)
            {
                using var doc = JsonDocument.Parse(body);
                var l = Read(doc.RootElement);
                if (l != null && (l.Synced || l.Lines.Count == 0)) return l;
                plain = l;
            }
        }

        // 2) busca aproximada: sem "(feat. ...)", "- Remastered 2011" etc.
        var list = await GetJsonAsync($"/search?track_name={E(Clean(title))}&artist_name={E(FirstArtist(artist))}");
        if (list != null)
        {
            using var doc = JsonDocument.Parse(list);
            foreach (var item in doc.RootElement.EnumerateArray()
                         .OrderBy(x => secs > 1 ? Math.Abs(Duration(x) - secs) : 0))
            {
                var l = Read(item);
                if (l == null || l.Lines.Count == 0) continue;
                // tempo de outra versão (ao vivo, slowed...) ficaria fora de sincronia
                if (l.Synced && secs > 1 && Math.Abs(Duration(item) - secs) <= 3) return l;
                plain ??= l.Synced ? new Lyrics(l.Lines.Where(x => x.Text.Length > 0).ToList(), false, "") : l;
            }
        }
        return plain ?? new Lyrics(new(), false, "Não achei a letra desta música.");
    }

    static async Task<string?> GetJsonAsync(string path)
    {
        using var resp = await Http.GetAsync(Api + path);
        if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    static Lyrics? Read(JsonElement e)
    {
        if (e.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True)
            return new Lyrics(new(), false, "♪ Música instrumental");
        var synced = Str(e, "syncedLyrics");
        if (!string.IsNullOrWhiteSpace(synced))
        {
            var lines = Parse(synced);
            if (lines.Count > 0) return new Lyrics(lines, true, "");
        }
        var text = Str(e, "plainLyrics");
        if (string.IsNullOrWhiteSpace(text)) return null;
        return new Lyrics(text.Split('\n').Select(x => new LyricLine(0, x.Trim())).ToList(), false, "");
    }

    /// <summary>Formato LRC: "[01:23.45] texto" (uma linha pode ter mais de um tempo).</summary>
    internal static List<LyricLine> Parse(string lrc)
    {
        var list = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var ms = Stamp.Matches(raw);
            if (ms.Count == 0) continue;
            var text = Stamp.Replace(raw, "").Trim();
            foreach (Match m in ms)
                list.Add(new LyricLine(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                    double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture), text));
        }
        return list.OrderBy(x => x.Time).ToList();
    }

    static string Clean(string t)
    {
        t = Regex.Replace(t, @"\s*[\(\[](feat|ft|with|remaster|\d{4} remaster)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        return Regex.Replace(t, @"\s+-\s+[^-]*(remaster|mono|stereo|single version|radio edit)[^-]*$", "", RegexOptions.IgnoreCase).Trim();
    }

    static string FirstArtist(string a) => a.Split(new[] { ", ", "; " }, StringSplitOptions.None)[0].Trim();
    static string E(string s) => Uri.EscapeDataString(s);
    static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double Duration(JsonElement e) => e.TryGetProperty("duration", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}