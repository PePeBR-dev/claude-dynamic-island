using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace ClaudeIsland.Services;

public sealed record CalEvent(string Id, string Title, DateTime Start, DateTime End, bool AllDay, string? Location);

/// <summary>Google Agenda via OAuth de aplicativo para computador.</summary>
public sealed class AgendaService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public static string CredentialsPath => Path.Combine(AppSettings.Dir, "credentials.json");
    static string TokenDir => Path.Combine(AppSettings.Dir, "google-token-events");

    CalendarService? _svc;
    string _status = "Google Agenda não conectado";

    public bool HasCredentials => File.Exists(CredentialsPath);
    public bool IsConnected => _svc != null;
    public string Status { get => _status; private set { _status = value; Raise(nameof(Status)); } }

    bool _autoTried;

    /// <summary>Conecta sozinho (sem abrir navegador) na primeira vez que alguém precisa da agenda.</summary>
    public async Task EnsureConnectedAsync()
    {
        if (_svc != null || _autoTried) return;
        _autoTried = true;
        await ConnectAsync(false);
    }

    public async Task<bool> ConnectAsync(bool interactive)
    {
        if (!HasCredentials)
        {
            Status = "Falta o credentials.json do Google (veja o README)";
            return false;
        }

        bool hasToken = Directory.Exists(TokenDir) && Directory.EnumerateFiles(TokenDir).Any();
        if (!interactive && !hasToken)
        {
            Status = "Google Agenda não conectado";
            return false;
        }

        try
        {
            Status = "Conectando…";
            var cred = await Task.Run(async () =>
            {
                using var stream = new FileStream(CredentialsPath, FileMode.Open, FileAccess.Read);
                var secrets = GoogleClientSecrets.FromStream(stream).Secrets;
                return await GoogleWebAuthorizationBroker.AuthorizeAsync(
                    secrets,
                    new[] { CalendarService.Scope.CalendarEvents },
                    "user",
                    CancellationToken.None,
                    new FileDataStore(TokenDir, true));
            });

            _svc = new CalendarService(new BaseClientService.Initializer
            {
                HttpClientInitializer = cred,
                ApplicationName = "Claude Island"
            });
            Status = "Conectado ✓";
            Raise(nameof(IsConnected));
            return true;
        }
        catch (Exception ex)
        {
            _svc = null;
            Status = "Falha ao conectar: " + ex.Message;
            Raise(nameof(IsConnected));
            return false;
        }
    }

    public async Task<List<CalEvent>> GetEventsAsync(DateTime from, DateTime to)
    {
        var list = new List<CalEvent>();
        if (_svc == null) return list;
        try
        {
            var req = _svc.Events.List("primary");
            req.TimeMinDateTimeOffset = new DateTimeOffset(from);
            req.TimeMaxDateTimeOffset = new DateTimeOffset(to);
            req.SingleEvents = true;
            req.OrderBy = EventsResource.ListRequest.OrderByEnum.StartTime;
            req.MaxResults = 250;

            var res = await req.ExecuteAsync();
            foreach (var e in res.Items ?? new List<Event>())
            {
                if (e.Status == "cancelled") continue;

                bool allDay = e.Start?.DateTimeDateTimeOffset == null;
                DateTime start, end;
                if (allDay)
                {
                    if (e.Start?.Date == null) continue;
                    start = DateTime.Parse(e.Start.Date, CultureInfo.InvariantCulture);
                    end = e.End?.Date != null ? DateTime.Parse(e.End.Date, CultureInfo.InvariantCulture) : start.AddDays(1);
                }
                else
                {
                    start = e.Start!.DateTimeDateTimeOffset!.Value.LocalDateTime;
                    end = e.End?.DateTimeDateTimeOffset?.LocalDateTime ?? start.AddHours(1);
                }
                list.Add(new CalEvent(e.Id ?? "", string.IsNullOrWhiteSpace(e.Summary) ? "(sem título)" : e.Summary, start, end, allDay, e.Location));
            }
        }
        catch (Exception ex)
        {
            Status = "Erro ao ler a agenda: " + ex.Message;
        }
        return list;
    }

    public async Task<bool> AddEventAsync(string title, DateTime start, DateTime end)
    {
        if (_svc == null || string.IsNullOrWhiteSpace(title) || end <= start) return false;
        try
        {
            var ev = new Event
            {
                Summary = title.Trim(),
                Start = new EventDateTime { DateTimeDateTimeOffset = new DateTimeOffset(start) },
                End = new EventDateTime { DateTimeDateTimeOffset = new DateTimeOffset(end) }
            };
            await _svc.Events.Insert(ev, "primary").ExecuteAsync();
            Status = "Evento adicionado ✓";
            return true;
        }
        catch (Exception ex) { Status = "Erro ao adicionar evento: " + ex.Message; return false; }
    }

    public async Task<bool> DeleteEventAsync(string eventId)
    {
        if (_svc == null || string.IsNullOrWhiteSpace(eventId)) return false;
        try
        {
            await _svc.Events.Delete("primary", eventId).ExecuteAsync();
            Status = "Evento removido ✓";
            return true;
        }
        catch (Exception ex) { Status = "Erro ao remover evento: " + ex.Message; return false; }
    }

}
