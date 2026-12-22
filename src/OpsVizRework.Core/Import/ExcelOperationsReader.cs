using System.Globalization;
using System.Text;
using ExcelDataReader;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Import;

/// <summary>
/// Чтение операций из Excel-выгрузки I-OMS (лист «Операции»).
/// Заголовки ищутся в первых строках листа (до 60 служебных строк над таблицей),
/// сравнение — по нормализованному тексту: регистр, ё/е, пробелы и пунктуация
/// не важны. Поддерживаются .xlsx, .xlsm и .xls (через ExcelDataReader).
/// Приборные массы: отрицательная = нет данных, ноль сохраняется; ручной ввод
/// применяется только если он &gt; 0. Эффективные массы вычисляет модель.
/// </summary>
public static class ExcelOperationsReader
{
    static ExcelOperationsReader()
    {
        // ExcelDataReader на .NET Core требует провайдер кодировок для старых .xls.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Максимум служебных строк над строкой заголовков.</summary>
    public const int MaxHeaderSearchRows = 60;

    private static readonly string[] Required =
    {
        "названиеисточника", "названиеприемника", "времяначала", "времяконца",
        "продуктпоисточнику", "продуктпоприемнику", "источник", "приемник"
    };

    private static readonly string[] Optional =
    {
        "uidоперации", "тегисточника", "тегприемника",
        "ручнойвводмассыист", "ручнойвводмассыпр",
        "ручнойвводмассыисточника", "ручнойвводмассыприемника",
        "массыпосменам"
    };

    private static readonly string[] ServiceMarkers =
    {
        "итого", "всего", "итог", "подытог", "total", "subtotal", "grandtotal"
    };

    /// <summary>
    /// Читает операции с листа <paramref name="sheetName"/> (по умолчанию «Операции»).
    /// Строки без названия источника или приёмника, пустые и служебные строки
    /// («Итого»/«Всего») пропускаются. RowNumber — 1-based номер только среди
    /// фактически отображённых операций (1..N без пропусков).
    /// </summary>
    public static List<Operation> Read(string path, string sheetName = "Операции")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = Path.GetFileName(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Файл не найден: {path}", path);

        var list = new List<Operation>();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        var wantedSheet = Normalize(sheetName);
        var sheetFound = false;
        do
        {
            if (Normalize(reader.Name) == wantedSheet)
            {
                sheetFound = true;
                break;
            }
        } while (reader.NextResult());

        if (!sheetFound)
            throw new InvalidDataException($"Не найден лист '{sheetName}' в файле {file}");

        Dictionary<string, int>? columns = null;
        var guard = 0;
        while (reader.Read())
        {
            if (columns is null)
            {
                columns = TryMapHeader(reader);
                if (columns is null)
                {
                    guard++;
                    if (guard > MaxHeaderSearchRows)
                        throw new InvalidDataException(
                            $"Не найдена строка заголовков на листе '{sheetName}' в файле {file}: " +
                            "ожидаются колонки «Название источника», «Название приемника», «Время начала», «Время конца», " +
                            "«Продукт по источнику», «Продукт по приёмнику», «Источник», «Приёмник».");
                }
                continue;
            }

            var operation = ReadRow(reader, columns);
            if (operation is not null)
            {
                list.Add(operation with { RowNumber = list.Count + 1 });
            }
        }

        return list;
    }

    /// <summary>Нормализация текста заголовка/имени листа: ё→е, только буквы и цифры, нижний регистр.</summary>
    public static string Normalize(string? value)
    {
        if (value is null) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var c = ch is 'ё' or 'Ё' ? 'е' : ch;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static Dictionary<string, int>? TryMapHeader(IExcelDataReader reader)
    {
        var map = new Dictionary<string, int>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var key = Normalize(AsString(reader.GetValue(i)));
            if (key.Length > 0) map.TryAdd(key, i);
        }

        foreach (var name in Required)
            if (!map.ContainsKey(name)) return null;

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Required) result[name] = map[name];
        foreach (var name in Optional)
            if (map.TryGetValue(name, out var index) && !result.ContainsKey(name)) result[name] = index;
        return result;
    }

