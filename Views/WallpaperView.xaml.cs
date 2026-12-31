using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ClaudeIsland.Views;

public partial class WallpaperView : UserControl, IIslandView
{
    public double PreferredHeight => 282;

    public WallpaperView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    void Refresh()
    {
        bool found = Hub.Wallpaper.ExePath != null;
        StateText.Text = !found ? "Não encontrado neste PC"
                       : Hub.Wallpaper.IsRunning ? "● Em execução" : "○ Fechado (os botões abrem sozinhos)";
        LocateBtn.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
        if (!found) StatusText.Text = "Não achei o Wallpaper Engine automaticamente. Se ele está instalado, clique em \"Localizar\" e escolha o wallpaper64.exe (fica em steamapps\\common\\wallpaper_engine).";

        RecentList.Children.Clear();
        foreach (var p in Hub.Settings.WallpaperRecent)
        {
            var b = new Button
            {
                Style = (Style)FindResource("PillButton"),
                Content = new TextBlock { Text = NameOf(p), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = p },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 3),
                Tag = p
            };
            b.Click += Recent_Click;
            RecentList.Children.Add(b);
        }
    }

    static string NameOf(string path)
    {
        // wallpapers de pasta: ...\projects\...\<id>\project.json → usa o nome da pasta
        var file = Path.GetFileName(path);
        if (file.Equals("project.json", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(Path.GetDirectoryName(path) ?? path);
        return file;
    }

    void Report(string err, string ok)
    {
        StatusText.Text = err == "" ? ok : "✗ " + err;
        Refresh();
    }

    void Open_Click(object sender, RoutedEventArgs e) => Report(Hub.Wallpaper.Open(), "Abrindo o Wallpaper Engine…");

    void Ctl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string cmd }) return;
        Report(Hub.Wallpaper.Control(cmd), "✓ " + cmd);
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Escolha o wallpaper (project.json, .pkg, .mp4…)",
            Filter = "Wallpapers|project.json;*.pkg;*.mp4;*.webm;*.gif;*.jpg;*.jpeg;*.png|Todos os arquivos|*.*",
            CheckFileExists = true
        };
        var steam = FindWorkshopDir();
        if (steam != null) dlg.InitialDirectory = steam;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
            Report(Hub.Wallpaper.OpenFile(dlg.FileName), "✓ Wallpaper aplicado: " + NameOf(dlg.FileName));
    }

    /// <summary>Pasta onde a Steam guarda os wallpapers baixados da Oficina (se existir).</summary>
    static string? FindWorkshopDir()
    {
        var exe = Hub.Wallpaper.ExePath;
        if (exe == null) return null;
        // ...\steamapps\common\wallpaper_engine\wallpaper64.exe → ...\steamapps\workshop\content\431960
        var steamapps = Directory.GetParent(Path.GetDirectoryName(exe) ?? "")?.Parent?.FullName;
        if (steamapps == null) return null;
        var d = Path.Combine(steamapps, "workshop", "content", "431960");
        return Directory.Exists(d) ? d : null;
    }

    void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string p }) return;
        if (!File.Exists(p)) { Report("O arquivo não existe mais: " + p, ""); return; }
        Report(Hub.Wallpaper.OpenFile(p), "✓ Wallpaper aplicado: " + NameOf(p));
    }

    void Profile_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfileBox.Text.Trim();
        if (name.Length == 0) { StatusText.Text = "Digite o nome do perfil que você salvou no Wallpaper Engine."; return; }
        Report(Hub.Wallpaper.OpenProfile(name), "✓ Perfil aplicado: " + name);
    }

    void ProfileBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; Profile_Click(sender, e); }
    }

    void Locate_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Escolha o wallpaper64.exe", Filter = "Wallpaper Engine|wallpaper64.exe;wallpaper32.exe|Programas|*.exe" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            Hub.Wallpaper.SetExe(dlg.FileName);
            StatusText.Text = "✓ Caminho salvo.";
            Refresh();
        }
    }
}
