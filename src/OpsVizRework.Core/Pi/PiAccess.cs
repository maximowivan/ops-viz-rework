using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace OpsVizRework.Core.Pi;

/// <summary>Ошибка чтения значения из PI (тег не найден, сервер недоступен и т.п.).</summary>
public sealed class PiException : Exception
{
    public PiException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Выбор способа доступа к PI: сначала AF SDK (64-бит, .NET), потом PI SDK COM
/// (работает и в 64-битном процессе, если PI SDK зарегистрирован как 64-битный COM;
/// иначе нужна x86-сборка приложения). Порядок выбора и формат лога сохранены из v2.2.1:
/// на рабочем ПК AF SDK 4.0 в .NET 8 не поднимается, и рабочим оказывается путь COM.
/// </summary>
public static class PiAccess
{
    /// <summary>
    /// Создать читатель PI: AF SDK, при неудаче — PI SDK COM.
    /// При успехе <paramref name="log"/> = "AF SDK" или "PI SDK COM";
    /// при неудаче — человекочитаемые причины по каждому пути.
    /// </summary>
    public static IPiPointReader? TryCreate(string serverName, out string log)
    {
        var notes = new List<string>();

        var af = AfSdkPiReader.TryCreate(serverName, out var afReason);
        if (af is not null)
        {
            log = "AF SDK";
            return af;
        }
        notes.Add("AF SDK: " + afReason);

        var com = PiSdkComPiReader.TryCreate(serverName, out var comReason);
        if (com is not null)
        {
            log = "PI SDK COM";
            return com;
        }
        notes.Add("PI SDK COM: " + comReason);

        log = string.Join("; ", notes);
        return null;
    }

