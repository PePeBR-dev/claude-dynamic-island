using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace ClaudeIsland.Services;

/// <summary>Um lugar por onde o som pode sair.</summary>
public sealed record AudioOutput(string Id, string Name, string Detail, string Glyph, bool Current);

/// <summary>Lista as saídas de som ligadas e troca a saída padrão do Windows.</summary>
internal static class AudioOutputs
{
    // tipo do aparelho, como o Windows o identifica (caixa, fone, headset, TV...)
    static readonly PropertyKey FormFactor = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

    public static List<AudioOutput> List()
    {
        var found = new List<AudioOutput>();
        using var en = new MMDeviceEnumerator();
        string current = "";
        try { using var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); current = def.ID; } catch { }

        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (d)
            {
                try
                {
                    var (name, detail) = Split(d);
                    found.Add(new AudioOutput(d.ID, name, detail, GlyphOf(d), d.ID == current));
                }
                catch { }                                   // aparelho desligado bem nessa hora
            }
        }
        return found.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>"Alto-falantes (Realtek Audio)" vira "Alto-falantes" e "Realtek Audio".</summary>
    static (string, string) Split(MMDevice d)
    {
        string full = d.FriendlyName, maker = d.DeviceFriendlyName, tail = " (" + maker + ")";
        return full.EndsWith(tail, StringComparison.Ordinal) && full.Length > tail.Length ? (full[..^tail.Length], maker) : (full, "");
    }

    static string GlyphOf(MMDevice d)
    {
        int kind = -1;
        try { if (d.Properties.Contains(FormFactor)) kind = Convert.ToInt32(d.Properties[FormFactor].Value); } catch { }
        return kind switch
        {
            3 => "\uE7F6",                                  // fone de ouvido
            5 or 6 => "\uE95B",                             // headset
            9 => "\uE7F4",                                  // TV ou monitor (HDMI)
            _ => "\uE7F5"                                   // caixa de som / alto-falante
        };
    }

    /// <summary>Passa o som para essa saída, inclusive o das chamadas.</summary>
    public static bool Use(string id)
    {
        object? o = null;
        try
        {
            o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"), true)!);
            var p = (IPolicyConfig)o!;
            bool ok = true;
            for (int role = 0; role < 3; role++) ok &= p.SetDefaultEndpoint(id, role) >= 0;
            return ok;
        }
        catch { return false; }
        finally { if (o != null) Marshal.ReleaseComObject(o); }
    }

    // O Windows não tem função pública para isto; é a mesma interface que os trocadores de som usam.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat(); void GetProcessingPeriod();
        void SetProcessingPeriod(); void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
