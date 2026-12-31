using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace ClaudeIsland.Services;

public enum WifiResult { Ok, NeedsPassword, Failed }

/// <summary>Uma rede Wi-Fi visível (várias antenas com o mesmo nome viram uma só, com o melhor sinal).</summary>
public sealed record WifiNet(string Ssid, int Bars, bool Secured, bool Connected, WiFiAvailableNetwork Native);

/// <summary>
/// Lista as redes Wi-Fi ao alcance e conecta na que você escolher, usando a API de Wi-Fi do Windows
/// (a mesma do painel do sistema). Redes já salvas conectam sem pedir senha.
/// </summary>
public sealed class WifiService
{
    WiFiAdapter? _ad;

    /// <summary>Prepara o adaptador. Devolve (false, motivo) se não houver Wi-Fi ou o Windows negar o acesso.</summary>
    public async Task<(bool Ok, string Message)> EnsureAdapterAsync()
    {
        if (_ad != null) return (true, "");
        try
        {
            var access = await WiFiAdapter.RequestAccessAsync();
            if (access != WiFiAccessStatus.Allowed)
                return (false, "O Windows bloqueou o acesso ao Wi-Fi. Abra Configurações → Privacidade e segurança → Localização e permita o acesso.");

            var adapters = await WiFiAdapter.FindAllAdaptersAsync();
            _ad = adapters.FirstOrDefault();
            return _ad == null ? (false, "Este PC não tem adaptador Wi-Fi.") : (true, "");
        }
        catch (Exception ex) { return (false, "Não consegui acessar o Wi-Fi: " + ex.Message); }
    }

    public async Task<string?> CurrentSsidAsync()
    {
        if (_ad == null) return null;
        try
        {
            var profile = await _ad.NetworkAdapter.GetConnectedProfileAsync();
            return profile?.WlanConnectionProfileDetails?.GetConnectedSsid();
        }
        catch { return null; }
    }

    /// <summary>Redes visíveis. Com rescan=true pede ao Windows para procurar de novo (leva alguns segundos).</summary>
    public async Task<List<WifiNet>> ScanAsync(bool rescan)
    {
        var result = new List<WifiNet>();
        if (_ad == null) return result;

        if (rescan) { try { await _ad.ScanAsync(); } catch { } }

        var current = await CurrentSsidAsync();
        var report = _ad.NetworkReport;
        if (report == null) return result;

        foreach (var g in report.AvailableNetworks
                     .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                     .GroupBy(n => n.Ssid))
        {
            var best = g.OrderByDescending(n => n.SignalBars).First();
            bool secured = best.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.Open80211;
            result.Add(new WifiNet(g.Key, best.SignalBars, secured,
                string.Equals(g.Key, current, StringComparison.Ordinal), best));
        }

        return result
            .OrderByDescending(n => n.Connected)
            .ThenByDescending(n => n.Bars)
            .ThenBy(n => n.Ssid, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Conecta. Sem senha, usa o perfil salvo no Windows; se não houver, devolve NeedsPassword.</summary>
    public async Task<(WifiResult Result, string Message)> ConnectAsync(WifiNet net, string? password)
    {
        if (_ad == null) return (WifiResult.Failed, "Wi-Fi indisponível.");
        try
        {
            WiFiConnectionResult r;
            if (string.IsNullOrEmpty(password))
                r = await _ad.ConnectAsync(net.Native, WiFiReconnectionKind.Automatic);
            else
                r = await _ad.ConnectAsync(net.Native, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });

            return r.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => (WifiResult.Ok, ""),
                WiFiConnectionStatus.InvalidCredential => (WifiResult.NeedsPassword, "Senha necessária ou incorreta."),
                WiFiConnectionStatus.NetworkNotAvailable => (WifiResult.Failed, "A rede saiu do alcance."),
                WiFiConnectionStatus.Timeout => (WifiResult.Failed, "Tempo esgotado ao conectar."),
                WiFiConnectionStatus.AccessRevoked => (WifiResult.Failed, "O Windows negou a conexão."),
                WiFiConnectionStatus.UnsupportedAuthenticationProtocol => (WifiResult.Failed, "Tipo de segurança não suportado (rede corporativa?). Conecte pelo painel do Windows."),
                _ => (WifiResult.Failed, "Não foi possível conectar.")
            };
        }
        catch (Exception ex) { return (WifiResult.Failed, ex.Message); }
    }

    public void Disconnect()
    {
        try { _ad?.Disconnect(); } catch { }
    }
}
