using System;
using System.Linq;

namespace ClaudeIsland.Services;

public enum AiWire { Anthropic, OpenAiCompat, Gemini, ClaudeCode }

public enum AiMode { Manual, Auto }

/// <summary>Uma IA que a ilha sabe usar.</summary>
public sealed record AiProvider(
    string Id,
    string Name,
    string Icon,
    string Tagline,
    AiWire Wire,
    string BaseUrl,
    string DefaultModel,
    string KeyUrl,
    string EnvVar,
    string ModelHint);

public static class AiCatalog
{
    public static readonly AiProvider ClaudeCode = new(
        "claudecode", "Claude Code", "✴️", "Sua conta do Claude · sem chave de API", AiWire.ClaudeCode,
        "", "sonnet", "https://claude.com/claude-code", "",
        "ex.: sonnet, opus, haiku (haiku é o mais rápido)");

    public static readonly AiProvider Claude = new(
        "claude", "Claude", "✳️", "Anthropic · pago", AiWire.Anthropic,
        "https://api.anthropic.com/v1/messages", "claude-sonnet-5-5",
        "https://console.anthropic.com/settings/keys", "ANTHROPIC_API_KEY",
        "ex.: claude-sonnet-5-5, claude-haiku-5-5");

    public static readonly AiProvider ChatGpt = new(
        "openai", "ChatGPT", "🤖", "OpenAI · pago", AiWire.OpenAiCompat,
        "https://api.openai.com/v1", "gpt-4o-mini",
        "https://platform.openai.com/api-keys", "OPENAI_API_KEY",
        "ex.: gpt-4o-mini, gpt-4o (veja os nomes atuais no painel da OpenAI)");

    public static readonly AiProvider Gemini = new(
        "gemini", "Gemini", "✨", "Google · tem grátis", AiWire.Gemini,
        "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash",
        "https://aistudio.google.com/apikey", "GEMINI_API_KEY",
        "ex.: gemini-2.5-flash, gemini-2.5-pro");

    public static readonly AiProvider Groq = new(
        "groq", "Groq", "⚡", "Rápido · tem grátis", AiWire.OpenAiCompat,
        "https://api.groq.com/openai/v1", "openai/gpt-oss-120b",
        "https://console.groq.com/keys", "GROQ_API_KEY",
        "ex.: openai/gpt-oss-120b, llama-3.3-70b-versatile");

    public static readonly AiProvider[] All = { ClaudeCode, Claude, Groq, Gemini, ChatGpt };

    /// <summary>Ordem do modo automático: Claude primeiro, as outras de reserva.</summary>
    public static readonly string[] AutoOrder = { "claudecode", "claude", "groq", "gemini", "openai" };

    public static AiProvider Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Claude;
}
