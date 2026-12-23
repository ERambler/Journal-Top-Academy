using Android.App;
using Android.App.Job;
using Android.Content;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace TopJournal;

/// <summary>
/// Периодическая синхронизация (каждые 30 мин): API → снимок → дифф → уведомления → виджет.
/// JobScheduler с SetPersisted(true) переживает перезагрузку (нужен RECEIVE_BOOT_COMPLETED — есть).
/// </summary>
[Service(Exported = true, Permission = "android.permission.BIND_JOB_SERVICE")]
public class SyncService : JobService
{
    const int JobId = 1;

    // виджет, фоновая задача и «Обновить» могут сойтись — синхронизируем по одной за раз
    // (иначе две гонки за один refresh-токен), а совсем свежий результат не пересобираем
    static readonly SemaphoreSlim SyncGate = new(1, 1);
    static DateTime _lastOk = DateTime.MinValue;

    public override bool OnStartJob(JobParameters? args)
    {
        Task.Run(async () =>
        {
            bool ok;
            try { ok = await SyncNowAsync(this, "фоновая задача"); }
            catch { ok = false; }
            JobFinished(args, !ok); // при неудаче попросим повторный прогон
        });
        return true; // работа идёт в фоне
    }

    public override bool OnStopJob(JobParameters? args) => true; // пересинхронизировать позже

    /// <summary>
    /// Полный цикл: авторизация → данные → дифф → уведомления → виджет.
    /// Результат пишется в лог (adb logcat -s TopJournal); при сбое причина запоминается
    /// для шапки и виджета (⚠) — тихо «застрять» на несколько дней обновление больше не может.
    /// </summary>
    public static async Task<bool> SyncNowAsync(Context ctx, string source = "вручную")
    {
        var (login, password) = Store.GetCreds(ctx);
        if (login is null) return false;

        var clock = Stopwatch.StartNew();
        await SyncGate.WaitAsync();
        try
        {
            if (DateTime.UtcNow - _lastOk < TimeSpan.FromMinutes(2)) // только что синхронизировали
            {
                AppLog.Info($"синхронизация пропущена ({source}): данные обновлены {(int)(DateTime.UtcNow - _lastOk).TotalSeconds} с назад");
                return true;
            }
            var api = new MystatApi(login, password);
            await api.EnsureAuthAsync(Store.GetRefreshToken(ctx));
            Store.SaveTokens(ctx, api.CurrentTokens!);

            var info = await api.GetUserInfoAsync();
            var visits = await api.GetVisitsAsync();
            var hw = new List<HomeworkDto>();
            // несданные (0 просрочено, 3 текущее, 2 на проверке) + проверенные (1) для диффа оценок
            foreach (var st in new[] { 0, 3, 2, 1 })
                hw.AddRange(await api.GetHomeworkAsync(st));
            var counters = await api.GetCountersAsync();
            var schedule = await api.GetScheduleRangeAsync(
                DateTime.Today.AddDays(-7), DateTime.Today.AddDays(21));

            var old = Store.LoadSnapshot(ctx);
            var snap = new Snapshot
            {
                FullName = info?.FullName ?? "",
                GroupName = info?.GroupName ?? "",
                Visits = visits,
                Homework = hw,
                Schedule = schedule,
                Counters = counters,
            };

            var events = Store.Diff(old, snap);
            Store.SaveSnapshot(ctx, snap);
            Store.SetSyncError(ctx, null);
            _lastOk = DateTime.UtcNow;

            Notifier.EnsureChannels(ctx);
            Notifier.ShowEvents(ctx, events);
            JournalWidget.RenderAll(ctx);
            AppLog.Info($"синхронизация ок ({source}): занятий {visits.Count}, ДЗ {hw.Count}, " +
                $"расписание {schedule.Count}, событий {events.Count}, {clock.ElapsedMilliseconds} мс");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"синхронизация не удалась ({source})", ex);
            Store.SetSyncError(ctx, $"{DateTime.Now:dd.MM HH:mm} · {Describe(ex)}");
            JournalWidget.RenderAll(ctx); // ⚠ у времени на виджете
            throw;
        }
        finally { SyncGate.Release(); }
    }

    /// <summary>Причина сбоя человеческим языком (для Toast, шапки и виджета).</summary>
    public static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            "сервер журнала не пускает — проверьте логин и пароль",
        HttpRequestException { StatusCode: { } code } => $"сервер журнала отвечает ошибкой {(int)code}",
        HttpRequestException => "нет связи с сервером журнала",
        TaskCanceledException => "сервер журнала не отвечает",
        JsonException => "журнал изменил формат данных — нужно обновление приложения",
        _ => ex.Message,
    };

    public static void Schedule(Context ctx)
    {
        var js = (JobScheduler)ctx.GetSystemService(Context.JobSchedulerService)!;
        // не плодим дубли: перепланируем под тем же id
        var builder = new JobInfo.Builder(JobId,
                new ComponentName(ctx, Java.Lang.Class.FromType(typeof(SyncService))))
            .SetPeriodic(30 * 60 * 1000L, 10 * 60 * 1000L) // 30 мин, окно 10 мин
            .SetPersisted(true)
            .SetRequiredNetworkType(NetworkType.Any);
        try { js.Schedule(builder.Build()); }
        catch (Exception) { /* не ронять приложение из-за планировщика */ }
    }
}
