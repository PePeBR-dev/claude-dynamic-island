using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class SettingsView : UserControl, IIslandView
{
    public double PreferredHeight => 340;

    bool _loading;

    public SettingsView()
    {
        InitializeComponent();
        LoadValues();
    }

    void OpenAi_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowSubPage("ai");
    void OpenVoice_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowSubPage("voice");

    void LoadValues()
    {
        _loading = true;
        var s = Hub.Settings;
        ShareCtx.IsChecked = s.ShareContext;
        PcActionsChk.IsChecked = s.AllowPcActions;
        CityBox.Text = s.City;
        GoogleWxBox.Password = s.GoogleWeatherKey;
        GoogleWxStatus.Text = WxStatus();
        PreferSpotify.IsChecked = s.PreferSpotify;
        MusicPillChk.IsChecked = s.MusicInPill;
        FullscreenChk.IsChecked = s.HideInFullscreen;
        ClipsChk.IsChecked = s.ClipboardHistory;
        AutoStart.IsChecked = Hub.IsStartupEnabled();
        ModeAuto.IsChecked = s.HideMode == HideMode.Auto;
        ModeVisible.IsChecked = s.HideMode == HideMode.AlwaysVisible;
        ModeHidden.IsChecked = s.HideMode == HideMode.AlwaysHidden;
        IgnoreBox.Text = string.Join(", ", s.IgnoredProcesses);
        DockChk.IsChecked = s.DockEnabled;
        DockHideChk.IsChecked = s.DockHideTaskbar;
        StartChk.IsChecked = s.StartMenuEnabled;
        SpotifyIdBox.Text = s.SpotifyClientId;
        UpdateSpotify();
        UpdateGoogle();
        _ = RefreshGoogleAsync();
        _loading = false;
    }

    void UpdateGoogle()
    {
        GoogleStatus.Text = Hub.Agenda.IsConnected
            ? "Conectado ✓"
            : Hub.Agenda.HasCredentials
                ? Hub.Agenda.Status
                : $"Coloque o credentials.json em:\n{AppSettings.Dir}";
        GoogleBtn.Content = Hub.Agenda.IsConnected ? "Reconectar" : "Conectar";
        GoogleBtn.IsEnabled = Hub.Agenda.HasCredentials;
    }

    void SaveCity_Click(object sender, RoutedEventArgs e)
    {
        Hub.Settings.City = CityBox.Text.Trim();
        Hub.Settings.Save();
        _ = Hub.Weather.RefreshAsync(true);
    }

    static string WxStatus() =>
        Hub.Weather.Source == "Google" ? "Usando o clima do Google ✓"
        : Hub.Settings.GoogleWeatherKey.Length == 0 ? "Sem chave: usando o Open-Meteo."
        : Hub.Weather.GoogleError.Length > 0 ? "Google falhou (" + Hub.Weather.GoogleError + "). Usando o Open-Meteo."
        : "Verificando…";

    async void SaveGoogleWx_Click(object sender, RoutedEventArgs e)
    {
        Hub.Settings.GoogleWeatherKey = GoogleWxBox.Password.Trim();
        Hub.Settings.Save();
        GoogleWxStatus.Text = "Testando…";
        await Hub.Weather.RefreshAsync(true);
        GoogleWxStatus.Text = WxStatus();
    }

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb) return;
        Hub.Settings.HideMode = rb.Tag switch
        {
            "visible" => HideMode.AlwaysVisible,
            "hidden" => HideMode.AlwaysHidden,
            _ => HideMode.Auto
        };
        Hub.Settings.Save();
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = Hub.Settings;
        s.ShareContext = ShareCtx.IsChecked == true;
        s.AllowPcActions = PcActionsChk.IsChecked == true;
        s.PreferSpotify = PreferSpotify.IsChecked == true;
        s.MusicInPill = MusicPillChk.IsChecked == true;
        s.HideInFullscreen = FullscreenChk.IsChecked == true;
        s.ClipboardHistory = ClipsChk.IsChecked == true;
        s.Save();
        Hub.Clips.Apply();
        Hub.SetStartup(AutoStart.IsChecked == true);
    }

    void Dock_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.DockEnabled = DockChk.IsChecked == true;
        Hub.Settings.DockHideTaskbar = DockHideChk.IsChecked == true;
        Hub.Settings.StartMenuEnabled = StartChk.IsChecked == true;
        Hub.Settings.Save();
        Hub.Dock.Apply();
    }


    void ImportDock_Click(object sender, RoutedEventArgs e)
    {
        int count = Hub.Dock.ImportTaskbarPins();
        MessageBox.Show(count > 0
            ? $"{count} aplicativo(s) importado(s) para o Dock. A ordem foi aproximada alfabeticamente."
            : "Nenhum atalho novo foi encontrado na pasta de apps fixados do Windows.",
            "Claude Island", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void Ignore_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Hub.Settings.IgnoredProcesses = IgnoreBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        Hub.Settings.Save();
    }

    async System.Threading.Tasks.Task RefreshGoogleAsync()
    {
        await Hub.Agenda.EnsureConnectedAsync();
        UpdateGoogle();
    }

    void UpdateSpotify()
    {
        SpotifyStatus.Text = Hub.Spotify.IsConnected ? "Conectado ✓" : Hub.Spotify.HasClientId ? "Falta autorizar: clique em Salvar e conectar" : "Cole o Client ID do app do Spotify";
        SpotifyBtn.Content = Hub.Spotify.IsConnected ? "Reconectar" : "Salvar e conectar";
        SpotifyOffBtn.IsEnabled = Hub.Spotify.IsConnected;
    }

    async void Spotify_Click(object sender, RoutedEventArgs e)
    {
        Hub.Settings.SpotifyClientId = SpotifyIdBox.Text.Trim();
        Hub.Settings.Save();
        SpotifyBtn.IsEnabled = false;
        SpotifyStatus.Text = "Abrindo o navegador… autorize o acesso lá (você tem 3 minutos).";
        var (ok, msg) = await Hub.Spotify.ConnectAsync();
        SpotifyBtn.IsEnabled = true;
        UpdateSpotify();
        if (!ok) SpotifyStatus.Text = "✗ " + msg;
    }

    void SpotifyOff_Click(object sender, RoutedEventArgs e)
    {
        Hub.Spotify.Disconnect();
        UpdateSpotify();
    }

    async void Google_Click(object sender, RoutedEventArgs e)
    {
        await Hub.Agenda.ConnectAsync(true);
        UpdateGoogle();
    }
}
