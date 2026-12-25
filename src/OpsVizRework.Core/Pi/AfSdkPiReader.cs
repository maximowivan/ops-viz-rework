using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;

namespace OpsVizRework.Core.Pi;

/// <summary>
/// Чтение через AF SDK (OSIsoft.AFSDK.dll) — .NET-библиотека PI System.
/// Сборка .NET Framework; в .NET 8 подгружается из папки PIPC\AF\PublicAssemblies\4.0
/// (или GAC) с подгрузкой зависимостей из той же папки.
/// Путь перенесён из v2.2.1 без изменения стратегии: сначала AF SDK, при любой
/// проблеме загрузки/создания — мягкий откат на PI SDK COM (см. <see cref="PiAccess"/>).
/// </summary>
internal sealed class AfSdkPiReader : IPiPointReader
{
    private readonly object _server;
    private readonly Type _serverType;
    private readonly object _mode;
    private readonly MethodInfo? _findPoint;
    private readonly MethodInfo _recordedValue;
    private readonly PropertyInfo? _pointsProperty;

    public string ProviderName => "AF SDK";

    private AfSdkPiReader(object server, Type serverType, object mode,
        MethodInfo? findPoint, PropertyInfo? pointsProperty, MethodInfo recordedValue)
    {
        _server = server;
        _serverType = serverType;
        _mode = mode;
        _findPoint = findPoint;
        _pointsProperty = pointsProperty;
        _recordedValue = recordedValue;
    }

    static AfSdkPiReader()
    {
        // Если AF SDK и его зависимости лежат в PIPC\AF\PublicAssemblies\4.0 — подгружаем оттуда.
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is null) return null;
            try
            {
                foreach (var dir in SdkDirs.ToList())
                {
                    var candidate = Path.Combine(dir, name.Name + ".dll");
                    if (File.Exists(candidate))
                        return context.LoadFromAssemblyPath(candidate);
                }
            }
            catch
            {
                // пробуем GAC
            }