    /// <summary>Описание доступности провайдеров PI (для диагностики): AF SDK и PI SDK COM.</summary>
    public static string Probe(string serverName)
    {
        var sb = new StringBuilder();
        var af = AfSdkPiReader.TryCreate(serverName, out var afReason);
        if (af is not null)
        {
            sb.AppendLine("  AF SDK: доступен");
            try { af.Dispose(); } catch { /* не критично */ }
        }
        else
        {
            sb.AppendLine("  AF SDK: недоступен — " + afReason);
        }

        var com = PiSdkComPiReader.TryCreate(serverName, out var comReason);
        if (com is not null)
        {
            sb.AppendLine("  PI SDK COM: доступен");
            try { com.Dispose(); } catch { /* не критично */ }
        }
        else
        {
            sb.AppendLine("  PI SDK COM: недоступен — " + comReason);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Проверка чтения одного тега по очереди каждым провайдером с подробностями ошибок
    /// (для <c>--pitest</c>). Возвращает готовый текстовый отчёт в формате v2.2.1,
    /// дополненный фактическим временем архивной записи. Не бросает исключений.
    /// </summary>
    public static string TestRead(string serverName, string tag, DateTime moment)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Сервер PI: {serverName}");
        sb.AppendLine($"Тег: {tag}");
        sb.AppendLine($"Момент времени: {moment:dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine();

        AppendProviderTest(sb, "AF SDK", tag, moment,
            () => AfSdkPiReader.TryCreate(serverName, out var reason) is { } reader ? (reader, reason) : (null, reason));

        sb.AppendLine();
        AppendProviderTest(sb, "PI SDK COM", tag, moment,
            () => PiSdkComPiReader.TryCreate(serverName, out var reason) is { } reader ? (reader, reason) : (null, reason));

        return sb.ToString();
    }

    private static void AppendProviderTest(
        StringBuilder sb,
        string title,
        string tag,
        DateTime moment,
        Func<(IPiPointReader? Reader, string Reason)> create)
    {
        sb.AppendLine(title + ":");
        try
        {
            var (reader, reason) = create();
            if (reader is null)
            {
                sb.AppendLine("  недоступен: " + reason);
                return;
            }
            try
            {
                var reading = reader.ReadAt(tag, moment);
                sb.AppendLine("  " + FormatReading(reading));
            }
            catch (Exception ex)
            {
                // ReadAt не должен бросать, но отчёт --pitest обязан пережить и это.
                sb.AppendLine("  ошибка чтения: " + PiDiagnostics.Flatten(ex));
            }
            finally
            {
                try { reader.Dispose(); } catch { /* не критично */ }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("  ошибка: " + PiDiagnostics.Flatten(ex));
        }
    }

    private static string FormatReading(PiReading reading)
    {
        if (!reading.Ok)
            return "ошибка чтения: " + reading.Error;

        var archive = reading.ArchiveTime.HasValue
            ? $"время архива: {reading.ArchiveTime.Value:dd.MM.yyyy HH:mm:ss}"
            : "время архива: не возвращено";

        if (!reading.Value.HasValue)
            return $"значение отсутствует ({archive})";

        return $"OK: {reading.Value.Value.ToString("0.###", CultureInfo.InvariantCulture)} ({archive})";
    }
}

/// <summary>
/// Реальный провайдер PI для <see cref="PiReadingService"/>: AF SDK → PI SDK COM
/// (<see cref="PiAccess.TryCreate"/>). Имя провайдера — "PI".
/// </summary>
public sealed class RealPiProvider : IPiReaderProvider
{
    public RealPiProvider(string serverName = "")
    {
        ServerName = serverName ?? string.Empty;
    }

    public string ServerName { get; }

    public string Name => "PI";

    public IPiPointReader? TryCreate(out string log) => PiAccess.TryCreate(ServerName, out log);
}

/// <summary>
/// Общие вспомогательные функции для AF SDK и PI SDK COM читателей:
/// разворачивание исключений, извлечение значения и времени архивной записи
/// из объекта PIValue/AFValue. Публичные, чтобы проверяться юнит-тестами без живого PI.
/// </summary>
public static class PiDiagnostics
{
    /// <summary>
    /// Прочитать числовое свойство <c>Value</c> возвращённого PIValue тем же способом,
    /// что и в проверенном legacy-пути: <c>value.GetType().InvokeMember("Value", GetProperty, ...)</c>.
    /// null/DBNull → null (значения нет); иначе Convert.ToDouble с инвариантной культурой.
    /// </summary>
    public static double? ReadNumericValue(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var raw = value.GetType().InvokeMember("Value", System.Reflection.BindingFlags.GetProperty, null, value, null);
        return raw is null or DBNull ? (double?)null : Convert.ToDouble(raw, CultureInfo.InvariantCulture);
    }

    /// <summary>Развернуть цепочку InnerException в одну строку (формат v2.2.1).</summary>
    public static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
            parts.Add($"{e.GetType().Name}: {e.Message}");
        return string.Join(" -> ", parts);
    }

    /// <summary>
    /// Прочитать время архивной записи из COM-объекта PIValue: сначала свойство
    /// <c>TimeStamp</c> (основное в PI SDK), затем <c>Timestamp</c>. Отсутствие,
    /// null или неожиданный тип свойства не считаются ошибкой чтения значения —
    /// в этом случае время архива неизвестно (null).
    /// Вызов через <see cref="Type.InvokeMember(string, System.Reflection.BindingFlags, System.Reflection.Binder?, object, object?)"/>
    /// с GetProperty — тот же proven-подход, что и для свойства Value.
    /// </summary>
    public static DateTime? ReadArchiveTime(object comObject, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            object? raw = null;
            var read = false;
            try
            {
                raw = comObject.GetType().InvokeMember(name, System.Reflection.BindingFlags.GetProperty, null, comObject, null);
                read = true;
            }
            catch
            {
                // первый вариант мог не сработать для конкретной реализации IDispatch
            }

            if (!read)
            {
                try
                {
                    raw = comObject.GetType().InvokeMember(
                        name,
                        System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                        null, comObject, null);
                    read = true;
                }
                catch
                {
                    read = false;
                }
            }

            if (!read) continue;
            var parsed = ToArchiveTime(raw) ?? TryReadPiTime(raw);
            if (parsed.HasValue) return parsed;
        }
        return null;
    }

    /// <summary>
    /// PI SDK: <c>PIValue.TimeStamp</c> — не DateTime, а COM-объект <c>PITime</c> со свойствами
    /// <c>LocalDate</c> (DateTime) и <c>UTCSeconds</c> (секунды Unix). Читаем LocalDate через
    /// IDispatch property get (тот же путь, что проверенный <c>PIValue.Value</c>); если не вышло —
    /// UTCSeconds напрямую через vtable <c>_PITime</c> (слот 0), затем через IDispatch.
    /// Обычный .NET-объект с такими свойствами тоже подходит (для тестов).
    /// </summary>
    public static DateTime? TryReadPiTime(object? raw)
    {
        if (raw is null) return null;

        try
        {
            var local = raw.GetType().InvokeMember("LocalDate", BindingFlags.GetProperty, null, raw, null);
            var parsed = ToArchiveTime(local);
            if (parsed.HasValue) return parsed;
        }
        catch
        {
            // LocalDate недоступен — пробуем UTCSeconds
        }

        try
        {
            var seconds = raw.GetType().InvokeMember("UTCSeconds", BindingFlags.GetProperty, null, raw, null);
            var parsed = FromUnixSeconds(seconds);
            if (parsed.HasValue) return parsed;
        }
        catch
        {
            // UTCSeconds недоступен — пробуем UTCFileTime
        }

        try
        {
            var fileTime = raw.GetType().InvokeMember("UTCFileTime", BindingFlags.GetProperty, null, raw, null);
            if (fileTime is not null)
            {
                var ticks = Convert.ToInt64(fileTime, CultureInfo.InvariantCulture);
                if (ticks > 0)
                {
                    try { return DateTime.FromFileTimeUtc(ticks).ToLocalTime(); }
                    catch { /* некорректное значение */ }
                }
            }
        }
        catch
        {
            // UTCFileTime недоступен — пробуем vtable
        }

        try
        {
            if (raw is IPITimeVtable pitime && pitime.GetUtcSeconds(out var seconds) >= 0)
                return FromUnixSeconds(seconds);
        }
        catch
        {
            // vtable не сработал
        }
        return null;
    }

    private static DateTime? FromUnixSeconds(object? raw)
    {
        if (raw is null) return null;
        double seconds;
        try { seconds = Convert.ToDouble(raw, CultureInfo.InvariantCulture); }
        catch { return null; }
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return null;
        try
        {
            var whole = Math.Floor(seconds);
            var utc = DateTimeOffset.FromUnixTimeSeconds((long)whole).UtcDateTime.AddSeconds(seconds - whole);
            return utc.ToLocalTime();
        }
        catch
        {
            return null;
        }
    }

    // _PITime (IID из Interop.PITimeServer): 0 get_UTCSeconds, 1 set_UTCSeconds, 2 get_LocalDate, ...
    // Объявлен только слот 0 — чтение UTCSeconds напрямую, если IDispatch не сработал.
    [ComImport, Guid("626F6911-CA37-11D3-BDC2-00C04F779EB2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPITimeVtable
    {
        [PreserveSig] int GetUtcSeconds(out double seconds);
    }

    /// <summary>
    /// Привести сырое значение свойства времени к DateTime. Поддерживаются
    /// DateTime (VT_DATE), DateTimeOffset, строка ISO/русского формата, OADate (double/decimal).
    /// «Пустые» значения (null, DBNull, DateTime.MinValue, OADate ≤ 0) и всё остальное
    /// дают null: время архива неизвестно, но значение тега не теряется.
    /// </summary>
    public static DateTime? ToArchiveTime(object? raw)
    {
        switch (raw)
        {
            case null:
            case DBNull:
                return null;
            case DateTime dt:
                return dt == DateTime.MinValue ? null : dt;
            case DateTimeOffset dto:
                var local = dto.DateTime;
                return local == DateTime.MinValue ? null : local;
            case double d:
                if (double.IsNaN(d) || double.IsInfinity(d) || d <= 0) return null;
                try { return DateTime.FromOADate(d); } catch { return null; }
            case decimal m:
                return ToArchiveTime((double)m);
            case string s:
                if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var invariant))
                    return invariant == DateTime.MinValue ? null : invariant;
                if (DateTime.TryParse(s, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out var ru))
                    return ru == DateTime.MinValue ? null : ru;
                return null;
            default:
                return null;
        }
    }
}

/// <summary>
/// Запасное чтение архива пошаговым обходом <c>ArcValue</c> (без <c>RecordedValues</c>):
/// от конца диапазона назад, пока время архивной записи не уйдёт раньше начала. Работает
/// там, где <c>RecordedValues</c> недоступен (E_NOTIMPL и т.п.), но <c>ArcValue</c> читается —
/// то есть на проверенном рабочем пути PI SDK COM. Нужно время архивной записи (<c>PITime</c>),
/// иначе шаг назад невозможен. Алгоритм вынесен отдельно, чтобы тестироваться без COM.
/// </summary>
internal static class PiArcValueWalk
{
    /// <summary>
    /// Практический потолок на один тег для запасного обхода (защита от бесконечного цикла).
    /// 5000 было мало: плотные теги (масса резервуара) дают >5000 записей за 14 часов.
    /// </summary>
    public const int DefaultMaxRecords = 200_000;

