using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace ClaudeIsland.Services;

public sealed record NotifItem(long Id, string App, string Title, string Body, DateTime Time,
    string Aumid = "", string Launch = "", bool Protocol = false);

/// <summary>
/// Lê as notificações que estão na Central de Notificações do Windows (as mesmas dos "toasts").
/// O Windows guarda tudo em %LocalAppData%\Microsoft\Windows\Notifications\wpndatabase.db; o app lê uma
/// CÓPIA desse arquivo, só para leitura, e nada sai do seu PC. Não precisa de permissão especial.
/// </summary>
public sealed class NotificationService
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications");
    static string DbPath => Path.Combine(Dir, "wpndatabase.db");

    public bool Available => File.Exists(DbPath);

    /// <summary>Quando o banco do Windows mudou pela última vez (barato; serve para só reler quando há novidade).</summary>
    public DateTime LastChange()
    {
        try
        {
            var t = DateTime.MinValue;
            foreach (var f in new[] { DbPath, DbPath + "-wal" })
                if (File.Exists(f)) { var w = File.GetLastWriteTimeUtc(f); if (w > t) t = w; }
            return t;
        }
        catch { return DateTime.MinValue; }
    }

    /// <summary>Notificações atuais, da mais nova para a mais antiga. Chame fora da thread da interface.</summary>
    public List<NotifItem> Read(int max = 40)
    {
        var list = new List<NotifItem>();
        if (!Available) return list;

        var tmp = Path.Combine(Path.GetTempPath(), "ClaudeIsland_wpn_" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(tmp);
            var copy = Path.Combine(tmp, "wpn.db");
            // o Windows mantém o banco aberto: copia com compartilhamento (banco + log de escrita)
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var src = DbPath + suffix;
                if (!File.Exists(src)) continue;
                using var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var o = new FileStream(copy + suffix, FileMode.Create, FileAccess.Write);
                i.CopyTo(o);
            }

            using var conn = new SqliteConnection("Data Source=" + copy + ";Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT n.Id, h.PrimaryId, n.Payload, n.ArrivalTime " +
                "FROM Notification n LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                "WHERE n.Type = 'toast' ORDER BY n.ArrivalTime DESC LIMIT " + (max * 2);
            using var r = cmd.ExecuteReader();
            while (r.Read() && list.Count < max)
            {
                try
                {
                    long id = r.GetInt64(0);
                    string app = r.IsDBNull(1) ? "" : r.GetString(1);
                    string xml = r.IsDBNull(2) ? "" : ToText(r.GetValue(2));
                    DateTime when = r.IsDBNull(3) ? DateTime.Now : FromFileTime(r.GetInt64(3));

                    var (title, body, launch, protocol) = Parse(xml);
                    if (title.Length == 0 && body.Length == 0) continue;
                    list.Add(new NotifItem(id, FriendlyApp(app), title, body, when, app, launch, protocol));
                }
                catch { /* notificação em formato estranho: ignora só ela */ }
            }
        }
        catch { /* banco indisponível agora: devolve o que deu */ }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
        return list;
    }

    /// <summary>Apaga estas notificações da Central do Windows (é por app). Devolve os apps que o Windows não deixou limpar.</summary>
    public static List<string> Clear(IEnumerable<NotifItem> items)
    {
        var failed = new List<string>();
        var history = Windows.UI.Notifications.ToastNotificationManager.History;
        foreach (var app in items.GroupBy(i => i.Aumid))
        {
            try { history.Clear(app.Key); }
            catch { failed.Add(app.First().App); }
        }
        return failed;
    }

    static string ToText(object v)
    {
        if (v is byte[] b)
        {
            // pode vir em UTF-8 (com ou sem BOM) ou UTF-16
            if (b.Length > 1 && b[0] == 0xFF && b[1] == 0xFE) return System.Text.Encoding.Unicode.GetString(b, 2, b.Length - 2);
            var s = System.Text.Encoding.UTF8.GetString(b);
            return s.TrimStart('﻿');
        }
        return v?.ToString() ?? "";
    }

    static DateTime FromFileTime(long ft)
    {
        try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
        catch { return DateTime.Now; }
    }

    static (string Title, string Body, string Launch, bool Protocol) Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return ("", "", "", false);
        var doc = XDocument.Parse(xml);
        var texts = doc.Descendants()
            .Where(e => e.Name.LocalName == "text" && (string?)e.Attribute("placement") != "attribution")
            .Select(e => e.Value.Trim())
            .Where(s => s.Length > 0)
            .ToList();
        if (texts.Count == 0) return ("", "", "", false);
        // "launch" é o endereço que o app quer receber de volta quando a pessoa clica
        string launch = (string?)doc.Root?.Attribute("launch") ?? "";
        bool protocol = string.Equals((string?)doc.Root?.Attribute("activationType"), "protocol", StringComparison.OrdinalIgnoreCase);
        return (texts[0], string.Join("\n", texts.Skip(1)), launch, protocol);
    }

    /// <summary>Transforma o identificador do app (AUMID/caminho) em algo legível.</summary>
    static string FriendlyApp(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "Windows";
        string s = id;
        try
        {
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = Path.GetFileNameWithoutExtension(s);
            else if (s.Contains('!')) s = s.Split('!')[0].Split('_')[0];     // Pacote_hash!App → Pacote
            if (s.Contains('.') && !s.Contains(' ')) s = s[(s.LastIndexOf('.') + 1)..];
        }
        catch { }
        s = s.Replace("Microsoft", "").Trim('.', '_', ' ');
        if (s.Length > 7 && s.EndsWith("Desktop", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 7);   // WhatsAppDesktop
        if (s.Length == 0) s = id;
        return char.ToUpper(s[0]) + s[1..];
    }
}
