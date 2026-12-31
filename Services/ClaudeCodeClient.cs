using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

/// <summary>
/// Usa o Claude Code instalado no PC com a conta do Claude do usuário: sem chave de API.
/// Roda sem ferramentas (não lê arquivos nem executa nada); ações no PC só pelos comandos da ilha.
/// </summary>
public static class ClaudeCodeClient
{
    static string? _exe;

    /// <summary>Procura a instalação própria do Claude Code e, se não houver, a que vem com o app do Claude.</summary>
    public static string? FindExe()
    {
        if (_exe != null && File.Exists(_exe)) return _exe;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var direct = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"')).Prepend(Path.Combine(home, ".local", "bin"))
            .Where(d => Path.IsPathRooted(d) && !d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(d => Path.Combine(d, "claude.exe"));
        foreach (var f in direct) if (File.Exists(f)) return _exe = f;

        var found = new List<(Version V, string Path)>();
        foreach (var root in SubDirs(Path.Combine(local, "Claude-Data"), "claude*"))
            foreach (var ver in SubDirs(Path.Combine(root, "claude-code"), "*"))
                foreach (var dir in SubDirs(ver, "*").Prepend(ver))
                {
                    var f = Path.Combine(dir, "claude.exe");
                    if (File.Exists(f)) found.Add((Version.TryParse(Path.GetFileName(ver), out var v) ? v : new Version(0, 0), f));
                }
        return _exe = found.OrderByDescending(x => x.V).Select(x => x.Path).FirstOrDefault();
    }

    static string[] SubDirs(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir, pattern) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    static ProcessStartInfo Info(string exe, params string[] args)
    {
        var work = Path.Combine(AppSettings.Dir, "claude-code");     // pasta vazia: nenhum projeto é lido
        Directory.CreateDirectory(work);
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // garante a conta do Claude: uma chave de API solta no Windows cobraria à parte
        foreach (var k in psi.Environment.Keys.Where(k => k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase) ||
                     k.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase) ||
                     (k.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase) && !k.EndsWith("GIT_BASH_PATH", StringComparison.OrdinalIgnoreCase))).ToList())
            psi.Environment.Remove(k);
        return psi;
    }

    /// <summary>A conta está conectada? Também guarda o resultado nas configurações.</summary>
    public static async Task<bool> CheckAsync()
    {
        bool ok = false;
        try
        {
            if (FindExe() is { } exe)
            {
                using var p = Process.Start(Info(exe, "auth", "status"))!;
                p.StandardInput.Close();
                _ = p.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try
                {
                    var json = await p.StandardOutput.ReadToEndAsync(cts.Token);
                    using var doc = JsonDocument.Parse(json);
                    ok = doc.RootElement.TryGetProperty("loggedIn", out var l) && l.ValueKind == JsonValueKind.True;
                }
                finally { Kill(p); }
            }
        }
        catch { }
        SetConnected(ok);
        return ok;
    }

    static void SetConnected(bool on)
    {
        if (Hub.Settings.ClaudeCodeConnected == on) return;
        Hub.Settings.ClaudeCodeConnected = on;
        Hub.Settings.Save();
    }

    /// <summary>Abre o login oficial do Claude (navegador + janela do Claude Code) e espera terminar.</summary>
    public static async Task<bool> LoginAsync()
    {
        var exe = FindExe() ?? throw new AiException("não encontrei o Claude Code neste PC.");
        using (var p = Process.Start(new ProcessStartInfo(exe, "auth login --claudeai") { UseShellExecute = true }))
        {
            if (p != null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
            }
        }
        return await CheckAsync();
    }

    public static async IAsyncEnumerable<string> StreamAsync(string model, string system, IReadOnlyList<AiTurn> history,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var exe = FindExe() ?? throw new AiException("não encontrei o Claude Code neste PC.");
        using var p = Process.Start(Info(exe, "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
            "--model", model, "--system-prompt", system, "--tools", "", "--strict-mcp-config", "--setting-sources", "",
            "--disable-slash-commands", "--no-session-persistence"))!;
        try
        {
            var stderr = p.StandardError.ReadToEndAsync();
            await p.StandardInput.WriteAsync(BuildPrompt(history).AsMemory(), ct);
            p.StandardInput.Close();

            bool any = false, finished = false;
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                var (text, final, error) = ReadEvent(line);
                if (error != null)
                {
                    if (error.Contains("/login", StringComparison.OrdinalIgnoreCase) || error.Contains("Not logged in", StringComparison.OrdinalIgnoreCase))
                    {
                        SetConnected(false);
                        throw new AiException("a conta não está conectada. Abra ⚙ → Escolher IA → Claude Code e clique em Conectar.");
                    }
                    throw new AiException(error);
                }
                if (final) finished = true;
                if (string.IsNullOrEmpty(text) || (final && any)) continue;   // o final repete o que já chegou aos pedaços
                any = true;
                yield return text;
            }
            if (!finished)
            {
                var err = (await stderr).Trim();
                throw new AiException(err.Length > 0 ? err[..Math.Min(err.Length, 300)] : "o Claude Code fechou sem responder.");
            }
        }
        finally { Kill(p); }
    }

    static (string? Text, bool Final, string? Error) ReadEvent(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        var type = r.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "stream_event" && r.TryGetProperty("event", out var ev) &&
            ev.TryGetProperty("delta", out var d) && d.ValueKind == JsonValueKind.Object &&
            d.TryGetProperty("type", out var dt) && dt.GetString() == "text_delta")
            return (d.GetProperty("text").GetString(), false, null);
        if (type == "result")
        {
            var text = r.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.String ? res.GetString() : null;
            bool bad = r.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
            return bad ? (null, true, string.IsNullOrWhiteSpace(text) ? "o Claude Code devolveu um erro." : text) : (text, true, null);
        }
        return (null, false, null);
    }

    static string BuildPrompt(IReadOnlyList<AiTurn> history)
    {
        if (history.Count <= 1) return history.Count == 0 ? "" : history[0].Text;
        var sb = new StringBuilder("Conversa até agora:\n");
        foreach (var h in history.Take(history.Count - 1))
            sb.Append(h.Role == "user" ? "Usuário: " : "Você: ").Append(h.Text).Append("\n\n");
        return sb.Append("Responda à nova mensagem do usuário:\n").Append(history[^1].Text).ToString();
    }

    static void Kill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
}