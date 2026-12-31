using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace ClaudeIsland.Services;

/// <summary>
/// Abre uma notificação como se você tivesse clicado nela no Windows: o app recebe o mesmo "endereço" que
/// guardou no aviso e vai direto ao assunto (no WhatsApp, a conversa de quem mandou a mensagem).
/// </summary>
public static class NotificationOpener
{
    /// <summary>Devolve "" se deu certo, ou o motivo.</summary>
    public static Task<string> OpenAsync(NotifItem n)
    {
        AllowSetForegroundWindow(-1);      // quem acabou de receber o clique pode ceder a frente da tela ao app
        return Task.Run(() => Open(n));
    }

    static string Open(NotifItem n)
    {
        try
        {
            if (n.Protocol) return OpenAddress(n);

            // 1) app que registrou um "atendente de cliques": entrega o endereço da notificação
            if (n.Launch.Length > 0 && FindActivator(n.Aumid) is Guid clsid)
            {
                try { ComActivate(clsid, n.Aumid, n.Launch); BringForward(n.Aumid); return ""; }
                catch (Exception) { /* não atendeu: ao menos abre o app */ }
            }
            // 2) apps da Store sem atendente recebem o endereço ao abrir; os demais só abrem
            return OpenApp(n.Aumid, n.Launch);
        }
        catch (Exception ex) { return "Não consegui abrir: " + ex.Message; }
    }

    /// <summary>Se o app abriu a conversa mas ficou atrás das outras janelas, traz a janela dele para a frente.</summary>
    static void BringForward(string aumid)
    {
        int bang = aumid.IndexOf('!');
        if (bang < 0) return;
        try
        {
            var folders = new PackageManager().FindPackagesForUser("", aumid.Substring(0, bang)).Select(p => p.InstalledLocation.Path).ToList();
            for (int i = 0; i < 12; i++)                       // até 3 s, para dar tempo de o app abrir
            {
                System.Threading.Thread.Sleep(250);
                foreach (var p in Process.GetProcesses())
                    using (p)
                    {
                        IntPtr window;
                        try
                        {
                            window = p.MainWindowHandle;
                            if (window == IntPtr.Zero) continue;
                            var exe = p.MainModule?.FileName ?? "";
                            if (!folders.Any(f => exe.StartsWith(f, StringComparison.OrdinalIgnoreCase))) continue;
                        }
                        catch { continue; }                    // processo de sistema ou que acabou de fechar
                        if (GetForegroundWindow() == window) return;
                        if (i < 2) continue;                   // primeiro deixa o próprio app se mostrar
                        if (IsIconic(window)) ShowWindow(window, 9 /* restaurar */);
                        SetForegroundWindow(window);
                        return;
                    }
            }
        }
        catch { }
    }

    /// <summary>Notificações que apontam para um link (nvidiaapp://…) ou para uma pasta.</summary>
    static string OpenAddress(NotifItem n)
    {
        if (Uri.TryCreate(n.Launch, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile)
            {
                Process.Start(new ProcessStartInfo(n.Launch) { UseShellExecute = true });
                return "";
            }
            // arquivo: mostra na pasta, nunca executa
            if (!uri.IsUnc && Directory.Exists(uri.LocalPath)) { Explorer(uri.LocalPath); return ""; }
            if (!uri.IsUnc && File.Exists(uri.LocalPath)) { Explorer("/select," + uri.LocalPath); return ""; }
        }
        return OpenApp(n.Aumid, "");
    }

    static void Explorer(string target)
    {
        bool select = target.StartsWith("/select,", StringComparison.Ordinal);
        var path = select ? target["/select,".Length..] : target;
        Process.Start(new ProcessStartInfo("explorer.exe", (select ? "/select," : "") + "\"" + path + "\"") { UseShellExecute = false });
    }

    static string OpenApp(string aumid, string args)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Esta notificação não diz qual app abrir.";
        if (aumid.Contains('!'))
        {
            var manager = (IApplicationActivationManager)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"))!)!;
            CoAllowSetForegroundWindow(manager, IntPtr.Zero);
            int hr = manager.ActivateApplication(aumid, args, 0, out _);
            return hr >= 0 ? "" : "O Windows não abriu o app (0x" + hr.ToString("X8") + ").";
        }
        Explorer("shell:AppsFolder\\" + aumid);
        return "";
    }

    // ------------------------------------------------------------------
    /// <summary>Onde o app declara quem atende os cliques: no pacote, no registro ou no atalho do menu Iniciar.</summary>
    internal static Guid? FindActivator(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return null;
        try
        {
            int bang = aumid.IndexOf('!');
            if (bang > 0)
            {
                string family = aumid[..bang], appId = aumid[(bang + 1)..];
                foreach (var p in new PackageManager().FindPackagesForUser("", family))
                {
                    var manifest = XDocument.Load(Path.Combine(p.InstalledLocation.Path, "AppxManifest.xml"));
                    var value = manifest.Descendants().Where(e => e.Name.LocalName == "Application" && (string?)e.Attribute("Id") == appId)
                        .Descendants().Select(e => (string?)e.Attribute("ToastActivatorCLSID")).FirstOrDefault(v => v != null);
                    if (Guid.TryParse(value, out var g)) return g;
                }
                return null;
            }

            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var key = root.OpenSubKey("Software\\Classes\\AppUserModelId\\" + aumid);
                if (Guid.TryParse(key?.GetValue("CustomActivator") as string, out var g)) return g;
            }

            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic? item = shell.NameSpace("shell:AppsFolder")?.ParseName(aumid);
            object? prop = item?.ExtendedProperty("System.AppUserModel.ToastActivatorCLSID");
            if (Guid.TryParse(prop?.ToString(), out var s)) return s;
        }
        catch { }
        return null;
    }

    internal static void ComActivate(Guid clsid, string aumid, string launch)
    {
        var iid = typeof(INotificationActivationCallback).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 4 /* servidor em outro processo */, ref iid, out var obj));
        try
        {
            CoAllowSetForegroundWindow(obj, IntPtr.Zero);
            Marshal.ThrowExceptionForHR(((INotificationActivationCallback)obj).Activate(aumid, launch, IntPtr.Zero, 0));
        }
        finally { if (Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("ole32.dll")] static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object o, IntPtr reserved);
    [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
}

[ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INotificationActivationCallback
{
    [PreserveSig]
    int Activate([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string invokedArgs, IntPtr data, uint count);
}

[ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IApplicationActivationManager
{
    [PreserveSig]
    int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
}
