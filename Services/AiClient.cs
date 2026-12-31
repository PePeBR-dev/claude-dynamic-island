using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed record AiTurn(string Role, string Text);   // Role: "user" | "assistant"

public sealed class AiException : Exception
{
    public int Status { get; }
    public AiException(string message, int status = 0) : base(message) { Status = status; }
}

/// <summary>
/// Fala com Claude (Anthropic), ChatGPT/Groq (formato OpenAI) e Gemini, sempre com streaming.
/// Devolve os pedaços de texto conforme chegam.
/// </summary>
public static class AiClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

    public static async IAsyncEnumerable<string> StreamAsync(
        AiProvider p, string key, string model, string system, IReadOnlyList<AiTurn> history,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (p.Wire == AiWire.ClaudeCode)
        {
            await foreach (var piece in ClaudeCodeClient.StreamAsync(model, system, history, ct)) yield return piece;
            yield break;
        }

        using var req = BuildRequest(p, key, model, system, history);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            throw new AiException(ExtractError(err, (int)resp.StatusCode), (int)resp.StatusCode);
        }

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]") continue;

            var piece = ExtractDelta(p.Wire, data);
            if (!string.IsNullOrEmpty(piece)) yield return piece;
        }
    }

    /// <summary>Versão simples: espera a resposta inteira (usada no botão "Testar").</summary>
    public static async Task<string> CompleteAsync(
        AiProvider p, string key, string model, string system, string user, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await foreach (var piece in StreamAsync(p, key, model, system, new[] { new AiTurn("user", user) }, ct))
            sb.Append(piece);
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    static HttpRequestMessage BuildRequest(AiProvider p, string key, string model, string system, IReadOnlyList<AiTurn> history)
    {
        string url;
        object body;

        switch (p.Wire)
        {
            case AiWire.Anthropic:
                url = p.BaseUrl;
                body = new
                {
                    model,
                    max_tokens = 1024,
                    stream = true,
                    system,
                    messages = history.Select(h => new { role = h.Role, content = h.Text }).ToList()
                };
                break;

            case AiWire.OpenAiCompat:
                url = p.BaseUrl.TrimEnd('/') + "/chat/completions";
                var msgs = new List<object> { new { role = "system", content = system } };
                msgs.AddRange(history.Select(h => (object)new { role = h.Role, content = h.Text }));
                body = new { model, stream = true, messages = msgs };
                break;

            default: // Gemini
                url = $"{p.BaseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse";
                body = new
                {
                    systemInstruction = new { parts = new[] { new { text = system } } },
                    contents = history.Select(h => new
                    {
                        role = h.Role == "assistant" ? "model" : "user",
                        parts = new[] { new { text = h.Text } }
                    }).ToList()
                };
                break;
        }

        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

        switch (p.Wire)
        {
            case AiWire.Anthropic:
                req.Headers.Add("x-api-key", key);
                req.Headers.Add("anthropic-version", "2023-06-01");
                break;
            case AiWire.OpenAiCompat:
                req.Headers.Add("Authorization", "Bearer " + key);
                break;
            default:
                req.Headers.Add("x-goog-api-key", key);
                break;
        }
        return req;
    }

    static string? ExtractDelta(AiWire wire, string data)
    {
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;

        switch (wire)
        {
            case AiWire.Anthropic:
            {
                if (!root.TryGetProperty("type", out var type)) return null;
                var t = type.GetString();
                if (t == "error") throw new AiException(ExtractError(data, 0));
                if (t == "content_block_delta" &&
                    root.TryGetProperty("delta", out var d) &&
                    d.TryGetProperty("text", out var tx))
                    return tx.GetString();
                return null;
            }

            case AiWire.OpenAiCompat:
            {
                if (root.TryGetProperty("error", out _)) throw new AiException(ExtractError(data, 0));
                if (root.TryGetProperty("choices", out var ch) && ch.GetArrayLength() > 0 &&
                    ch[0].TryGetProperty("delta", out var d) &&
                    d.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                    return c.GetString();
                return null;
            }

            default: // Gemini
            {
                if (root.TryGetProperty("error", out _)) throw new AiException(ExtractError(data, 0));
                if (!root.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0) return null;
                if (!cands[0].TryGetProperty("content", out var content) ||
                    !content.TryGetProperty("parts", out var parts)) return null;

                var sb = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        sb.Append(t.GetString());
                return sb.ToString();
            }
        }
    }

    public static string ExtractError(string json, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            // Gemini às vezes devolve um array: [ { "error": {...} } ]
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m))
                    return Friendly(m.GetString() ?? json, status);
                if (e.ValueKind == JsonValueKind.String) return Friendly(e.GetString() ?? json, status);
            }
        }
        catch { }
        return status > 0 ? Friendly($"HTTP {status}", status) : json;
    }

    static string Friendly(string msg, int status) => status switch
    {
        401 or 403 => "chave recusada (confira se está certa e tem acesso). " + msg,
        429 => "limite de uso atingido. " + msg,
        _ => msg
    };
}
