using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace ClaudeIsland.Services;

/// <summary>
/// Botão de microfone: grava do microfone padrão e transcreve com Whisper (Groq grátis, ou OpenAI)
/// ou, se só houver chave do Gemini, pelo próprio Gemini. O Claude (Anthropic) não transcreve áudio.
/// </summary>
public sealed class VoiceService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Disparado (em outra thread) quando a pessoa falou e depois ficou em silêncio.</summary>
    public event Action? SilenceDetected;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    const int Rate = 16000;
    const double SilenceSeconds = 1.6;     // silêncio depois da fala que encerra a gravação
    const double MaxSeconds = 90;          // trava de segurança
    const float SpeechPeak = 0.03f;        // pico mínimo (0..1) para considerar "fala"

    readonly object _lock = new();
    WaveInEvent? _in;
    WaveFileWriter? _writer;
    TaskCompletionSource? _stopped;
    string? _file;
    bool _hadSpeech, _silenceFired;
    float _maxPeak;
    int _device = -1;
    DateTime _lastLoud, _startedAt;

    bool _recording, _busy;

    /// <summary>Resumo da última gravação (duração, volume, microfone) para diagnóstico.</summary>
    public string LastInfo { get; private set; } = "";

    public static string DeviceName(int n)
    {
        try
        {
            if (n < 0) return "Padrão do Windows";
            return WaveInEvent.GetCapabilities(n).ProductName;
        }
        catch { return "Dispositivo " + n; }
    }

    public bool IsRecording
    {
        get => _recording;
        private set { if (_recording == value) return; _recording = value; Raise(nameof(IsRecording)); }
    }

    public bool IsBusy
    {
        get => _busy;
        private set { if (_busy == value) return; _busy = value; Raise(nameof(IsBusy)); }
    }

    /// <summary>Na chamada o silêncio sempre encerra a fala, mesmo com a opção desligada.</summary>
    internal bool ForceAutoStop { get; set; }
    internal bool HadSpeech => _hadSpeech;
    internal double RecordingSeconds => IsRecording ? (DateTime.UtcNow - _startedAt).TotalSeconds : 0;

    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    // ------------------------------------------------------------------
    /// <summary>Qual IA vai transcrever (ou null se não há nenhuma chave compatível).</summary>
    public static AiProvider? PickSttProvider()
    {
        foreach (var id in new[] { "groq", "openai", "gemini" })
            if (Hub.Settings.HasKey(id)) return AiCatalog.Get(id);
        return null;
    }

    public static string SttDescription()
    {
        var p = PickSttProvider();
        return p?.Id switch
        {
            "groq" => "Transcrição: Whisper pela Groq (grátis)",
            "openai" => "Transcrição: OpenAI",
            "gemini" => "Transcrição: Gemini",
            _ => "Para usar a voz, adicione uma chave da Groq (grátis), OpenAI ou Gemini"
        };
    }

    // ------------------------------------------------------------------
    public bool Start(out string error)
    {
        error = "";
        if (IsRecording || IsBusy) return false;

        if (PickSttProvider() == null)
        {
            error = "Para falar comigo preciso de uma chave da Groq (grátis), OpenAI ou Gemini. Abra Configurações (⚙) → Escolher IA.";
            return false;
        }

        try
        {
            if (WaveInEvent.DeviceCount == 0)
            {
                error = "Não encontrei nenhum microfone.";
                return false;
            }

            _file = Path.Combine(Path.GetTempPath(), $"island_{Guid.NewGuid():N}.wav");
            var fmt = new WaveFormat(Rate, 16, 1);
            _writer = new WaveFileWriter(_file, fmt);
            int dev = Hub.Settings.VoiceDevice;
            if (dev >= WaveInEvent.DeviceCount) dev = -1;   // o microfone escolhido foi desconectado
            _device = dev;
            _in = new WaveInEvent { DeviceNumber = dev, WaveFormat = fmt, BufferMilliseconds = 50 };
            _stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hadSpeech = false;
            _silenceFired = false;
            _maxPeak = 0;
            _startedAt = _lastLoud = DateTime.UtcNow;

            _in.DataAvailable += OnData;
            _in.RecordingStopped += OnStopped;
            _in.StartRecording();
            IsRecording = true;
            return true;
        }
        catch (Exception ex)
        {
            Cleanup();
            error = "Não consegui abrir o microfone: " + ex.Message +
                    "\nConfira em Configurações do Windows → Privacidade → Microfone (permitir apps da área de trabalho).";
            return false;
        }
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            _writer?.Write(e.Buffer, 0, e.BytesRecorded);
        }

        // pico do bloco (0..1)
        float peak = 0;
        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            short s = BitConverter.ToInt16(e.Buffer, i);
            float a = Math.Abs(s / 32768f);
            if (a > peak) peak = a;
        }

        if (peak > _maxPeak) _maxPeak = peak;
        var now = DateTime.UtcNow;
        if (peak >= SpeechPeak) { _hadSpeech = true; _lastLoud = now; }

        bool tooLong = (now - _startedAt).TotalSeconds > MaxSeconds;
        bool silent = (ForceAutoStop || Hub.Settings.VoiceAutoStop) && _hadSpeech && (now - _lastLoud).TotalSeconds > SilenceSeconds;
        if ((silent || tooLong) && !_silenceFired)
        {
            _silenceFired = true;
            SilenceDetected?.Invoke();
        }
    }

    void OnStopped(object? sender, StoppedEventArgs e)
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
        _in?.Dispose();
        _in = null;
        _stopped?.TrySetResult();
    }

    void Cleanup()
    {
        lock (_lock) { _writer?.Dispose(); _writer = null; }
        try { _in?.Dispose(); } catch { }
        _in = null;
        IsRecording = false;
        if (_file != null) { try { File.Delete(_file); } catch { } _file = null; }
    }

    /// <summary>Descarta a gravação sem transcrever.</summary>
    public async void Cancel()
    {
        if (!IsRecording) return;
        try
        {
            _in?.StopRecording();
            if (_stopped != null) await _stopped.Task;
        }
        catch { }
        IsRecording = false;
        if (_file != null) { try { File.Delete(_file); } catch { } _file = null; }
    }

    /// <summary>Para de gravar e devolve o texto falado (ou null se não ouviu nada).</summary>
    public async Task<string?> StopAndTranscribeAsync()
    {
        if (!IsRecording) return null;
        IsBusy = true;
        string? path = _file;
        try
        {
            _in?.StopRecording();
            if (_stopped != null) await _stopped.Task;
            IsRecording = false;

            if (path == null || !File.Exists(path)) return null;
            var wav = await File.ReadAllBytesAsync(path);
            double seconds = Math.Max(0, (wav.Length - 44) / (double)(Rate * 2));
            LastInfo = $"gravou {seconds:0.0}s, volume máx. {_maxPeak * 100:0}%, microfone: {DeviceName(_device)}";
            if (seconds < 0.4 || _maxPeak < 0.01f) return null;   // curto demais ou silêncio (evita o Whisper "inventar" texto)

            var provider = PickSttProvider() ?? throw new AiException("Nenhuma IA de transcrição configurada.");
            var text = provider.Id == "gemini"
                ? await TranscribeGeminiAsync(provider, wav)
                : await TranscribeWhisperAsync(provider, wav);

            text = text.Trim();
            return text.Length == 0 ? null : text;
        }
        finally
        {
            IsRecording = false;
            IsBusy = false;
            if (path != null) { try { File.Delete(path); } catch { } }
            _file = null;
        }
    }

    // ------------------------------------------------------------------
    //  Groq / OpenAI: endpoint compatível de transcrição (Whisper)
    // ------------------------------------------------------------------
    static async Task<string> TranscribeWhisperAsync(AiProvider p, byte[] wav)
    {
        string model = p.Id == "groq" ? "whisper-large-v3-turbo" : "gpt-4o-mini-transcribe";

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "audio.wav");
        form.Add(new StringContent(model), "model");
        form.Add(new StringContent("json"), "response_format");
        var lang = Hub.Settings.VoiceLanguage;
        if (!string.IsNullOrWhiteSpace(lang)) form.Add(new StringContent(lang.Trim()), "language");

        using var req = new HttpRequestMessage(HttpMethod.Post, p.BaseUrl.TrimEnd('/') + "/audio/transcriptions") { Content = form };
        req.Headers.Add("Authorization", "Bearer " + Hub.Settings.GetKey(p.Id));

        using var resp = await Http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new AiException($"{p.Name} (voz): " + AiClient.ExtractError(body, (int)resp.StatusCode), (int)resp.StatusCode);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
    }

    // ------------------------------------------------------------------
    //  Gemini: manda o áudio embutido e pede a transcrição
    // ------------------------------------------------------------------
    static async Task<string> TranscribeGeminiAsync(AiProvider p, byte[] wav)
    {
        var body = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = "Transcreva fielmente este áudio. Responda somente com o texto falado, sem comentários." },
                        new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } }
                    }
                }
            }
        });

        var url = $"{p.BaseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(Hub.Settings.GetModel("gemini"))}:generateContent";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-goog-api-key", Hub.Settings.GetKey("gemini"));

        using var resp = await Http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new AiException("Gemini (voz): " + AiClient.ExtractError(text, (int)resp.StatusCode), (int)resp.StatusCode);

        using var doc = JsonDocument.Parse(text);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var c) && c.GetArrayLength() > 0 &&
            c[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("text", out var t)) sb.Append(t.GetString());
        return sb.ToString();
    }
}
