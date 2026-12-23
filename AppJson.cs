using System.Text.Json.Serialization;

namespace TopJournal;

/// <summary>
/// Источник JSON-сериализации без рефлексии (Source Generator).
/// Обязателен при PublishTrimmed: рефлексионный System.Text.Json вырезается линкером.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Tokens))]
[JsonSerializable(typeof(UserInfo))]
[JsonSerializable(typeof(List<VisitDto>))]
[JsonSerializable(typeof(List<HomeworkDto>))]
[JsonSerializable(typeof(List<CounterDto>))]
[JsonSerializable(typeof(List<ScheduleDto>))]
// отдельные записи — списки разбираются по одной для устойчивости к новым видам отметок (MystatApi.ReadLenient)
[JsonSerializable(typeof(VisitDto))]
[JsonSerializable(typeof(HomeworkDto))]
[JsonSerializable(typeof(CounterDto))]
[JsonSerializable(typeof(ScheduleDto))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(List<VacationPeriod>))]
[JsonSerializable(typeof(HashSet<string>))]
internal partial class AppJson : JsonSerializerContext;
