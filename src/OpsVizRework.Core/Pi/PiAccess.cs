using System.Globalization;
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
            var parsed = ToArchiveTime(raw);
            if (parsed.HasValue) return parsed;
        }
        return null;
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
