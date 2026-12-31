using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ClaudeIsland.Services;

/// <summary>Uma hora da previsão.</summary>
public sealed record ForecastHour(int Hour, string Emoji, int Temp, int RainPct);

/// <summary>Um dia da previsão (com as 24 horas).</summary>
public sealed record ForecastDay(DateTime Date, string Emoji, string Desc, int Max, int Min, int RainMax, List<ForecastHour> Hours);

/// <summary>Clima via Open-Meteo (gratuito, sem chave). Localização: cidade nas configurações ou, se vazia, por IP.</summary>
public sealed class WeatherService : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    string _temp = "--°", _emoji = "⛅", _desc = "", _city = "";
    (double Lat, double Lon, string City, string Key)? _loc;

    public string Temp { get => _temp; private set { _temp = value; Raise(nameof(Temp)); } }
    public string Emoji { get => _emoji; private set { _emoji = value; Raise(nameof(Emoji)); } }
    public string Description { get => _desc; private set { _desc = value; Raise(nameof(Description)); } }
    string _source = "";
    /// <summary>De onde vieram os dados agora: "Google" ou "Open-Meteo".</summary>
    public string Source { get => _source; private set { _source = value; Raise(nameof(Source)); } }
    /// <summary>Último erro ao falar com o Google (vazio = ok / chave não usada).</summary>
    public string GoogleError { get; private set; } = "";
    public string City { get => _city; private set { _city = value; Raise(nameof(City)); } }

    /// <summary>Hoje + 4 dias, com previsão hora a hora. Renova sozinha a cada dia.</summary>
    public IReadOnlyList<ForecastDay> Forecast { get; private set; } = new List<ForecastDay>();
    public event Action? ForecastUpdated;
    DateTime _forecastAt = DateTime.MinValue;

    /// <summary>Atualiza a previsão se ela estiver velha ou se já virou o dia.</summary>
    public async Task EnsureFreshAsync()
    {
        bool stale = Forecast.Count == 0 || Forecast[0].Date != DateTime.Today || DateTime.Now - _forecastAt > TimeSpan.FromMinutes(30);
        if (stale) await RefreshAsync();
    }

    public async Task StartAsync()
    {
        await RefreshAsync();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMinutes(20) };
        t.Tick += async (_, _) => await RefreshAsync();
        t.Start();
    }

    public async Task RefreshAsync(bool forceLocation = false)
    {
        try
        {
            if (forceLocation) _loc = null;
            var loc = await ResolveLocationAsync();
            if (loc == null) return;

            // 1) Google Weather API (se houver chave); se falhar, cai no Open-Meteo
            var gkey = Hub.Settings.GoogleWeatherKey;
            GoogleError = "";
            if (!string.IsNullOrWhiteSpace(gkey))
            {
                try { await RefreshGoogleAsync(loc.Value.Lat, loc.Value.Lon, loc.Value.City, gkey.Trim()); return; }
                catch (Exception ex) { GoogleError = ShortError(ex); }
            }

            var inv = CultureInfo.InvariantCulture;
            var url = $"https://api.open-meteo.com/v1/forecast?latitude={loc.Value.Lat.ToString(inv)}&longitude={loc.Value.Lon.ToString(inv)}" +
                      "&current=temperature_2m,weather_code,is_day" +
                      "&hourly=temperature_2m,precipitation_probability,weather_code,is_day" +
                      "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                      "&forecast_days=5&timezone=auto";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var cur = doc.RootElement.GetProperty("current");
            double t = cur.GetProperty("temperature_2m").GetDouble();
            int code = cur.GetProperty("weather_code").GetInt32();
            bool day = cur.GetProperty("is_day").GetInt32() == 1;

            var (emoji, desc) = Describe(code, day);
            Temp = $"{Math.Round(t)}°";
            Emoji = emoji;
            Description = desc;
            City = loc.Value.City;
            Source = "Open-Meteo";

            try { ParseForecast(doc.RootElement); } catch { /* previsão é opcional */ }
        }
        catch { /* offline: mantém o último valor */ }
    }

    void ParseForecast(JsonElement root)
    {
        var daily = root.GetProperty("daily");
        var dDates = daily.GetProperty("time");
        var dCode = daily.GetProperty("weather_code");
        var dMax = daily.GetProperty("temperature_2m_max");
        var dMin = daily.GetProperty("temperature_2m_min");
        var dRain = daily.GetProperty("precipitation_probability_max");

        var hourly = root.GetProperty("hourly");
        var hTime = hourly.GetProperty("time");
        var hTemp = hourly.GetProperty("temperature_2m");
        var hRain = hourly.GetProperty("precipitation_probability");
        var hCode = hourly.GetProperty("weather_code");
        var hDay = hourly.GetProperty("is_day");

        var byDate = new Dictionary<DateTime, List<ForecastHour>>();
        for (int i = 0; i < hTime.GetArrayLength(); i++)
        {
            if (!DateTime.TryParse(hTime[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) continue;
            if (hTemp[i].ValueKind != JsonValueKind.Number) continue;
            if (!byDate.TryGetValue(t.Date, out var list)) byDate[t.Date] = list = new List<ForecastHour>();
            bool day = hDay[i].ValueKind == JsonValueKind.Number && hDay[i].GetInt32() == 1;
            int rain = hRain[i].ValueKind == JsonValueKind.Number ? (int)Math.Round(hRain[i].GetDouble()) : 0;
            list.Add(new ForecastHour(t.Hour, Describe(hCode[i].GetInt32(), day).Emoji, (int)Math.Round(hTemp[i].GetDouble()), rain));
        }

        var result = new List<ForecastDay>();
        for (int i = 0; i < dDates.GetArrayLength() && result.Count < 5; i++)
        {
            if (!DateTime.TryParse(dDates[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            var (emoji, desc) = Describe(dCode[i].GetInt32(), true);
            int rain = dRain[i].ValueKind == JsonValueKind.Number ? (int)Math.Round(dRain[i].GetDouble()) : 0;
            byDate.TryGetValue(d.Date, out var hours);
            result.Add(new ForecastDay(d.Date, emoji, desc,
                (int)Math.Round(dMax[i].GetDouble()), (int)Math.Round(dMin[i].GetDouble()), rain, hours ?? new List<ForecastHour>()));
        }

        if (result.Count == 0) return;
        Forecast = result;
        _forecastAt = DateTime.Now;
        ForecastUpdated?.Invoke();
    }


    // =====================================================================
    //  Google Weather API  (weather.googleapis.com)
    // =====================================================================
    static string ShortError(Exception ex)
    {
        var m = ex.Message;
        if (m.Contains("403")) return "403: a Weather API não está ativada no projeto ou a chave não tem permissão.";
        if (m.Contains("400")) return "400: chave inválida ou pedido recusado pelo Google.";
        if (m.Contains("429")) return "429: limite de uso da API atingido.";
        return m.Length > 140 ? m[..140] : m;
    }

    async Task<JsonElement> GetGoogleAsync(string endpoint, string key, double lat, double lon, string extra)
    {
        var inv = CultureInfo.InvariantCulture;
        var url = $"https://weather.googleapis.com/v1/{endpoint}?key={Uri.EscapeDataString(key)}" +
                  $"&location.latitude={lat.ToString(inv)}&location.longitude={lon.ToString(inv)}&languageCode=pt-BR{extra}";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        return doc.RootElement.Clone();
    }

    static double? Num(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
    }

    static string? Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    async Task RefreshGoogleAsync(double lat, double lon, string city, string key)
    {
        // agora
        var cur = await GetGoogleAsync("currentConditions:lookup", key, lat, lon, "");
        double temp = Num(cur, "temperature", "degrees") ?? throw new InvalidOperationException("resposta sem temperatura");
        bool isDay = !cur.TryGetProperty("isDaytime", out var idv) || idv.ValueKind != JsonValueKind.False;
        string type = Str(cur, "weatherCondition", "type") ?? "";
        string desc = Str(cur, "weatherCondition", "description", "text") ?? "";
        var (emoji, fallbackDesc) = DescribeGoogle(type, isDay);

        // hora a hora (5 dias = 120 h, em páginas)
        var byDate = new Dictionary<DateTime, List<ForecastHour>>();
        string? token = null;
        for (int page = 0; page < 8; page++)
        {
            var extra = "&hours=120&pageSize=24" + (token != null ? "&pageToken=" + Uri.EscapeDataString(token) : "");
            var hr = await GetGoogleAsync("forecast/hours:lookup", key, lat, lon, extra);
            if (hr.TryGetProperty("forecastHours", out var arr))
                foreach (var h in arr.EnumerateArray())
                {
                    var dt = Obj(h, "displayDateTime");
                    if (dt == null) continue;
                    int y = (int)(Num(dt.Value, "year") ?? 0), mo = (int)(Num(dt.Value, "month") ?? 0), d = (int)(Num(dt.Value, "day") ?? 0);
                    int hour = (int)(Num(dt.Value, "hours") ?? 0);
                    if (y == 0 || mo == 0 || d == 0) continue;
                    var date = new DateTime(y, mo, d);
                    double? t = Num(h, "temperature", "degrees");
                    if (t == null) continue;
                    bool day = !h.TryGetProperty("isDaytime", out var dv) || dv.ValueKind != JsonValueKind.False;
                    int rain = (int)Math.Round(Num(h, "precipitation", "probability", "percent") ?? 0);
                    if (!byDate.TryGetValue(date, out var list)) byDate[date] = list = new List<ForecastHour>();
                    list.Add(new ForecastHour(hour, DescribeGoogle(Str(h, "weatherCondition", "type") ?? "", day).Emoji, (int)Math.Round(t.Value), rain));
                }
            token = hr.TryGetProperty("nextPageToken", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString() : null;
            if (string.IsNullOrEmpty(token)) break;
        }

        // dias (hoje + 4)
        var dy = await GetGoogleAsync("forecast/days:lookup", key, lat, lon, "&days=5&pageSize=5");
        var result = new List<ForecastDay>();
        if (dy.TryGetProperty("forecastDays", out var days))
            foreach (var d in days.EnumerateArray())
            {
                if (result.Count >= 5) break;
                var dd = Obj(d, "displayDate");
                if (dd == null) continue;
                var date = new DateTime((int)(Num(dd.Value, "year") ?? 0), (int)(Num(dd.Value, "month") ?? 0), (int)(Num(dd.Value, "day") ?? 0));
                string dType = Str(d, "daytimeForecast", "weatherCondition", "type") ?? Str(d, "nighttimeForecast", "weatherCondition", "type") ?? "";
                var (dEmoji, dFallback) = DescribeGoogle(dType, true);
                string dDesc = Str(d, "daytimeForecast", "weatherCondition", "description", "text") ?? dFallback;
                int rainMax = (int)Math.Round(Math.Max(
                    Num(d, "daytimeForecast", "precipitation", "probability", "percent") ?? 0,
                    Num(d, "nighttimeForecast", "precipitation", "probability", "percent") ?? 0));
                byDate.TryGetValue(date, out var hours);
                hours?.Sort((a, b) => a.Hour.CompareTo(b.Hour));
                result.Add(new ForecastDay(date, dEmoji, dDesc,
                    (int)Math.Round(Num(d, "maxTemperature", "degrees") ?? 0), (int)Math.Round(Num(d, "minTemperature", "degrees") ?? 0),
                    Math.Max(rainMax, hours?.Count > 0 ? hours.Max(h => h.RainPct) : 0), hours ?? new List<ForecastHour>()));
            }
        if (result.Count == 0) throw new InvalidOperationException("o Google não devolveu a previsão dos dias");

        Temp = $"{Math.Round(temp)}°";
        Emoji = emoji;
        Description = string.IsNullOrWhiteSpace(desc) ? fallbackDesc : desc;
        City = city;
        Source = "Google";
        Forecast = result;
        _forecastAt = DateTime.Now;
        ForecastUpdated?.Invoke();
    }

    // tipos de condição do Google → emoji + descrição (só usada se o texto em português não vier)
    static (string Emoji, string Desc) DescribeGoogle(string type, bool day)
    {
        string t = type.ToUpperInvariant();
        if (t.Contains("THUNDER")) return ("⛈️", "Tempestade");
        if (t.Contains("SNOW") || t.Contains("BLIZZARD") || t.Contains("FLURR") || t.Contains("HAIL") || t.Contains("SLEET")) return ("❄️", "Neve");
        if (t.Contains("HEAVY_RAIN") || t == "RAIN_PERIODICALLY_HEAVY" || t.Contains("MODERATE_TO_HEAVY")) return ("🌧️", "Chuva forte");
        if (t.Contains("SHOWER")) return (t.Contains("LIGHT") || t.Contains("CHANCE") ? "🌦️" : "🌧️", "Pancadas de chuva");
        if (t.Contains("RAIN")) return (t.Contains("LIGHT") ? "🌦️" : "🌧️", "Chuva");
        if (t.Contains("FOG") || t.Contains("HAZE") || t.Contains("SMOKE") || t.Contains("MIST")) return ("🌫️", "Neblina");
        if (t == "CLEAR") return (day ? "☀️" : "🌙", "Céu limpo");
        if (t == "MOSTLY_CLEAR") return (day ? "🌤️" : "🌙", "Predomínio de sol");
        if (t == "PARTLY_CLOUDY") return ("⛅", "Parcialmente nublado");
        if (t == "MOSTLY_CLOUDY") return ("🌥️", "Muito nublado");
        if (t == "CLOUDY") return ("☁️", "Nublado");
        if (t.Contains("WIND")) return ("💨", "Ventania");
        return ("⛅", "—");
    }

    /// <summary>Previsão horária dos próximos cinco dias, agrupada por data local.</summary>
    public async Task<string> GetFiveDayHourlyForecastAsync()
    {
        var loc = await ResolveLocationAsync();
        if (loc == null) throw new InvalidOperationException("não consegui identificar sua cidade. Defina a cidade em Configurações → Clima.");

        var inv = CultureInfo.InvariantCulture;
        var url = $"https://api.open-meteo.com/v1/forecast?latitude={loc.Value.Lat.ToString(inv)}&longitude={loc.Value.Lon.ToString(inv)}" +
                  "&hourly=temperature_2m,precipitation_probability,weather_code,wind_speed_10m&forecast_days=6&timezone=auto";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var root = doc.RootElement;
        var hourly = root.GetProperty("hourly");
        var times = hourly.GetProperty("time");
        var temps = hourly.GetProperty("temperature_2m");
        var rain = hourly.GetProperty("precipitation_probability");
        var codes = hourly.GetProperty("weather_code");
        var winds = hourly.GetProperty("wind_speed_10m");

        var now = DateTime.Now;
        var firstDay = now.Date;
        var lastDay = firstDay.AddDays(4);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Previsão horária para {loc.Value.City} — próximos 5 dias");
        sb.AppendLine("Temperatura • chance de chuva • vento");
        DateTime? activeDay = null;
        int count = 0;

        for (int i = 0; i < times.GetArrayLength(); i++)
        {
            var timeText = times[i].GetString();
            if (!DateTime.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localTime))
                continue;
            if (localTime.Date < firstDay || localTime.Date > lastDay || localTime < now.AddMinutes(-30))
                continue;

            if (activeDay != localTime.Date)
            {
                activeDay = localTime.Date;
                var label = localTime.Date == now.Date ? "Hoje" :
                    localTime.Date == now.Date.AddDays(1) ? "Amanhã" :
                    localTime.ToString("dddd, dd/MM", new CultureInfo("pt-BR"));
                sb.AppendLine();
                sb.AppendLine(label);
            }

            int code = codes[i].GetInt32();
            var (emoji, desc) = Describe(code, localTime.Hour >= 6 && localTime.Hour < 18);
            int temp = (int)Math.Round(temps[i].GetDouble());
            int rainPct = rain[i].ValueKind == JsonValueKind.Number ? rain[i].GetInt32() : 0;
            int wind = (int)Math.Round(winds[i].GetDouble());
            sb.AppendLine($"{localTime:HH}h  {emoji} {temp}°C  chuva {rainPct}%  vento {wind} km/h — {desc}");
            count++;
        }

        if (count == 0) throw new InvalidOperationException("a API não retornou horários para os próximos dias. Tente novamente.");
        return sb.ToString().TrimEnd();
    }

    async Task<(double Lat, double Lon, string City, string Key)?> ResolveLocationAsync()
    {
        var wanted = Hub.Settings.City.Trim();
        if (_loc != null && _loc.Value.Key == wanted) return _loc;

        try
        {
            if (wanted.Length > 0)
            {
                var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(wanted)}&count=1&language=pt";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                if (doc.RootElement.TryGetProperty("results", out var res) && res.GetArrayLength() > 0)
                {
                    var r = res[0];
                    _loc = (r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), r.GetProperty("name").GetString() ?? wanted, wanted);
                    return _loc;
                }
            }
            else
            {
                try
                {
                    using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://ipapi.co/json/"));
                    var r = doc.RootElement;
                    _loc = (r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), r.GetProperty("city").GetString() ?? "", "");
                    return _loc;
                }
                catch
                {
                    using var doc = JsonDocument.Parse(await Http.GetStringAsync("http://ip-api.com/json/?fields=lat,lon,city"));
                    var r = doc.RootElement;
                    _loc = (r.GetProperty("lat").GetDouble(), r.GetProperty("lon").GetDouble(), r.GetProperty("city").GetString() ?? "", "");
                    return _loc;
                }
            }
        }
        catch { }
        return _loc;
    }

    // Códigos WMO → emoji + descrição
    static (string Emoji, string Desc) Describe(int code, bool day) => code switch
    {
        0 => (day ? "☀️" : "🌙", "Céu limpo"),
        1 => (day ? "🌤️" : "🌙", "Predomínio de sol"),
        2 => ("⛅", "Parcialmente nublado"),
        3 => ("☁️", "Nublado"),
        45 or 48 => ("🌫️", "Neblina"),
        >= 51 and <= 57 => ("🌦️", "Garoa"),
        >= 61 and <= 67 => ("🌧️", "Chuva"),
        >= 71 and <= 77 => ("❄️", "Neve"),
        >= 80 and <= 82 => ("🌧️", "Pancadas de chuva"),
        85 or 86 => ("❄️", "Pancadas de neve"),
        >= 95 => ("⛈️", "Tempestade"),
        _ => ("⛅", "—")
    };
}
