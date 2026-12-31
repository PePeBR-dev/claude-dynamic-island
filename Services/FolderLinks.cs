using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeIsland.Services;

public sealed class FolderLink
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>Os atalhos de pastas da ilha.</summary>
internal static class FolderLinks
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token);

    /// <summary>Na primeira vez, começa com as pastas mais usadas (no lugar certo, mesmo se foram mudadas de disco).</summary>
    public static List<FolderLink> All()
    {
        var s = Hub.Settings;
        if (!s.FoldersSeeded)
        {
            void Known(string name, string id)
            {
                try
                {
                    var p = SHGetKnownFolderPath(new Guid(id), 0, IntPtr.Zero);
                    if (Directory.Exists(p)) s.Folders.Add(new FolderLink { Name = name, Path = p });
                }
                catch { }
            }
            Known("Downloads", "374DE290-123F-4565-9164-39C4925E467B");
            Known("Área de Trabalho", "B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
            Known("Documentos", "FDD39AD0-238F-46AF-ADB4-6C85480369C7");
            Known("Imagens", "33E28130-4E1E-4676-835A-98395C3BC3BB");
            s.FoldersSeeded = true;
            s.Save();
        }
        return s.Folders;
    }

    public static bool Add(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        if (All().Any(f => string.Equals(f.Path.TrimEnd('\\'), full.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return false;
        var name = System.IO.Path.GetFileName(full.TrimEnd('\\'));
        Hub.Settings.Folders.Add(new FolderLink { Name = name.Length > 0 ? name : full, Path = full });
        Hub.Settings.Save();
        return true;
    }

    public static void Remove(FolderLink f)
    {
        if (Hub.Settings.Folders.Remove(f)) Hub.Settings.Save();
    }

    /// <summary>Abre a pasta no Explorador. Falso = a pasta não existe mais (ou o disco está desligado).</summary>
    public static async Task<bool> OpenAsync(FolderLink f)
    {
        if (!await Task.Run(() => Directory.Exists(f.Path))) return false;       // disco de rede pode demorar
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(f.Path);
        Process.Start(psi);
        return true;
    }

    /// <summary>A janela do Windows para escolher uma pasta. Fica em uma linha própria, para a ilha poder recolher.</summary>
    public static Task<string?> PickAsync()
    {
        var done = new TaskCompletionSource<string?>();
        var t = new Thread(() =>
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Escolha a pasta para colocar na ilha" };
                done.SetResult(dlg.ShowDialog() == true ? dlg.FolderName : null);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true, Name = "Escolher pasta" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }
}