    /// <summary>
    /// Собрать точки архива за [from, to]. <paramref name="read"/> вызывается с моментом
    /// (не позже которого нужна запись) и возвращает значение и время архивной записи.
    /// Возвращает точки по возрастанию времени без дублей; причина неудачи — в error.
    /// </summary>
    public static List<PiPoint> Collect(
        DateTime from,
        DateTime to,
        Func<DateTime, (double? Value, DateTime? ArchiveTime)> read,
        out string error,
        int maxRecords = DefaultMaxRecords)
    {
        error = "";
        var points = new List<PiPoint>();
        var seen = new HashSet<DateTime>();
        var cursor = to;
        DateTime? lastAccepted = null;
        var recordsInRange = 0;
        var missingValue = 0;
        var iterations = 0;
        var noTimeStreak = 0;
        var maxIterations = Math.Max(64, maxRecords * 4);

        while (cursor >= from && points.Count < maxRecords)
        {
            if (++iterations > maxIterations)
            {
                error = "слишком много шагов обхода ArcValue";
                break;
            }

            double? value;
            DateTime? time;
            try
            {
                (value, time) = read(cursor);
            }
            catch (Exception ex)
            {
                error = $"ArcValue({cursor:dd.MM.yyyy HH:mm:ss}): {ex.Message}";
                break;
            }

            if (!time.HasValue)
            {
                // ArcValue вернул «нет записи» (значения и времени нет) — раньше from записей нет.
                if (!value.HasValue) break;
                // Значение есть, а время не прочиталось. Это может быть служебная/текущая запись
                // без отметки времени. Немного отступаем назад: если дальше пойдут нормальные
                // архивные записи — продолжаем; если уже собрали точки и дальше только такие
                // записи — считаем, что дошли до начала архива, и завершаем без ошибки.
                var limit = points.Count > 0 ? 30 : 60;
                if (noTimeStreak < limit)
                {
                    noTimeStreak++;
                    cursor = cursor.AddSeconds(-1);
                    continue;
                }
                if (points.Count > 0) break;
                error = "ArcValue не вернул время архивной записи (PIValue.TimeStamp)";
                break;
            }
            noTimeStreak = 0;

            var t = time.Value;
            if (t > to)
            {
                // Запись позже конца диапазона (округление/часы) — сдвигаемся на секунду назад.
                cursor = cursor.AddSeconds(-1);
                continue;
            }
            if (t < from) break;

            if (lastAccepted.HasValue && t >= lastAccepted.Value)
            {
                // Время не продвинулось (та же запись) — шагаем на секунду назад от неё.
                var next = t.AddSeconds(-1);
                if (next >= cursor)
                {
                    error = "не удалось продвинуться назад по архиву";
                    break;
                }
                cursor = next;
                continue;
            }

            lastAccepted = t;
            recordsInRange++;
            if (value.HasValue)
            {
                if (seen.Add(t)) points.Add(new PiPoint(t, t, value.Value));
            }
            else
            {
                missingValue++;
            }

            // Следующая запись — строго раньше t.
            cursor = t.AddMilliseconds(-1);
        }

        if (error.Length == 0 && points.Count >= maxRecords)
        {
            var oldest = points.Count > 0 ? points[^1].RequestedAt : (DateTime?)null;
            error = $"слишком много записей (>{maxRecords}) для запасного обхода через ArcValue" +
                    (oldest.HasValue ? $"; собрано {points.Count}, самая старая {oldest.Value:dd.MM.yyyy HH:mm:ss}" : "");
        }
        if (error.Length == 0 && points.Count == 0 && recordsInRange > 0)
            error = $"ArcValue прочитал {recordsInRange} записей, но ни одна не дала числового значения (без значения: {missingValue})";

        points.Reverse();
        return points;
    }
}

/// <summary>
/// Общие вспомогательные функции архивного чтения диапазона для AF SDK и PI SDK COM:
/// перечисление возвращённой коллекции (PIValues/AFValues) и превращение её элементов
/// в <see cref="PiPoint"/>: только записи с временем и числовым значением, сортировка по
/// времени, удаление дублей, фильтр [from, to] включительно.
/// </summary>
internal static class PiArchiveRange
{
    /// <summary>
    /// Перечислить коллекцию записей: необобщённый IEnumerable, IEnumerable&lt;T&gt;,
    /// либо Count + Item(i) через reflection (сначала 1-based, затем 0-based).
    /// Null-элементы пропускаются. Не бросает исключений: причина в error.
    /// </summary>
    public static bool TryEnumerate(object? collection, out List<object> items, out string error)
    {
        items = new List<object>();
        error = "";
        if (collection is null) { error = "коллекция не получена (null)"; return false; }
        if (collection is string) { error = "ожидалась коллекция записей, получена строка"; return false; }

        if (collection is System.Collections.IEnumerable enumerable)
        {
            try
            {
                foreach (var item in enumerable)
                    if (item is not null) items.Add(item);
                return true;
            }
            catch (Exception ex)
            {
                error = "ошибка перечисления: " + PiDiagnostics.Flatten(ex);
                items.Clear();
            }
        }

        // IEnumerable<T>, не реализующий необобщённый IEnumerable.
        var genericEnumerable = collection.GetType().GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (genericEnumerable is not null)
        {
            System.Collections.IEnumerator? nonGeneric = null;
            try
            {
                var enumerator = genericEnumerable.GetMethod("GetEnumerator")?.Invoke(collection, null);
                nonGeneric = enumerator as System.Collections.IEnumerator;
                if (nonGeneric is not null)
                {
                    while (nonGeneric.MoveNext())
                        if (nonGeneric.Current is { } current) items.Add(current);
                    return true;
                }
                if (enumerator is not null)
                {
                    var moveNext = enumerator.GetType().GetMethod("MoveNext", Type.EmptyTypes);
                    var currentProp = enumerator.GetType().GetProperty("Current");
                    if (moveNext is not null && currentProp is not null)
                    {
                        while (moveNext.Invoke(enumerator, null) is true)
                        {
                            var current = currentProp.GetValue(enumerator);
                            if (current is not null) items.Add(current);
                        }
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                error = "ошибка перечисления: " + PiDiagnostics.Flatten(ex);
                items.Clear();
            }
            finally
            {
                try { (nonGeneric as IDisposable)?.Dispose(); } catch { /* не критично */ }
            }
        }

        // Коллекции без IEnumerable: Count + Item(i); сначала 1-based, затем 0-based.
        if (TryReadCountReflection(collection, out var count) && count >= 0)
        {
            if (count == 0) return true;
            List<object>? fallback = null;
            for (var baseIndex = 1; baseIndex >= 0; baseIndex--)
            {
                var candidate = new List<object>();
                var ok = true;
                string? itemError = null;
                for (var i = 0; i < count; i++)
                {
                    if (!TryGetItemReflection(collection, baseIndex + i, out var item, out itemError))
                    {
                        ok = false;
                        break;
                    }
                    if (item is not null) candidate.Add(item);
                }
                if (!ok) { error = itemError ?? "не удалось прочитать элемент коллекции"; continue; }
                if (candidate.Count == count) { items = candidate; error = ""; return true; }
                fallback ??= candidate;
            }
            if (fallback is not null) { items = fallback; error = ""; return true; }
        }

        if (string.IsNullOrEmpty(error)) error = "не удалось перечислить элементы коллекции";
        return false;
    }

    private static bool TryReadCountReflection(object collection, out int count)
    {
        count = 0;
        var type = collection.GetType();
        var flagSets = new[]
        {
            System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            System.Reflection.BindingFlags.GetProperty,
            System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.InvokeMethod | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
        };
        foreach (var flags in flagSets)
        {
            try
            {
                var raw = type.InvokeMember("Count", flags, null, collection, null);
                if (raw is null or DBNull) continue;
                var value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                if (value >= 0) { count = value; return true; }
            }
            catch
            {
                // пробуем следующий вариант
            }
        }
        return false;
    }

    private static bool TryGetItemReflection(object collection, int index, out object? item, out string error)
    {
        item = null;
        error = "";
        var type = collection.GetType();
        var args = new object[] { index };
        var flagSets = new[]
        {
            System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            System.Reflection.BindingFlags.GetProperty,
            System.Reflection.BindingFlags.GetProperty | System.Reflection.BindingFlags.InvokeMethod | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            System.Reflection.BindingFlags.InvokeMethod | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
        };
        foreach (var flags in flagSets)
        {
            try
            {
                item = type.InvokeMember("Item", flags, null, collection, args);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Item({index}): {PiDiagnostics.Flatten(ex.GetBaseException())}";
            }
        }
        return false;
    }

    /// <summary>
    /// Собрать точки из перечисленных PIValue/AFValue: время архивной записи обязательно
    /// (TimeStamp, затем Timestamp), значение — через <see cref="PiDiagnostics.ReadNumericValue"/>;
    /// записи без времени/значения пропускаются со счётчиками. Результат отсортирован по
    /// времени, дубли по времени удалены (остаётся первая запись), диапазон [from, to] включительно.
    /// RequestedAt = Timestamp = фактическое время архивной записи.
    /// </summary>
    public static List<PiPoint> ToPoints(
        IReadOnlyList<object> items,
        DateTime from,
        DateTime to,
        out int missingTime,
        out int inRangeWithTime,
        out int missingValue,
        out int failed)
    {
        missingTime = 0;
        inRangeWithTime = 0;
        missingValue = 0;
        failed = 0;
        var raw = new List<PiPoint>(items.Count);
        foreach (var item in items)
        {
            DateTime? time;
            try { time = PiDiagnostics.ReadArchiveTime(item, "TimeStamp", "Timestamp"); }
            catch { time = null; }
            if (!time.HasValue) { missingTime++; continue; }
            var moment = time.Value;
            if (moment < from || moment > to) continue;
            inRangeWithTime++;

            double? value;
            try { value = PiDiagnostics.ReadNumericValue(item); }
            catch { failed++; continue; }
            if (!value.HasValue) { missingValue++; continue; }

            raw.Add(new PiPoint(moment, moment, value));
        }

        var result = new List<PiPoint>(raw.Count);
        var seen = new HashSet<DateTime>();
        foreach (var point in raw.OrderBy(p => p.RequestedAt)) // OrderBy стабилен
            if (seen.Add(point.RequestedAt)) result.Add(point);
        return result;
    }

    /// <summary>
    /// Текст ошибки для непустой коллекции, из которой не получилось ни одной точки.
    /// Null — если записи были, но все вне [from, to] (это не ошибка), либо коллекция пуста.
    /// </summary>
    public static string? BuildEmptyError(int itemCount, int missingTime, int inRangeWithTime, int missingValue, int failed)
    {
        if (itemCount == 0) return null;
        if (missingTime == itemCount)
            return $"не удалось прочитать время архивной записи (TimeStamp/Timestamp) ни у одной из {itemCount} записей";
        if (inRangeWithTime > 0)
            return $"в диапазон попали {inRangeWithTime} записей, но ни одна не дала числового значения "
                   + $"(без значения: {missingValue}, ошибок чтения значения: {failed}, без времени: {missingTime})";
        if (missingTime > 0)
            return $"не удалось прочитать время архивной записи у {missingTime} из {itemCount} записей "
                   + "(у остальных время вне диапазона)";
        return null;
    }

    /// <summary>Кратко склеить ошибки попыток вызова метода (уникальные, с ограничением длины).</summary>
    public static string Summarize(IReadOnlyList<string> errors, int max = 8)
    {
        if (errors.Count == 0) return "нет попыток";
        var distinct = errors.Distinct().ToList();
        var shown = string.Join(" | ", distinct.Take(max));
        return distinct.Count > max ? shown + $" | … ещё {distinct.Count - max}" : shown;
    }
}
