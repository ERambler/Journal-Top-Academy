using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TopJournal;

/// <summary>
/// Клиент неофициального API MyStat (msapi.top-academy.ru/api/v2).
/// Особенность: WAF требует заголовок Referer (см. API.md в topacademy-api).
/// </summary>
public sealed class MystatApi
{
    public const string BaseUrl = "https://msapi.top-academy.ru/api/v2/";
    public const string AppKey = "6a56a5df2667e65aab73ce76d1dd737f7d1faef9c52e8b8c55ac75f565d8e8a6";

    // JSON — через Source Generator (AppJson), совместимо с PublishTrimmed

    readonly HttpClient _http;
    Tokens? _tokens;

    public string? SavedLogin { get; set; }
    public string? SavedPassword { get; set; }

    public MystatApi(string? login = null, string? password = null, Tokens? tokens = null)
    {
        SavedLogin = login;
        SavedPassword = password;
        _tokens = tokens;
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Referrer = new Uri("https://journalka.top-academy.ru/");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    // ------------------------------------------------------------------ auth

    public async Task<Tokens> LoginAsync(string username, string password)
    {
        var body = new { username, password, application_key = AppKey };
        var resp = await _http.PostAsJsonAsync("auth/login", body);
        resp.EnsureSuccessStatusCode();
        var tokens = JsonSerializer.Deserialize<Tokens>(
            await resp.Content.ReadAsStringAsync(), AppJson.Default.Tokens)
                     ?? throw new InvalidOperationException("пустой ответ auth/login");
        _tokens = tokens;
        SavedLogin = username;
        SavedPassword = password;
        return tokens;
    }

    public async Task<bool> RefreshAsync(string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken)) return false;
        var resp = await _http.PostAsJsonAsync("auth/refresh", new { refresh_token = refreshToken });
        if (!resp.IsSuccessStatusCode) return false;
        var tokens = JsonSerializer.Deserialize<Tokens>(
            await resp.Content.ReadAsStringAsync(), AppJson.Default.Tokens);
        if (tokens is null) return false;
        _tokens = tokens;
        return true;
    }

    /// <summary>Токены живут ~6 ч: сначала пробуем refresh, при провале — полный логин.</summary>
    public async Task EnsureAuthAsync(string? refreshToken = null)
    {
        if (_tokens != null && await PingAsync()) return;
        if (await RefreshAsync(refreshToken) && await PingAsync()) return;
        if (SavedLogin is null || SavedPassword is null)
            throw new InvalidOperationException("нет учётных данных");
        await LoginAsync(SavedLogin, SavedPassword);
    }

    async Task<bool> PingAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, "settings/user-info");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens!.AccessToken);
            using var resp = await _http.SendAsync(req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ data

    async Task<string> GetStringAsync(string ep, string? query)
    {
        if (_tokens is null) throw new InvalidOperationException("не авторизован");
        var url = query is null ? ep : $"{ep}?{query}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.AccessToken);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"сервер журнала: HTTP {(int)resp.StatusCode} ({ep})", null, resp.StatusCode);
        return await resp.Content.ReadAsStringAsync();
    }

    /// <summary>
    /// Список читаем по одной записи: запись неожиданного вида (в журнале появился новый тип
    /// отметки) пропускается и попадает в лог, а не роняет всю синхронизацию.
    /// 22.12.2026 итоговая контрольная с null-полями именно так и ломала обновления.
    /// </summary>
    static List<T> ReadLenient<T>(string body, JsonTypeInfo<T> itemTypeInfo, string name) where T : class
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException($"{name}: ожидался массив, пришло {doc.RootElement.ValueKind}");

        var list = new List<T>();
        int index = 0, skipped = 0;
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            try
            {
                if (element.Deserialize(itemTypeInfo) is { } item) list.Add(item);
            }
            catch (JsonException ex)
            {
                skipped++;
                AppLog.Warn($"{name}[{index}] запись пропущена: {ex.Message}");
            }
            index++;
        }
        if (skipped > 0)
            AppLog.Warn($"{name}: пропущено записей {skipped} из {index}");
        // не затираем сохранённые данные пустотой, если не разобралась ни одна запись
        if (index > 0 && list.Count == 0)
            throw new JsonException($"{name}: не разобралась ни одна запись из {index}");
        return list;
    }

    public async Task<List<VisitDto>> GetVisitsAsync() =>
        ReadLenient(await GetStringAsync("progress/operations/student-visits", null),
            AppJson.Default.VisitDto, "student-visits");

    public async Task<List<HomeworkDto>> GetHomeworkAsync(int? status = null) =>
        ReadLenient(await GetStringAsync("homework/operations/list", status is null ? null : $"status={status}"),
            AppJson.Default.HomeworkDto, $"homework status={status}");

    public async Task<Dictionary<int, int>> GetCountersAsync() =>
        ReadLenient(await GetStringAsync("count/homework", null), AppJson.Default.CounterDto, "count/homework")
            .GroupBy(r => r.CounterType) // один тип — одна строка
            .ToDictionary(g => g.Key, g => g.Last().Counter);

    public async Task<List<ScheduleDto>> GetScheduleRangeAsync(DateTime start, DateTime end) =>
        ReadLenient(await GetStringAsync("schedule/operations/get-by-date-range",
                $"date_start={start:yyyy-MM-dd}&date_end={end:yyyy-MM-dd}"),
            AppJson.Default.ScheduleDto, "schedule");

    public async Task<UserInfo?> GetUserInfoAsync() =>
        JsonSerializer.Deserialize(await GetStringAsync("settings/user-info", null), AppJson.Default.UserInfo);

    public Tokens? CurrentTokens => _tokens;
}
