using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

public partial class WifiView : UserControl, IIslandView
{
    public double PreferredHeight => 300;

    bool _busy;
    WifiNet? _pending;      // rede que está pedindo senha

    public WifiView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync(rescan: true);
        Unloaded += (_, _) => PwBox.Clear();   // não deixa senha digitada na memória da tela
    }

    // ------------------------------------------------------------------
    async System.Threading.Tasks.Task LoadAsync(bool rescan)
    {
        if (_busy) return;
        _busy = true;
        RefreshBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await Hub.Wifi.EnsureAdapterAsync();
            if (!ok)
            {
                CurrentText.Text = "Wi-Fi indisponível";
                StatusText.Text = msg;
                return;
            }

            StatusText.Text = rescan ? "Procurando redes…" : "";
            Render(await Hub.Wifi.ScanAsync(rescan: false));      // mostra o que o Windows já conhece na hora
            if (rescan)
            {
                var nets = await Hub.Wifi.ScanAsync(rescan: true); // e atualiza quando a busca termina
                Render(nets);
                StatusText.Text = nets.Count == 0
                    ? "Nenhuma rede encontrada. Se o Wi-Fi está ligado, permita a Localização em Configurações do Windows → Privacidade e segurança → Localização (o Windows exige isso para listar redes)."
                    : "";
            }
        }
        catch (Exception ex) { StatusText.Text = "✗ " + ex.Message; }
        finally { _busy = false; RefreshBtn.IsEnabled = true; }
    }

    void Render(List<WifiNet> nets)
    {
        NetList.Children.Clear();

        var current = nets.Find(n => n.Connected);
        CurrentText.Text = current != null ? current.Ssid : "Sem conexão Wi-Fi";
        DisconnectBtn.Visibility = current != null ? Visibility.Visible : Visibility.Collapsed;

        var icons = (System.Windows.Media.FontFamily)FindResource("IconFont");
        foreach (var n in nets)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock { Text = Signal(5), FontFamily = icons, FontSize = 16, Opacity = 0.28, VerticalAlignment = VerticalAlignment.Center });   // as ondas que faltam, apagadas
            row.Children.Add(new TextBlock { Text = Signal(n.Bars), FontFamily = icons, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"Sinal {n.Bars} de 5" });

            var name = new TextBlock { Text = n.Ssid, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (n.Connected) name.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            bool locked = n.Secured && !n.Connected;
            var tag = new TextBlock
            {
                Text = n.Connected ? "Conectado" : locked ? ((char)0xE72E).ToString() : "Aberta",
                Opacity = 0.75, FontSize = locked ? 13 : 11.5, VerticalAlignment = VerticalAlignment.Center
            };
            if (locked) { tag.FontFamily = icons; tag.ToolTip = "Rede com senha"; }
            Grid.SetColumn(tag, 2);
            row.Children.Add(tag);

            var btn = new Button
            {
                Style = (Style)FindResource("PillButton"),
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(13, 9, 13, 9),
                Margin = new Thickness(0, 0, 0, 5),
                Tag = n
            };
            if (n.Connected) btn.Background = Fx.B("#4DD97757");
            btn.Click += Net_Click;
            NetList.Children.Add(btn);
        }
    }

    /// <summary>Ícone do Wi-Fi conforme a força do sinal (0 a 5).</summary>
    static string Signal(int bars) => ((char)(bars >= 4 ? 0xE701 : bars == 3 ? 0xE874 : bars == 2 ? 0xE873 : 0xE872)).ToString();
    // ------------------------------------------------------------------
    async void Net_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not WifiNet n) return;
        if (n.Connected) { StatusText.Text = $"Você já está conectado a {n.Ssid}."; return; }
        PwPanel.Visibility = Visibility.Collapsed;
        await ConnectAsync(n, null);
    }

    async System.Threading.Tasks.Task ConnectAsync(WifiNet n, string? password)
    {
        if (_busy) return;
        _busy = true;
        NetList.IsEnabled = false;
        StatusText.Text = $"Conectando a {n.Ssid}…";
        try
        {
            var (res, msg) = await Hub.Wifi.ConnectAsync(n, password);
            switch (res)
            {
                case WifiResult.Ok:
                    PwPanel.Visibility = Visibility.Collapsed;
                    PwBox.Clear();
                    StatusText.Text = $"✓ Conectado a {n.Ssid}";
                    _busy = false;
                    await LoadAsync(rescan: false);
                    break;

                case WifiResult.NeedsPassword:
                    ShowPassword(n, password != null ? "Senha incorreta. Tente de novo." : null);
                    break;

                default:
                    StatusText.Text = "✗ " + msg;
                    break;
            }
        }
        finally { _busy = false; NetList.IsEnabled = true; }
    }

    void ShowPassword(WifiNet n, string? warning)
    {
        _pending = n;
        PwTitle.Text = $"Senha de \"{n.Ssid}\"";
        StatusText.Text = warning ?? "";
        PwBox.Clear();
        PwPanel.Visibility = Visibility.Visible;
        // a ilha não ativa sozinha; precisa de foco para digitar
        Window.GetWindow(this)?.Activate();
        PwBox.Focus();
    }

    async void PwConnect_Click(object sender, RoutedEventArgs e) => await SubmitPasswordAsync();

    async void PwBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SubmitPasswordAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; PwCancel_Click(sender, e); }
    }

    async System.Threading.Tasks.Task SubmitPasswordAsync()
    {
        if (_pending == null || string.IsNullOrEmpty(PwBox.Password)) return;
        await ConnectAsync(_pending, PwBox.Password);
    }

    void PwCancel_Click(object sender, RoutedEventArgs e)
    {
        _pending = null;
        PwBox.Clear();
        PwPanel.Visibility = Visibility.Collapsed;
        StatusText.Text = "";
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync(rescan: true);

    async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        Hub.Wifi.Disconnect();
        StatusText.Text = "Desconectado.";
        await System.Threading.Tasks.Task.Delay(800);
        await LoadAsync(rescan: false);
    }
}