            // GAC .NET Framework (.NET 8 сам туда не ходит): GAC_MSIL / GAC_32 / GAC_64
            try
            {
                var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                foreach (var gacKind in new[] { "GAC_MSIL", "GAC_32", "GAC_64" })
                {
                    var root = Path.Combine(winDir, @"Microsoft.NET\assembly", gacKind, name.Name);
                    if (!Directory.Exists(root)) continue;
                    foreach (var versionDir in Directory.EnumerateDirectories(root))
                    {
                        var dll = Path.Combine(versionDir, name.Name + ".dll");
                        if (File.Exists(dll)) return context.LoadFromAssemblyPath(dll);
                    }
                }
            }
            catch
            {
                // не нашли — пусть скажет загрузчик
            }
            return null;
        };
    }

    private static readonly List<string> SdkDirs = new();

    public static AfSdkPiReader? TryCreate(string serverName, out string reason)
    {
        reason = "";
        try
        {
            var (assembly, loadError) = LoadAfSdk();
            if (assembly is null)
            {
                reason = loadError;
                return null;
            }

            var types = SafeTypes(assembly);
            Type? Find(string simpleName) => types.FirstOrDefault(t => t.Name == simpleName);
            var serversType = Find("PIServers") ?? throw new PiException("тип OSIsoft.AF.PI.PIServers не найден");
            var serverType = Find("PIServer") ?? throw new PiException("тип OSIsoft.AF.PI.PIServer не найден");
            var pointType = Find("PIPoint") ?? throw new PiException("тип OSIsoft.AF.PI.PIPoint не найден");
            var modeType = Find("AFRetrievalMode") ?? throw new PiException("тип AFRetrievalMode не найден");

            object? servers = null;
            var ctor = serversType.GetConstructor(Type.EmptyTypes);
            if (ctor is not null) servers = ctor.Invoke(null);
            if (servers is null)
            {
                var factory = serversType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetPIServers" && m.GetParameters().Length == 0);
                if (factory is not null) servers = factory.Invoke(null, null);
            }
            if (servers is null) throw new PiException("не удалось создать PIServers");

            object? server = null;
            try
            {
                var itemProp = serversType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(p => p.GetIndexParameters().Length == 1
                                         && p.GetIndexParameters()[0].ParameterType == typeof(string));
                if (itemProp is not null)
                    server = itemProp.GetValue(servers, new object[] { serverName });
                if (server is null)
                    server = serversType.InvokeMember("Item", BindingFlags.GetProperty, null, servers, new object[] { serverName });
            }
            catch
            {
                // пробуем конструктор PIServer(имя)
                try
                {
                    var serverCtor = serverType.GetConstructor(new[] { typeof(string) });
                    if (serverCtor is not null) server = serverCtor.Invoke(new object[] { serverName });
                }
                catch
                {
                    // разберём ниже
                }
            }
            if (server is null) throw new PiException("сервер PI не найден: " + serverName);

            try
            {
                var connect = serverType.GetMethod("Connect", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                connect?.Invoke(server, null);
            }
            catch
            {
                // соединение произойдёт по первому чтению; ошибку покажет чтение
            }

            MethodInfo? find = pointType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "FindPIPoint")
                .OrderBy(m => m.GetParameters().Length)
                .FirstOrDefault(m =>
                {
                    var ps = m.GetParameters();
                    return ps.Length == 2 && ps[0].ParameterType.IsInstanceOfType(server) && ps[1].ParameterType == typeof(string);
                });
            PropertyInfo? pointsProp = null;
            if (find is null)
                pointsProp = serverType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(p => p.Name == "PIPoints");

            var modeNames = Enum.GetNames(modeType);
            var modeName = modeNames.FirstOrDefault(n => n.Equals("AtOrBefore", StringComparison.OrdinalIgnoreCase))
                           ?? modeNames.FirstOrDefault(n => n.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                           ?? modeNames[0];
            var mode = Enum.Parse(modeType, modeName, ignoreCase: true);

            MethodInfo? recorded = pointType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "RecordedValue")
                .FirstOrDefault(m =>
                {
                    var ps = m.GetParameters();
                    return ps.Length == 3
                           && ps[1].ParameterType == modeType
                           && ps[2].ParameterType == typeof(string);
                });
            if (recorded is null)
            {
                recorded = pointType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => m.Name == "RecordedValue")
                    .FirstOrDefault(m =>
                    {
                        var ps = m.GetParameters();
                        return ps.Length == 2 && ps[1].ParameterType == modeType;
                    });
            }
            if (recorded is null) throw new PiException("PIPoint.RecordedValue не найден");

            return new AfSdkPiReader(server, serverType, mode, find, pointsProp, recorded);
        }
        catch (Exception ex)
        {
            reason = PiDiagnostics.Flatten(ex);
            return null;
        }
    }

    private static Type[] SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null).Select(t => t!).ToArray();
        }
    }

    private static (Assembly? Assembly, string Error) LoadAfSdk()
    {
        // уже загружена?
        var loaded = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == "OSIsoft.AFSDK");
        if (loaded is not null) return (loaded, "");

        try
        {
            var byName = Assembly.Load("OSIsoft.AFSDK");
            RememberDir(byName);
            return (byName, "");
        }
        catch
        {
            // по имени не вышло — ищем файл
        }

        var errors = new List<string>();
        foreach (var path in FindAssemblies())
        {
            try
            {
                RememberDirFromPath(path);
                var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
                return (asm, "");
            }
            catch (Exception ex)
            {
                errors.Add(Path.GetFileName(path) + ": " + PiDiagnostics.Flatten(ex));
            }
        }

        if (errors.Count == 0)
            return (null, "AfSdk (OSIsoft.AFSDK.dll) не найден в GAC и PIPC/OSIsoft");
        return (null, string.Join(" | ", errors.Distinct().Take(3)));
    }

    private static void RememberDir(Assembly asm)
    {
        try
        {
            if (!string.IsNullOrEmpty(asm.Location)) RememberDirFromPath(asm.Location);
        }
        catch
        {
            // не критично
        }
    }

    private static void RememberDirFromPath(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(dir)) return;
            lock (SdkDirs)
                if (!SdkDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    SdkDirs.Add(dir);
        }
        catch
        {
            // не критично
        }
    }

    private static List<string> FindAssemblies()
    {
        var result = new List<string>();
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var roots = new[]
        {
            Path.Combine(pf, "OSIsoft"), Path.Combine(pf, "PIPC"),
            Path.Combine(pf86, "OSIsoft"), Path.Combine(pf86, "PIPC"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\assembly\GAC_MSIL\OSIsoft.AFSDK")
        };
        foreach (var root in roots)
        {
            if (result.Count >= 3) break;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root, 0));
            while (queue.Count > 0 && result.Count < 3)
            {
                var (dir, depth) = queue.Dequeue();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "OSIsoft.AFSDK.dll"))
                    {
                        result.Add(file);
                        if (result.Count >= 3) break;
                    }
                    if (depth >= 5) continue;
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                        queue.Enqueue((sub, depth + 1));
                }
                catch
                {
                    // недоступные папки пропускаем
                }
            }
        }

        // GAC: файл лежит глубже (GAC_MSIL\OSIsoft.AFSDK\<version>__<token>\OSIsoft.AFSDK.dll)
        foreach (var candidate in FindInGac())
            if (!result.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                result.Add(candidate);
        return result;
    }

    private static IEnumerable<string> FindInGac()
    {
        var gacRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Microsoft.NET\assembly\GAC_MSIL\OSIsoft.AFSDK");
        if (!Directory.Exists(gacRoot)) yield break;
        foreach (var versionDir in Directory.EnumerateDirectories(gacRoot))
        {
            var dll = Path.Combine(versionDir, "OSIsoft.AFSDK.dll");
            if (File.Exists(dll)) yield return dll;
        }
    }

    private object? FindPoint(string tag)
    {
        if (_findPoint is not null)
            return _findPoint.Invoke(null, new object[] { _server, tag });
        var points = _pointsProperty?.GetValue(_server);
        if (points is null) return null;
        return points.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, points, new object[] { tag });
    }

    /// <summary>
    /// Значение и фактическое время архивной записи. AFValue.Timestamp читается
    /// рефлексией; если свойства нет или оно null — ArchiveTime = null
    /// (время запроса не подставляется). Исключения читателя наружу не выходят.
    /// </summary>
    public PiReading ReadAt(string tag, DateTime moment)
    {
        var requestedTag = (tag ?? "").Trim();
        if (requestedTag.Length == 0)
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = "тег не задан" };

        try
        {
            var (value, archiveTime) = ReadCore(requestedTag, moment);
            return new PiReading
            {
                Tag = requestedTag,
                RequestedAt = moment,
                Value = value,
                ArchiveTime = archiveTime
            };
        }
        catch (PiException ex)
        {
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new PiReading { Tag = requestedTag, RequestedAt = moment, Error = "AF SDK: " + PiDiagnostics.Flatten(ex) };
        }
    }

    // ------------------------------------------------------------------ архивный диапазон

    /// <summary>
    /// Прочитать ВСЕ архивные записи тега за [from, to] через AF SDK (reflection):
    /// у PIPoint (и его свойства Data, если есть) ищется метод RecordedValues; перебираются
    /// осмысленные сигнатуры: (from,to,boundary), (from,to), (from,to,boundary,filter=null/"")
    /// и — если у метода есть maxCount — maxCount=0 (в AF SDK 0 означает без ограничения);
    /// boundary берётся из enum-типа параметра (Outside, Inside, затем остальные значения) либо
    /// 1/0 для int/object. Если подходящего метода/сигнатуры нет или вызов не удался —
    /// PiSeries.Error с причинами (не «пустой успех»). Результат перечисляется как
    /// IEnumerable/Count+Item, значения читаются как в ReadCore (Value/Timestamp),
    /// сортируются, дедуплицируются и фильтруются по [from, to]. Исключений не бросает.
    /// </summary>
    public PiSeries ReadRange(string tag, DateTime from, DateTime to)
    {
        var requestedTag = (tag ?? "").Trim();
        if (requestedTag.Length == 0)
            return new PiSeries { Tag = requestedTag, Error = "тег не задан" };

        try
        {
            var point = FindPoint(requestedTag) ?? throw new PiException("тег не найден: " + requestedTag);
            var (collection, signature) = InvokeRecordedValues(point, from, to);
            if (!PiArchiveRange.TryEnumerate(collection, out var items, out var enumerateError))
                throw new PiException($"RecordedValues ({signature}): {enumerateError}");

            var points = PiArchiveRange.ToPoints(
                items, from, to, out var missingTime, out var inRangeWithTime, out var missingValue, out var failed);
            if (points.Count == 0)
            {
                var emptyError = PiArchiveRange.BuildEmptyError(
                    items.Count, missingTime, inRangeWithTime, missingValue, failed);
                if (emptyError is not null)
                    return new PiSeries { Tag = requestedTag, Error = "AF SDK: " + emptyError };
            }
            var series = new PiSeries { Tag = requestedTag };
            series.Points.AddRange(points);
            return series;
        }
        catch (PiException ex)
        {
            return new PiSeries { Tag = requestedTag, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new PiSeries { Tag = requestedTag, Error = "AF SDK: " + PiDiagnostics.Flatten(ex) };
        }
    }

    private readonly record struct AfInvocationPlan(string Label, object?[] Args);

    private static (object Result, string Signature) InvokeRecordedValues(object point, DateTime from, DateTime to)
    {
        var receivers = new List<object> { point };
        try
        {
            var data = point.GetType().GetProperty("Data", BindingFlags.Public | BindingFlags.Instance)?.GetValue(point);
            if (data is not null && !ReferenceEquals(data, point)) receivers.Add(data);
        }
        catch
        {
            // у PIPoint может не быть Data — ищем метод только на самой точке
        }

        var errors = new List<string>();
        foreach (var receiver in receivers)
        {
            var methods = receiver.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "RecordedValues" && !m.IsGenericMethodDefinition)
                .OrderBy(m => m.GetParameters().Length)
                .ToList();
            foreach (var method in methods)
            {
                var plans = BuildAfInvocationPlans(method, from, to, out var skipReason);
                if (plans.Count == 0 && !string.IsNullOrEmpty(skipReason))
                    errors.Add($"{DescribeMethod(method)}: {skipReason}");

                foreach (var plan in plans)
                {
                    try
                    {
                        var result = method.Invoke(receiver, plan.Args);
                        if (result is not null) return (result, plan.Label);
                        errors.Add($"{plan.Label}: метод вернул null");
                    }
                    catch (TargetInvocationException ex)
                    {
                        var inner = ex.InnerException ?? ex;
                        errors.Add($"{plan.Label}: {inner.GetType().Name}: {inner.Message}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{plan.Label}: {PiDiagnostics.Flatten(ex)}");
                    }
                }
            }
        }

        if (errors.Count == 0)
            errors.Add("метод RecordedValues не найден у типа " + point.GetType().FullName);
        throw new PiException("AF SDK RecordedValues не вызвался: " + PiArchiveRange.Summarize(errors));
    }

    private static List<AfInvocationPlan> BuildAfInvocationPlans(
        MethodInfo method, DateTime from, DateTime to, out string skipReason)
    {
        skipReason = "";
        var plans = new List<AfInvocationPlan>();
        var ps = method.GetParameters();
        if (ps.Length < 2)
        {
            skipReason = "меньше двух параметров";
            return plans;
        }
        if (!AcceptsDateTime(ps[0].ParameterType) || !AcceptsDateTime(ps[1].ParameterType))
        {
            skipReason = "первые два параметра не DateTime";
            return plans;
        }

        if (ps.Length == 2)
        {
            plans.Add(new AfInvocationPlan("RecordedValues(from,to)", new object?[] { from, to }));
            return plans;
        }

        // Третий параметр — boundary (enum/int/object). Если это счётчик/фильтр, сигнатура
        // не подходит: передавать туда boundary опасно (можно ограничить выборку и прочитать не всё).
        var boundaryParam = ps[2];
        var boundaryValues = BoundaryCandidatesFor(boundaryParam);
        if (boundaryValues.Count == 0)
        {
            skipReason = $"третий параметр «{boundaryParam.Name}» ({boundaryParam.ParameterType.Name}) не похож на boundary";
            return plans;
        }

        // Варианты значений для хвоста начиная с 4-го параметра (индекс 3).
        var tailVariants = new List<(string Label, object?[] Values)> { ("", Array.Empty<object?>()) };
        for (var index = 3; index < ps.Length; index++)
        {
            var p = ps[index];
            var values = new List<(string Label, object? Value)>();
            if (p.ParameterType == typeof(string) || p.ParameterType == typeof(object))
            {
                values.Add(("null", null));
                values.Add(("пустая строка", ""));
            }
            else if (p.ParameterType == typeof(int))
            {
                // AF SDK: maxCount; 0 — без ограничения (вернуть все записи).
                values.Add(("maxCount=0", 0));
            }
            else if (p.HasDefaultValue)
            {
                values.Add(("по умолчанию", p.DefaultValue));
            }
            else if (!p.ParameterType.IsValueType)
            {
                values.Add(("null", null));
            }
            else
            {
                skipReason = $"параметр «{p.Name}» ({p.ParameterType.Name}) не поддержан";
                return plans;
            }

            var next = new List<(string Label, object?[] Values)>();
            foreach (var prefix in tailVariants)
            {
                foreach (var v in values)
                {
                    var expanded = new object?[prefix.Values.Length + 1];
                    Array.Copy(prefix.Values, expanded, prefix.Values.Length);
                    expanded[^1] = v.Value;
                    var label = prefix.Label.Length == 0 ? v.Label : prefix.Label + ", " + v.Label;
                    next.Add((label, expanded));
                }
            }
            tailVariants = next;
        }

        foreach (var (boundaryLabel, boundaryValue) in boundaryValues)
        {
            foreach (var (tailLabel, tailValues) in tailVariants)
            {
                var args = new object?[3 + tailValues.Length];
                args[0] = from;
                args[1] = to;
                args[2] = boundaryValue;
                Array.Copy(tailValues, 0, args, 3, tailValues.Length);
                var label = $"RecordedValues(from,to,{boundaryLabel}{(tailLabel.Length > 0 ? ", " + tailLabel : "")})";
                plans.Add(new AfInvocationPlan(label, args));
            }
        }
        return plans;
    }

    private static bool AcceptsDateTime(Type type) =>
        type == typeof(DateTime) || type == typeof(DateTime?) || type == typeof(object);

    private static List<(string Label, object Value)> BoundaryCandidatesFor(ParameterInfo p)
    {
        var result = new List<(string Label, object Value)>();
        var type = p.ParameterType;
        var name = p.Name ?? "";

        if (type.IsEnum)
        {
            var names = Enum.GetNames(type);
            void Add(string n)
            {
                var value = Enum.Parse(type, n);
                if (!result.Any(x => Equals(x.Value, value))) result.Add((n, value));
            }
            foreach (var needle in new[] { "outside", "inside" })
                foreach (var n in names.Where(n => n.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                    Add(n);
            foreach (var n in names) Add(n);
            return result;
        }

        if (type == typeof(int) || type == typeof(object))
        {
            if (name.Contains("filter", StringComparison.OrdinalIgnoreCase)
                || name.Contains("max", StringComparison.OrdinalIgnoreCase)
                || name.Contains("count", StringComparison.OrdinalIgnoreCase)
                || name.Contains("mode", StringComparison.OrdinalIgnoreCase))
                return result;
            // Без явного намёка в имени не рискуем передавать boundary в int/object-параметр.
            if (!name.Contains("boundary", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("type", StringComparison.OrdinalIgnoreCase))
                return result;
            foreach (var (label, value) in new[] { ("Outside=1", 1), ("Inside=0", 0), ("2", 2), ("3", 3) })
                result.Add((label, value));
            return result;
        }

        return result;
    }

    private static string DescribeMethod(MethodInfo method)
    {
        var ps = method.GetParameters();
        return $"{method.Name}({string.Join(", ", ps.Select(p => p.ParameterType.Name + " " + p.Name))})";
    }

    private (double? Value, DateTime? ArchiveTime) ReadCore(string tag, DateTime moment)
    {
        try
        {
            var point = FindPoint(tag) ?? throw new PiException("тег не найден: " + tag);
            var args = _recordedValue.GetParameters().Length == 3
                ? new object?[] { moment, _mode, null }
                : new object?[] { moment, _mode };
            var afValue = _recordedValue.Invoke(point, args);
            if (afValue is null) return (null, null);

            object? raw;
            try
            {
                raw = afValue.GetType().GetProperty("Value")?.GetValue(afValue);
            }
            catch (Exception ex)
            {
                throw new PiException("AF SDK: " + PiDiagnostics.Flatten(ex.GetBaseException()), ex);
            }
            var value = raw is null or DBNull ? (double?)null : Convert.ToDouble(raw, CultureInfo.InvariantCulture);

            // Время архива — необязательная часть: любая проблема с ним даёт null, а не ошибку тега.
            DateTime? archiveTime = null;
            try
            {
                var timestamp = afValue.GetType().GetProperty("Timestamp")?.GetValue(afValue);
                archiveTime = PiDiagnostics.ToArchiveTime(timestamp);
            }
            catch
            {
                archiveTime = null;
            }

            return (value, archiveTime);
        }
        catch (Exception ex) when (ex is not PiException)
        {
            throw new PiException("AF SDK: " + PiDiagnostics.Flatten(ex.GetBaseException()), ex);
        }
    }

    public void Dispose()
    {
        try
        {
            var disconnect = _serverType.GetMethod("Disconnect", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            disconnect?.Invoke(_server, null);
        }
        catch
        {
            // не критично
        }
    }
}
