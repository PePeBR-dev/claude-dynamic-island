using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ClaudeIsland.Controls;
using ClaudeIsland.Services;

namespace ClaudeIsland.Views;

/// <summary>Canal de voz do Discord: quem está nele, quem está falando, mudo, ensurdecer e sair.</summary>
public partial class DiscordView : UserControl, IIslandView
{
    public double PreferredHeight => 220;

    readonly Dictionary<string, Ellipse> _rings = new();
    IReadOnlyList<DiscordPerson>? _shown;

    public DiscordView()
    {
        InitializeComponent();
        Loaded += (_, _) => { Hub.Discord.PropertyChanged -= OnChanged; Hub.Discord.PropertyChanged += OnChanged; Render(); };
        Unloaded += (_, _) => Hub.Discord.PropertyChanged -= OnChanged;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    void Render()
    {
        var d = Hub.Discord;
        SubText.Text = d.IsOnline ? "Discord · " + d.UserName : "Discord";
        TitleText.Text = !d.IsLinked ? "Não conectado" : !d.IsOnline ? "Esperando o Discord abrir…" : d.InChannel ? d.ChannelName : "Fora de canais de voz";
        StatusText.Text = d.LastError.Length > 0 ? "✗ " + d.LastError
            : !d.IsLinked ? "Conecte em Configurações → Discord."
            : d.IsOnline && !d.InChannel ? "Entre em um canal de voz e as pessoas aparecem aqui." : "";

        Buttons.Visibility = d.IsOnline ? Visibility.Visible : Visibility.Collapsed;
        LeaveBtn.Visibility = d.InChannel ? Visibility.Visible : Visibility.Collapsed;
        CameraBtn.Visibility = d.InChannel && d.CanUseCamera ? Visibility.Visible : Visibility.Collapsed;
        Toggle(MuteBtn, d.Muted, "Ativar microfone", "Mutar");
        Toggle(DeafBtn, d.Deafened, "Voltar a ouvir", "Ensurdecer");

        // a lista só é refeita quando muda; quem fala só acende o anel
        if (_shown == null || !_shown.SequenceEqual(d.People)) BuildPeople(d.People);
        foreach (var (id, ring) in _rings) ring.Stroke = d.IsSpeaking(id) ? Fx.B("#FF5BD68A") : Brushes.Transparent;
    }

    static void Toggle(Button b, bool on, string whenOn, string whenOff)
    {
        b.Content = on ? whenOn : whenOff;
        if (on) b.Background = Fx.B("#4DD97757"); else b.ClearValue(BackgroundProperty);
    }

    void BuildPeople(IReadOnlyList<DiscordPerson> people)
    {
        _shown = people;
        _rings.Clear();
        PeopleList.Children.Clear();
        foreach (var p in people)
        {
            var face = new Grid { Width = 46, Height = 46 };
            face.Children.Add(new Ellipse { Width = 38, Height = 38, Fill = Fx.B("#33FFFFFF") });
            face.Children.Add(new TextBlock
            {
                Text = p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?", FontSize = 16, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            if (p.Avatar.Length > 0)
                face.Children.Add(new Ellipse
                {
                    Width = 38, Height = 38,
                    Fill = new ImageBrush(new BitmapImage(new Uri(p.Avatar))) { Stretch = Stretch.UniformToFill }
                });
            var ring = new Ellipse { StrokeThickness = 2.5, Stroke = Brushes.Transparent };
            face.Children.Add(ring);
            _rings[p.Id] = ring;

            var box = new StackPanel { Width = 84, Margin = new Thickness(0, 0, 6, 8), ToolTip = p.Name };
            box.Children.Add(face);
            box.Children.Add(new TextBlock
            {
                Text = p.Name, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0)
            });
            if (p.Muted || p.Deafened)
                box.Children.Add(new TextBlock { Text = p.Deafened ? "sem ouvir" : "mudo", FontSize = 10, Opacity = 0.55, TextAlignment = TextAlignment.Center });
            PeopleList.Children.Add(box);
        }
    }

    async void Mute_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleMuteAsync();
    async void Deaf_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleDeafAsync();
    async void Camera_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleCameraAsync();
    async void Leave_Click(object sender, RoutedEventArgs e) => await Hub.Discord.LeaveAsync();
}
