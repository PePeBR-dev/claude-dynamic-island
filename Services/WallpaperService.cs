using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClaudeIsland.Services;

/// <summary>
/// Controla o Wallpaper Engine pela linha de comando oficial dele (wallpaper64.exe -control ...).
/// Não consome memória: só dispara o comando quando você clica.
/// </summary>
public sealed class WallpaperService
{
    const string SteamAppId = "431960";

    string? _exe;

    /// <summary>Caminho do wallpaper64.exe (configurado, ou achado na Steam). Null se não encontrado.</summary>
    public string? ExePath
    {
        get
        {
            if (_exe != null && File.Exists(_exe)) return _exe;
            var saved = Hub.Settings.WallpaperExe;
            if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved)) return _exe = saved;
            _exe = FindInSteam();
            if (_exe != null) { Hub.Settings.WallpaperExe = _exe; Hub.Settings.Save(); }
            return _exe;
        }
    }

    public void SetExe(string path)
    {
        _exe = path;
        Hub.Settings.WallpaperExe = path;
        Hub.Settings.Save();
    }

    public bool IsRunning => Process.GetProcessesByName("wallpaper64").Length > 0
                          || Process.GetProcessesByName("wallpaper32").Length > 0;

    static string? FindInSteam()
    {
        try
        {
            var roots = new List<string>();
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (var sub in new[] { @"Software\Valve\Steam", @"SOFTWARE\WOW6432Node\Valve\Steam", @"SOFTWARE\Valve\Steam" })
            {
                using var k = hive.OpenSubKey(sub);
                var p = (k?.GetValue("SteamPath") ?? k?.GetValue("InstallPath")) as string;
                if (!string.IsNullOrWhiteSpace(p)) roots.Add(p.Replace('/', '\\'));
            }

            // outras bibliotecas da Steam (outros discos)
            foreach (var r in roots.ToList())
            {
                var vdf = Path.Combine(r, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    roots.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }

            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var dir = Path.Combine(r, "steamapps", "common", "wallpaper_engine");
                foreach (var name in new[] { "wallpaper64.exe", "wallpaper32.exe" })
                {
                    var f = Path.Combine(dir, name);
                    if (File.Exists(f)) return f;
                }
            }
        }
        catch { }

        // instalação fora da Steam / caminhos comuns
        foreach (var f in new[]
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe",
            @"C:\Program Files\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe"
        })
            if (File.Exists(f)) return f;
        return null;
    }

    /// <summary>Abre a janela do Wallpaper Engine (pela Steam se o exe não for achado).</summary>
    public string Open()
    {
        try
        {
            var exe = ExePath;
            if (exe != null)
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("steam://rungameid/" + SteamAppId) { UseShellExecute = true });
            return "";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Executa wallpaper64.exe -control &lt;args&gt; sem abrir janela. Devolve erro ou "".</summary>
    public string Control(params string[] args)
    {
        var exe = ExePath;
        if (exe == null) return "Não achei o Wallpaper Engine. Use \"Localizar…\" e escolha o wallpaper64.exe.";
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-control");
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi)?.Dispose();
            return "";
        }
        catch (Exception ex) { return ex.Message; }
    }

    public string OpenFile(string path)
    {
        var err = Control("openWallpaper", "-file", path);
        if (err == "") AddRecent(path);
        return err;
    }

    public string OpenProfile(string name) => Control("openProfile", "-profile", name);

    void AddRecent(string path)
    {
        var l = Hub.Settings.WallpaperRecent;
        l.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        l.Insert(0, path);
        if (l.Count > 6) l.RemoveRange(6, l.Count - 6);
        Hub.Settings.Save();
    }
}