    private static string? AsString(object? value)
    {
        return value switch
        {
            null => null,
            string s => s,
            DateTime dt => dt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    private static Operation? ReadRow(IExcelDataReader reader, Dictionary<string, int> columns)
    {
        var source = AsString(reader.GetValue(columns["названиеисточника"]));
        var receiver = AsString(reader.GetValue(columns["названиеприемника"]));
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(receiver)) return null;
        if (IsServiceName(source) || IsServiceName(receiver)) return null;

        var measuredSource = SanitizeMass(ToDouble(reader.GetValue(columns["источник"])));
        var measuredReceiver = SanitizeMass(ToDouble(reader.GetValue(columns["приемник"])));
        var manualSource = PositiveMass(GetOptionalDouble(reader, columns, "ручнойвводмассыист", "ручнойвводмассыисточника"));
        var manualReceiver = PositiveMass(GetOptionalDouble(reader, columns, "ручнойвводмассыпр", "ручнойвводмассыприемника"));

        return new Operation
        {
            SourceName = source.Trim(),
            ReceiverName = receiver.Trim(),
            Start = ToDate(reader.GetValue(columns["времяначала"])) ?? DateTime.MinValue,
            End = ToDate(reader.GetValue(columns["времяконца"])),
            SourceProduct = Clean(AsString(reader.GetValue(columns["продуктпоисточнику"]))),
            ReceiverProduct = Clean(AsString(reader.GetValue(columns["продуктпоприемнику"]))),
            SourceMeasuredMass = measuredSource,
            ReceiverMeasuredMass = measuredReceiver,
            ManualSourceMass = manualSource,
            ManualReceiverMass = manualReceiver,
            Uid = Clean(GetOptionalString(reader, columns, "uidоперации")),
            SourceTag = Clean(GetOptionalString(reader, columns, "тегисточника")),
            ReceiverTag = Clean(GetOptionalString(reader, columns, "тегприемника")),
            ShiftMasses = Clean(GetOptionalString(reader, columns, "массыпосменам"))
        };
    }

    private static bool IsServiceName(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant().Replace('ё', 'е');
        if (text.Length == 0) return false;
        var normalized = Normalize(text);
        return ServiceMarkers.Contains(normalized, StringComparer.Ordinal);
    }

    private static string? GetOptionalString(IExcelDataReader reader, Dictionary<string, int> columns, string name) =>
        columns.TryGetValue(name, out var index) ? AsString(reader.GetValue(index)) : null;

    private static double? GetOptionalDouble(IExcelDataReader reader, Dictionary<string, int> columns, params string[] names)
    {
        foreach (var name in names)
            if (columns.TryGetValue(name, out var index))
            {
                var value = ToDouble(reader.GetValue(index));
                if (value.HasValue) return value;
            }
        return null;
    }

    /// <summary>Приборная масса: отрицательная или нечисловая = нет данных; ноль сохраняется.</summary>
    public static double? SanitizeMass(double? value) =>
        value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value.Value < 0
            ? null
            : value;

    /// <summary>Ручной ввод: применяется только положительный; 0, -1 и пусто = нет ввода.</summary>
    public static double? PositiveMass(double? value) =>
        value is > 0 && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) ? value : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>
    /// Дата из ячейки: DateTime, число Excel (OLE Automation date), строка в ru-RU /
    /// invariant / текущей культуре либо строковое число OA. Нечисловые/пустые → null.
    /// </summary>
    public static DateTime? ToDate(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case DateTime dt:
                return dt;
            case DateTimeOffset dto:
                return dto.DateTime;
            case double d:
                return TryOADate(d);
            case float f:
                return TryOADate(f);
            case decimal m:
                return TryOADate((double)m);
            case int i:
                return TryOADate(i);
            case long l:
                return TryOADate(l);
            case short s:
                return TryOADate(s);
        }

        var raw = (value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Trim();
        if (raw.Length == 0 || raw is "-" or "—" or "–") return null;
        var text = raw.Replace('\u00A0', ' ').Replace('\u202F', ' ').Trim();

        foreach (var culture in DateCultures)
            if (DateTime.TryParse(text, culture, DateTimeStyles.None, out var parsed))
                return parsed;

        var compact = text.Replace(" ", "").Replace('\u00A0', ' ').Replace(" ", "").Replace(',', '.');
        return double.TryParse(compact, NumberStyles.Float, CultureInfo.InvariantCulture, out var oa)
            ? TryOADate(oa)
            : null;
    }

    private static readonly CultureInfo[] DateCultures =
    {
        Ru,
        CultureInfo.InvariantCulture,
        CultureInfo.CurrentCulture
    };

    private static DateTime? TryOADate(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return null;
        try
        {
            return DateTime.FromOADate(value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Число из ячейки: числовые типы напрямую; строки — с учётом ru/invariant-вида:
    /// пробелы-разделители разрядов, запятая и/или точка как десятичный разделитель,
    /// суффикс «т», Юникод-минус. Примеры: «1 234,5» → 1234.5; «1,234.5» → 1234.5;
    /// «1.234,5» → 1234.5; «100,5» → 100.5; «100.5» → 100.5. Пусто/«-» → null.
    /// </summary>
    public static double? ToDouble(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case double d:
                return double.IsNaN(d) || double.IsInfinity(d) ? null : d;
            case float f:
                return float.IsNaN(f) || float.IsInfinity(f) ? null : f;
            case decimal m:
                return (double)m;
            case int i:
                return i;
            case long l:
                return l;
            case short s:
                return s;
            case byte b:
                return b;
            case sbyte sb:
                return sb;
            case uint ui:
                return ui;
            case ulong ul:
                return ul;
        }

        var text = (value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Trim();
        text = text.Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ');
        text = text.Replace(" ", "").Trim();
        if (text.Length == 0 || text is "-" or "—" or "–") return null;

        // «т» / «т.» в конце (тонны) — не часть числа.
        text = text.TrimEnd('.');
        if (text.EndsWith('т') || text.EndsWith('Т')) text = text[..^1].TrimEnd('.');
        text = text.Replace('−', '-').Replace('–', '-').Replace('—', '-');
        if (text.Length == 0 || text is "-") return null;

        var hasDot = text.Contains('.');
        var hasComma = text.Contains(',');
        string normalized;
        if (hasDot && hasComma)
        {
            // Десятичный разделитель — тот, что стоит правее; второй — разделитель разрядов.
            var decimalSep = text.LastIndexOf('.') > text.LastIndexOf(',') ? '.' : ',';
            var groupSep = decimalSep == '.' ? ',' : '.';
            normalized = text.Replace(groupSep.ToString(), "");
            if (decimalSep == ',') normalized = normalized.Replace(',', '.');
        }
        else if (hasComma)
        {
            normalized = text.Replace(',', '.');
        }
        else
        {
            normalized = text;
        }

        // Несколько точек без запятой: «1.234.567» — это разряды (тысячи), а не две дроби.
        var firstDot = normalized.IndexOf('.');
        if (firstDot >= 0 && normalized.IndexOf('.', firstDot + 1) >= 0)
            normalized = normalized.Replace(".", "");

        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
               !double.IsNaN(parsed) && !double.IsInfinity(parsed)
            ? parsed
            : null;
    }
}
