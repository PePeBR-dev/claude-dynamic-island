using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ClaudeIsland.Views;

public partial class ClaudeView : UserControl, IIslandView
{
    public double PreferredHeight => 300;

    /// <summary>Quando aberta pelo atalho de teclado, não puxa o foco do programa em uso.</summary>
    public static bool SkipFocusOnce;

    public void ToggleVoice() => Mic_Click(this, new RoutedEventArgs());

    public ClaudeView()
    {
        InitializeComponent();
        DataContext = Hub.Claude;

        Loaded += (_, _) =>
        {
            Hub.Claude.PropertyChanged += OnClaudeChanged;
            Hub.Claude.Streamed += OnStreamed;
            Hub.Claude.Messages.CollectionChanged += OnMessagesChanged;
            Hub.Voice.SilenceDetected += OnSilence;
            Hub.Call.PropertyChanged += OnCallChanged;
            OnCallChanged(null, new PropertyChangedEventArgs(""));
            UpdateState();
            // dá o foco ao campo (precisa ativar a janela, que é "não-ativável" por padrão)
            Dispatcher.BeginInvoke(() =>
            {
                if (SkipFocusOnce || Hub.Call.IsActive) return;
                Window.GetWindow(this)?.Activate();
                Input.Focus();
            }, DispatcherPriority.Input);
        };
        Unloaded += (_, _) =>
        {
            Hub.Claude.PropertyChanged -= OnClaudeChanged;
            Hub.Claude.Streamed -= OnStreamed;
            Hub.Claude.Messages.CollectionChanged -= OnMessagesChanged;
            Hub.Voice.SilenceDetected -= OnSilence;
            Hub.Call.PropertyChanged -= OnCallChanged;
            if (Hub.Voice.IsRecording && !Hub.Call.IsActive) Hub.Voice.Cancel();   // trocou de aba gravando: descarta
        };
    }

    void OnClaudeChanged(object? s, PropertyChangedEventArgs e) => UpdateState();

    void OnMessagesChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateState();

    void UpdateState()
    {
        BigFace.IsThinking = Hub.Claude.IsBusy;
        SendBtn.IsEnabled = !Hub.Claude.IsBusy;
        EmptyState.Visibility = Hub.Claude.Messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Scroll.ScrollToEnd();
    }

    void OnStreamed() => Dispatcher.BeginInvoke(() => Scroll.ScrollToEnd(), DispatcherPriority.Background);

    async void Send(string text)
    {
        Input.Clear();
        await Hub.Claude.SendAsync(text, Hub.BuildContextAsync);
    }

    void Send_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Input.Text)) Send(Input.Text);
    }

    void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Content is string s) Send(s);
    }

    void Clear_Click(object sender, RoutedEventArgs e) => Hub.Claude.Clear();

    // ---------------- Voz ----------------
    void Mic_Click(object sender, RoutedEventArgs e)
    {
        if (Hub.Call.IsActive) { Hub.Call.HangUp(); return; }
        var v = Hub.Voice;
        if (v.IsBusy) return;

        if (!v.IsRecording)
        {
            if (!v.Start(out var err))
            {
                if (!string.IsNullOrEmpty(err)) Hub.Claude.ReportError(err);
                return;
            }
            SetListening("🎙️ Ouvindo… fale e pare para enviar", true);
        }
        else
        {
            _ = FinishVoice();
        }
    }

    // a gravação detectou silêncio depois da fala (vem de outra thread)
    void OnSilence() => Dispatcher.BeginInvoke(() =>
    {
        if (Hub.Voice.IsRecording && !Hub.Call.IsActive) _ = FinishVoice();   // na chamada quem cuida é o CallService
    });

    async Task FinishVoice()
    {
        SetListening("⏳ Transcrevendo…", true);
        try
        {
            var text = await Hub.Voice.StopAndTranscribeAsync();
            SetListening("", false);

            if (string.IsNullOrWhiteSpace(text))
            {
                Hub.Claude.ReportError("Não consegui ouvir nada. Tente de novo, mais perto do microfone.\n(" + Hub.Voice.LastInfo + ")\nSe o volume estiver perto de 0%, troque o microfone em Configurações (⚙) → Microfone e voz.");
                return;
            }

            if (Hub.Settings.VoiceAutoSend) Send(text);
            else { Input.Text = text; Input.CaretIndex = Input.Text.Length; Input.Focus(); }
        }
        catch (Exception ex)
        {
            SetListening("", false);
            Hub.Claude.ReportError("Não consegui transcrever a voz: " + ex.Message);
        }
    }

    void OnCallChanged(object? s, PropertyChangedEventArgs e)
    {
        bool on = Hub.Call.IsActive;
        if (!on && !_callShown) return;
        _callShown = on;
        SetListening(on ? "📞 " + Hub.Call.Phase : "", on);
        if (!on) return;
        MicBtn.Foreground = Brushes.Tomato;
        MicBtn.ToolTip = "Encerrar a chamada";
    }
    bool _callShown;

    void SetListening(string text, bool on)
    {
        ListeningText.Text = text;
        ListeningText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Input.Opacity = on ? 0.35 : 1;
        MicBtn.Foreground = Hub.Voice.IsRecording ? Brushes.Tomato : Brushes.White;
        MicBtn.ToolTip = Hub.Voice.IsRecording ? "Parar e enviar" : "Falar (clique, fale e fique em silêncio para enviar)";
    }

    void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.IsKeyDown(Key.LeftShift) && !Keyboard.IsKeyDown(Key.RightShift))
        {
            e.Handled = true;
            if (!string.IsNullOrWhiteSpace(Input.Text) && !Hub.Claude.IsBusy) Send(Input.Text);
        }
    }
}
