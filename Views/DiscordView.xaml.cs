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
    public double PreferredHeight => 250;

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
        bool call = d.IsOnline && d.InChannel;
        TitleText.Text = !d.IsLinked ? "Discord não conectado" : !d.IsOnline ? "Esperando o Discord abrir…" : call ? d.ChannelName : "Fora de chamada";
        SubText.Text = call ? (d.People.Count == 1 ? "1 pessoa" : d.People.Count + " pessoas") : d.IsOnline ? d.UserName : "";
        Dot.Fill = Fx.B(call ? "#FF23A55A" : "#FF80848E");
        StatusText.Text = d.LastError.Length > 0 ? "✗ " + d.LastError
            : !d.IsLinked ? "Conecte em Configurações → Discord."
            : d.IsOnline && !call ? "Entre em um canal de voz e as pessoas aparecem aqui." : "";
        StatusText.Visibility = StatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        Buttons.Visibility = d.IsOnline ? Visibility.Visible : Visibility.Collapsed;
        LeaveBtn.Visibility = call ? Visibility.Visible : Visibility.Collapsed;
        CameraBtn.Visibility = call && d.CanUseCamera ? Visibility.Visible : Visibility.Collapsed;
        Toggle(MuteBtn, d.Muted || d.Deafened, d.Muted ? "Ativar microfone" : "Microfone desligado enquanto você não ouve", "Mutar");
        Toggle(DeafBtn, d.Deafened, "Voltar a ouvir", "Ensurdecer");

        Toggle(CameraBtn, !d.CameraOn, "Ligar a câmera", "Desligar a câmera");

        // a lista só é refeita quando muda; quem fala só acende o anel
        if (_shown == null || !_shown.SequenceEqual(d.People)) BuildPeople(d.People);
        foreach (var (id, ring) in _rings) ring.Stroke = d.IsSpeaking(id) ? Fx.B("#FF23A55A") : Brushes.Transparent;
    }

    static void Toggle(Button b, bool off, string whenOff, string whenOn)
    {
        b.Tag = off ? "off" : null;
        var text = off ? whenOff : whenOn;
        b.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(b, text);
    }

    static readonly string[] Colors = { "#FF5865F2", "#FF3BA55C", "#FFD9822B", "#FFEB459E", "#FF7289DA", "#FF2A9D8F" };

    void BuildPeople(IReadOnlyList<DiscordPerson> people)
    {
        _shown = people;
        _rings.Clear();
        PeopleList.Children.Clear();
        foreach (var p in people)
        {
            double size = people.Count <= 5 ? 76 : 54;   // pouca gente, rosto grande
            var face = new Grid { Width = size + 8, Height = size + 8 };
            // sem foto: círculo colorido com a inicial, sempre da mesma cor para a mesma pessoa
            face.Children.Add(new Ellipse { Width = size, Height = size, Fill = Fx.B(Colors[p.Id.Sum(c => c) % Colors.Length]) });
            face.Children.Add(new TextBlock
            {
                Text = p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?", FontSize = size * 0.4, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            if (p.Avatar.Length > 0)
                face.Children.Add(new Ellipse
                {
                    Width = size, Height = size,
                    Fill = new ImageBrush(new BitmapImage(new Uri(p.Avatar))) { Stretch = Stretch.UniformToFill }
                });
            var ring = new Ellipse { StrokeThickness = 3, Stroke = Brushes.Transparent };
            face.Children.Add(ring);
            _rings[p.Id] = ring;
            if (p.Muted || p.Deafened) face.Children.Add(Badge(p.Deafened));

            var box = new StackPanel { Width = size + 34, Margin = new Thickness(3, 0, 3, 4), ToolTip = p.Name + (p.Deafened ? " · sem ouvir" : p.Muted ? " · mudo" : "") };
            box.Children.Add(face);
            box.Children.Add(new TextBlock
            {
                Text = p.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0)
            });
            PeopleList.Children.Add(box);
        }
    }

    /// <summary>Selo vermelho no canto da foto: microfone ou fone riscado.</summary>
    Grid Badge(bool deaf)
    {
        var g = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        g.Children.Add(new Ellipse { Fill = Fx.B("#FFDA373C"), Stroke = Fx.B("#FF060608"), StrokeThickness = 3 });
        g.Children.Add(new TextBlock
        {
            Text = deaf ? "\uE7F6" : "\uE720", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10.5, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        g.Children.Add(new Line
        {
            X1 = 7.5, Y1 = 16.5, X2 = 16.5, Y2 = 7.5, Stroke = Brushes.White, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        return g;
    }

    async void Mute_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleMuteAsync();
    async void Deaf_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleDeafAsync();
    async void Camera_Click(object sender, RoutedEventArgs e) => await Hub.Discord.ToggleCameraAsync();
    async void Leave_Click(object sender, RoutedEventArgs e) => await Hub.Discord.LeaveAsync();
}
