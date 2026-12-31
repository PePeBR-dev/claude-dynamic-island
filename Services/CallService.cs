using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Windows.Media.SpeechSynthesis;

namespace ClaudeIsland.Services;

/// <summary>
/// Chamada por voz: ouve, pergunta para a IA, responde em voz alta e volta a ouvir até desligar.
/// A fala sai pelas vozes do próprio Windows; o microfone fica fechado enquanto a IA fala.
/// </summary>
public sealed class CallService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    static readonly Regex Goodbye = new(@"^\W*(tchau|at[eé] mais|deslig(a|ar|ue)|encerr(a|ar|e)|termin(a|ar|e)|pode desligar)(\W+(a|essa|esta))?(\W+(chamada|liga[cç][aã]o))?(\W+claude)?\W*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    CancellationTokenSource? _cts;
    DateTime _since;
    string _phase = "";

    public bool IsActive => _cts != null;
    public string Phase { get => _phase; private set { if (_phase == value) return; _phase = value; Raise(nameof(Phase)); } }
    public TimeSpan Elapsed => IsActive ? DateTime.UtcNow - _since : TimeSpan.Zero;

    // trocáveis nos testes, para não usar microfone nem alto-falante
    internal Func<CancellationToken, Task<string?>> Listen;
    internal Func<string, CancellationToken, Task> Say;

    public CallService() { Listen = ListenAsync; Say = SpeakAsync; }

    public void Toggle() { if (IsActive) HangUp(); else _ = RunAsync(); }

    public void HangUp()
    {
        if (_cts == null) return;
        Hub.Claude.Cancel();
        _cts.Cancel();
    }

    internal async Task RunAsync()
    {
        if (IsActive || Hub.Voice.IsRecording || Hub.Voice.IsBusy || Hub.Claude.IsBusy) return;
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        _since = DateTime.UtcNow;
        Phase = "Ligando…";
        Raise(nameof(IsActive));

        bool resume = Hub.Media.IsPlaying;             // música tocando atrapalha o microfone
        try
        {
            if (resume) await Hub.Media.PlayPauseAsync();
            int empty = 0;
            while (!ct.IsCancellationRequested)
            {
                Phase = "Ouvindo…";
                var text = await Listen(ct);
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (++empty >= 2) break;           // ninguém está falando: não deixa o microfone aberto
                    continue;
                }
                empty = 0;
                if (Goodbye.IsMatch(text)) { Phase = "Falando…"; await Say("Até mais!", ct); break; }

                Phase = "Pensando…";
                await Hub.Claude.SendAsync(text, Hub.BuildContextAsync, spoken: true);
                ct.ThrowIfCancellationRequested();
                var reply = Hub.Claude.Messages.LastOrDefault();
                bool failed = reply == null || reply.IsUser || reply.IsError;

                Phase = "Falando…";
                await Say(failed ? "Não consegui responder agora. Abra a ilha para ver o motivo." : ForSpeech(reply!.Text), ct);
                if (failed) break;
                if (Hub.Media.IsPlaying) { resume = false; break; }   // você pediu uma música: desliga e deixa tocar
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Hub.Claude.ReportError("A chamada caiu: " + ex.Message); }
        finally
        {
            Hub.Voice.ForceAutoStop = false;
            if (Hub.Voice.IsRecording) Hub.Voice.Cancel();
            _cts = null;
            cts.Dispose();
            Phase = "";
            Raise(nameof(IsActive));
            if (resume && !Hub.Media.IsPlaying) await Hub.Media.PlayPauseAsync();
        }
    }

    // ------------------------------------------------------------------
    static async Task<string?> ListenAsync(CancellationToken ct)
    {
        var v = Hub.Voice;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSilence() => done.TrySetResult();
        await PlayAsync(new SignalGenerator(44100, 1) { Gain = 0.05, Frequency = 880 }.Take(TimeSpan.FromMilliseconds(90)).ToWaveProvider(), ct);

        v.ForceAutoStop = true;
        v.SilenceDetected += OnSilence;
        try
        {
            if (!v.Start(out var error)) throw new AiException(error.Length > 0 ? error : "o microfone está ocupado.");
            using var reg = ct.Register(() => done.TrySetCanceled());
            // fica até 25 s esperando você começar a falar
            while (await Task.WhenAny(done.Task, Task.Delay(500, CancellationToken.None)) != done.Task)
                if (!v.HadSpeech && v.RecordingSeconds > 25) { v.Cancel(); await WaitClosedAsync(v); return null; }
            await done.Task;
            return await v.StopAndTranscribeAsync();
        }
        finally { v.SilenceDetected -= OnSilence; }
    }

    static async Task WaitClosedAsync(VoiceService v)
    {
        for (int i = 0; i < 40 && v.IsRecording; i++) await Task.Delay(50);
    }

    public static VoiceInformation[] Voices()
    {
        var lang = Hub.Settings.VoiceLanguage.Trim();
        var all = SpeechSynthesizer.AllVoices.ToArray();
        var match = all.Where(v => lang.Length > 0 && v.Language.StartsWith(lang, StringComparison.OrdinalIgnoreCase)).ToArray();
        return match.Length > 0 ? match : all;
    }

    public static VoiceInformation? CurrentVoice()
    {
        var list = Voices();
        return list.FirstOrDefault(v => v.DisplayName == Hub.Settings.CallVoice) ?? list.FirstOrDefault();
    }

    internal static async Task<byte[]> SynthesizeAsync(string text)
    {
        using var synth = new SpeechSynthesizer();
        if (CurrentVoice() is { } voice) synth.Voice = voice;
        synth.Options.SpeakingRate = 1.15;
        using var s = await synth.SynthesizeTextToStreamAsync(text);
        using var ms = new MemoryStream();
        await s.AsStreamForRead().CopyToAsync(ms);
        return ms.ToArray();
    }

    static async Task SpeakAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        using var reader = new WaveFileReader(new MemoryStream(await SynthesizeAsync(text)));
        await PlayAsync(reader, ct);
    }

    static async Task PlayAsync(IWaveProvider source, CancellationToken ct)
    {
        using var player = new WaveOutEvent { DesiredLatency = 150 };
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, _) => end.TrySetResult();
        player.Init(source);
        using var reg = ct.Register(() => end.TrySetResult());
        player.Play();
        await end.Task;
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Tira o que fica estranho em voz alta: links, símbolos, emojis e textos enormes.</summary>
    internal static string ForSpeech(string s)
    {
        s = Regex.Replace(s, @"https?://\S+", "");
        s = Regex.Replace(s, @"[*_#`~|✓✗•]|[\uD800-\uDFFF]|[\u2600-\u27BF]|\uFE0F", "");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length <= 700) return s;
        int cut = s.LastIndexOf(". ", 700, StringComparison.Ordinal);
        return s[..(cut > 200 ? cut + 1 : 700)] + " O resto está escrito na ilha.";
    }
}