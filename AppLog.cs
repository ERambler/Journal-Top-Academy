namespace TopJournal;

/// <summary>
/// Журнал для диагностики: adb logcat -d -s TopJournal.
/// Каждая синхронизация пишет результат или причину сбоя — ошибки фона не «молчат».
/// </summary>
static class AppLog
{
    const string Tag = "TopJournal";

    public static void Info(string message) => Android.Util.Log.Info(Tag, message);
    public static void Warn(string message) => Android.Util.Log.Warn(Tag, message);
    public static void Error(string message, Exception ex) => Android.Util.Log.Error(Tag, $"{message}: {ex}");
}
