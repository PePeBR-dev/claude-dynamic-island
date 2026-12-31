using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class VoiceView : UserControl, IIslandView
{
    public double PreferredHeight => 300;

    bool _loading;

    public VoiceView()
    {
        InitializeComponent();
        Unloaded += (_, _) => EndCapture();
        Loaded += (_, _) => VoiceStatus.Text = VoiceService.SttDescription();   // reflete chaves salvas em Configurações → Escolher IA
        LoadValues();
    }

    void LoadValues()
    {
        _loading = true;
        var s = Hub.Settings;
        AutoSendChk.IsChecked = s.VoiceAutoSend;
        AutoStopChk.IsChecked = s.VoiceAutoStop;
        LangBox.Text = s.VoiceLanguage;
        VoiceStatus.Text = VoiceService.SttDescription();
        UpdateMicButton();
        HotkeyChk.IsChecked = s.HotkeyEnabled;
        UpdateHotkeyButton();
        CallChk.IsChecked = s.HotkeyCall;
        UpdateVoiceButton();
        HotkeyStatus.Text = s.HotkeyEnabled ? HotkeyHelp() : "Atalho desligado.";
        _loading = false;
    }

    // ---------------- Atalho de teclado ----------------
    Window? _capWin;

    void UpdateHotkeyButton()
    {
        var s = Hub.Settings;
        HotkeyBtn.Content = "⌨️ Atalho: " + HotkeyService.Describe(s.HotkeyMods, s.HotkeyVk);
        HotkeyBtn.IsEnabled = s.HotkeyEnabled;
    }

    void ApplyHotkey()
    {
        var w = Window.GetWindow(this);
        bool ok = w == null || HotkeyService.Apply(w);
        HotkeyStatus.Text = !Hub.Settings.HotkeyEnabled ? "Atalho desligado."
            : ok ? "✓ " + HotkeyHelp()
                 : "✗ Essa tecla já é usada por outro programa. Escolha outra.";
        UpdateHotkeyButton();
    }

    static string HotkeyHelp() => Hub.Settings.HotkeyCall
        ? "Aperte de qualquer programa para ligar para o Claude. Aperte de novo, ou diga \"tchau\", para desligar."
        : "Aperte de qualquer programa: a ilha abre, ouve e responde. Aperte de novo para parar de ouvir.";

    void UpdateVoiceButton() => CallVoiceBtn.Content = "🔊 Voz: " + (CallService.CurrentVoice()?.DisplayName ?? "nenhuma instalada");

    void Call_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.HotkeyCall = CallChk.IsChecked == true;
        Hub.Settings.Save();
        if (Hub.Settings.HotkeyEnabled) HotkeyStatus.Text = HotkeyHelp();
    }

    void CallVoice_Click(object sender, RoutedEventArgs e)
    {
        var list = CallService.Voices();
        if (list.Length == 0) return;
        int i = Array.FindIndex(list, v => v.DisplayName == CallService.CurrentVoice()?.DisplayName);
        Hub.Settings.CallVoice = list[(i + 1) % list.Length].DisplayName;
        Hub.Settings.Save();
        UpdateVoiceButton();
    }

    void Hotkey_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.HotkeyEnabled = HotkeyChk.IsChecked == true;
        Hub.Settings.Save();
        ApplyHotkey();
    }

    void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        if (w == null) return;
        HotkeyBtn.Content = "Aperte a tecla… (Esc cancela)";
        _capWin = w;
        w.PreviewKeyDown += Capture_KeyDown;
        w.Activate();   // a ilha não ativa sozinha; precisa de foco para ouvir o teclado
    }

    void Capture_KeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed) return;   // espera a tecla "de verdade"

        EndCapture();
        if (key == Key.Escape) { UpdateHotkeyButton(); return; }

        Hub.Settings.HotkeyVk = KeyInterop.VirtualKeyFromKey(key);
        Hub.Settings.HotkeyMods = (int)Keyboard.Modifiers;   // 1=Alt 2=Ctrl 4=Shift 8=Win, igual ao Windows
        Hub.Settings.Save();
        ApplyHotkey();
    }

    void EndCapture()
    {
        if (_capWin != null) { _capWin.PreviewKeyDown -= Capture_KeyDown; _capWin = null; }
    }

    void UpdateMicButton() =>
        MicDeviceBtn.Content = "🎙️ Microfone: " + VoiceService.DeviceName(Hub.Settings.VoiceDevice);

    void MicDevice_Click(object sender, RoutedEventArgs e)
    {
        int count = NAudio.Wave.WaveInEvent.DeviceCount;
        int next = Hub.Settings.VoiceDevice + 1;
        if (next >= count) next = -1;          // volta para o padrão do Windows
        Hub.Settings.VoiceDevice = next;
        Hub.Settings.Save();
        UpdateMicButton();
    }


    void Voice_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.VoiceAutoSend = AutoSendChk.IsChecked == true;
        Hub.Settings.VoiceAutoStop = AutoStopChk.IsChecked == true;
        Hub.Settings.Save();
    }

    void Lang_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.VoiceLanguage = LangBox.Text.Trim();
        Hub.Settings.Save();
    }
}
