using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed class ChatMessage : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    string _text;

    public string Role { get; }
    public bool IsError { get; init; }
    public bool IsUser => Role == "user";

    string _via = "";
    /// <summary>Qual IA respondeu (aparece embaixo da bolha).</summary>
    public string Via
    {
        get => _via;
        set { if (_via == value) return; _via = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Via))); }
    }

    public string Text
    {
        get => _text;
        set { if (_text == value) return; _text = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); }
    }

    public ChatMessage(string role, string text) { Role = role; _text = text; }
}

/// <summary>Chat com Claude, ChatGPT, Gemini ou Groq (streaming). No modo automático tenta uma IA após a outra.</summary>
public sealed class ClaudeService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Streamed;

    CancellationTokenSource? _cts;
    bool _busy;

    public ObservableCollection<ChatMessage> Messages { get; } = new();

    public bool IsBusy
    {
        get => _busy;
        private set { _busy = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBusy))); }
    }

    public void Clear()
    {
        Cancel();
        Messages.Clear();
    }

    public void Cancel() => _cts?.Cancel();

    const string BaseSystem =
        "Você é o assistente de IA que vive dentro de uma \"ilha dinâmica\" no topo da tela do Windows do usuário. " +
        "O espaço é pequeno: responda de forma curta e direta (normalmente 1 a 4 frases), no idioma do usuário (padrão: português do Brasil), " +
        "sem markdown pesado nem listas longas. Quando o assunto for música, agenda, clima ou desempenho do PC, use o contexto fornecido abaixo, " +
        "sem inventar dados que não estejam nele.";

    const string NoControl = " Você não controla o computador — só conversa e sugere.";

    /// <summary>Mostra uma mensagem de erro/aviso no chat (usado também pela voz).</summary>
    public void ReportError(string text)
    {
        Messages.Add(new ChatMessage("assistant", text) { IsError = true });
        Streamed?.Invoke();
    }

    public async Task SendAsync(string userText, Func<string, Task<string>>? contextProvider, bool spoken = false)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(userText)) return;
        userText = userText.Trim();

        Messages.Add(new ChatMessage("user", userText));

        var chain = Hub.Settings.BuildChain();
        if (chain.Count == 0)
        {
            var msg = Hub.Settings.AiMode == AiMode.Auto
                ? "Nenhuma IA configurada. Abra Configurações (⚙) → Escolher IA e cole uma chave da Groq ou do Gemini — as duas têm plano grátis."
                : $"Falta a chave da {AiCatalog.Get(Hub.Settings.ActiveProvider).Name}. Abra Configurações (⚙) → Escolher IA e cole a chave para eu poder responder.";
            ReportError(msg);
            return;
        }

        var reply = new ChatMessage("assistant", "");
        Messages.Add(reply);
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var errors = new List<string>();
        bool gotText = false;
        bool actionsOn = Hub.Settings.AllowPcActions;
        var raw = new StringBuilder();   // texto completo da IA, com os comandos [[...]]

        try
        {
            string system = BaseSystem + (actionsOn ? "\n\n" + ActionProtocol.Prompt : NoControl);
            if (spoken) system += "\n\nEsta é uma chamada de voz: sua resposta será lida em voz alta. Fale de forma natural, em 1 a 3 frases curtas, sem emojis, listas, links nem formatação.";
            if (Hub.Settings.ShareContext && contextProvider != null)
            {
                try { system += "\n\n" + ActionProtocol.Sanitize(await contextProvider(userText)); } catch { }
            }

            var history = Messages
                .Where(m => !m.IsError && !ReferenceEquals(m, reply) && !string.IsNullOrEmpty(m.Text))
                .TakeLast(24)
                .Select(m => new AiTurn(m.Role, m.Text))
                .ToList();
            while (history.Count > 0 && history[0].Role != "user") history.RemoveAt(0);

            foreach (var (provider, key, model) in chain)
            {
                try
                {
                    await foreach (var piece in AiClient.StreamAsync(provider, key, model, system, history, ct))
                    {
                        gotText = true;
                        raw.Append(piece);
                        reply.Text = actionsOn ? ActionProtocol.Strip(raw.ToString()) : raw.ToString();
                        Streamed?.Invoke();
                    }
                    reply.Via = provider.Name;
                    errors.Clear();
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    errors.Add($"{provider.Name}: {ex.Message}");
                    if (gotText) { reply.Via = provider.Name; break; }   // já começou a responder: não troca no meio
                    // senão tenta a próxima da lista (modo automático)
                }
            }

            if (!gotText) reply.Text = "";
            else
            {
                var actions = actionsOn ? ActionProtocol.Parse(raw.ToString()) : new List<PcAction>();
                if (string.IsNullOrWhiteSpace(reply.Text)) reply.Text = actions.Count > 0 ? "Certo." : "…";
                if (actions.Count > 0)
                {
                    Streamed?.Invoke();
                    var results = await PcActionRunner.RunAsync(actions, ct);
                    if (results.Count > 0) reply.Text += "\n" + string.Join("\n", results);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (string.IsNullOrEmpty(reply.Text)) Messages.Remove(reply);
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }
        finally
        {
            if (string.IsNullOrEmpty(reply.Text)) Messages.Remove(reply);
            if (errors.Count > 0)
                Messages.Add(new ChatMessage("assistant", "Não consegui falar com a IA:\n" + string.Join("\n", errors)) { IsError = true });
            IsBusy = false;
            Streamed?.Invoke();
        }
    }
}
