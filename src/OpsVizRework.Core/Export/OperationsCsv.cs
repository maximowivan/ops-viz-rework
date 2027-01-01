using System.Text;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Export;

/// <summary>
/// Операции: выгрузка и чтение CSV с теми же 14 колонками, что лист «Операции» Excel.
/// Формат: «;», UTF-8 с BOM, дробь через запятую, даты dd.MM.yyyy HH:mm:ss.
///
/// Семантика колонок масс:
///  - «Источник» / «Приемник» содержат ЭФФЕКТИВНЫЕ массы (ручной ввод уже применён);
///  - «Ручной ввод массы (ист.)» / «(пр.)» содержат только фактически применённый
///    ручной ввод (&gt; 0); пусто/0/-1 — ввода не было.
/// При чтении: если ручной ввод &gt; 0, он заменяет массу; приборная масса в этом
/// случае считается неизвестной (SourceMeasuredMass/ReceiverMeasuredMass = null),
/// т.к. колонка массы хранит эффективное значение. Если ручного ввода нет —
/// колонка массы считается приборной (отрицательная → null). Эффективные массы
/// затем вычисляет модель Operation.
/// </summary>
public static class OperationsCsv
{
    public static readonly string[] Headers =
    {
        "Название источника", "Название приемника", "Время начала", "Время конца",
        "Продукт по источнику", "Продукт по приёмнику", "Источник", "Приемник",
        "UID операции", "Тег источника", "Тег приемника",
        "Ручной ввод массы (ист.)", "Ручной ввод массы (пр.)", "Массы по сменам"
    };

    /// <summary>Записывает операции: в колонки масс — эффективные массы, в ручные — только применённый ввод.</summary>
    public static void Write(string path, IEnumerable<Operation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var rows = operations.Select(o => (IReadOnlyList<string?>)new string?[]
        {
            o.SourceName, o.ReceiverName,
            Csv.Date(o.Start == DateTime.MinValue ? null : o.Start),
            Csv.Date(o.End),
            o.SourceProduct, o.ReceiverProduct,
            Csv.Number(o.SourceMass), Csv.Number(o.ReceiverMass),
            o.Uid, o.SourceTag, o.ReceiverTag,
            Csv.Number(o.AppliedManualSourceMass), Csv.Number(o.AppliedManualReceiverMass),
            o.ShiftMasses
        });
        Csv.Write(path, Headers, rows);
    }

    /// <summary>
    /// Читает CSV, выгруженный этим приложением (или лист «Операции», сохранённый в CSV с
    /// разделителем «;»). Понимает кавычки, «;» и переводы строк внутри полей, BOM,
    /// строку «sep=;» от Excel. Строки без источника/приёмника и служебные
    /// («Итого»/«Всего») пропускаются; RowNumber — 1-based среди отображённых строк.
    /// </summary>
    public static List<Operation> Read(string path)
    {
        var rows = Csv.ReadRows(path);
        var result = new List<Operation>();
        if (rows.Count == 0) return result;

        var headerIndex = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            var cells = rows[i];
            if (!cells.Any(c => !string.IsNullOrWhiteSpace(c))) continue;
            // Excel может сохранить первую строку «sep=;».
            var nonEmpty = cells.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            if (nonEmpty.Count == 1 && nonEmpty[0].TrimStart().StartsWith("sep=", StringComparison.OrdinalIgnoreCase))
                continue;
            headerIndex = i;
            break;
        }
        if (headerIndex < 0) return result;

        var headers = rows[headerIndex].Select(Normalize).ToList();
        int Index(params string[] names)
        {
            foreach (var name in names)
            {
                var i = headers.IndexOf(Normalize(name));
                if (i >= 0) return i;
            }
            return -1;
        }

        var idx = new
        {
            Source = Index("Название источника"),
            Receiver = Index("Название приемника"),
            Start = Index("Время начала"),
            End = Index("Время конца"),
            SourceProduct = Index("Продукт по источнику"),
            ReceiverProduct = Index("Продукт по приёмнику", "Продукт по приемнику"),
            SourceMass = Index("Источник"),
            ReceiverMass = Index("Приемник"),
            Uid = Index("UID операции"),
            SourceTag = Index("Тег источника"),
            ReceiverTag = Index("Тег приемника"),
            ManualSource = Index("Ручной ввод массы (ист.)", "Ручной ввод массы ист.", "Ручной ввод массы источника"),
            ManualReceiver = Index("Ручной ввод массы (пр.)", "Ручной ввод массы пр.", "Ручной ввод массы приемника", "Ручной ввод массы приёмника"),
            ShiftMasses = Index("Массы по сменам")
        };

        var missing = new List<string>();
        if (idx.Source < 0) missing.Add("Название источника");
        if (idx.Receiver < 0) missing.Add("Название приемника");
        if (idx.Start < 0) missing.Add("Время начала");
        if (idx.End < 0) missing.Add("Время конца");
        if (missing.Count > 0)
            throw new InvalidDataException(
                $"В CSV не найдены обязательные колонки: {string.Join(", ", missing)}. " +
            "Ожидается файл, выгруженный OperationOMSViewer (разделитель «;», первая строка — заголовки).");

        for (var r = headerIndex + 1; r < rows.Count; r++)
        {
            var cells = rows[r];
            if (cells.Count == 0) continue;
            var source = Cell(cells, idx.Source);
            var receiver = Cell(cells, idx.Receiver);
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(receiver)) continue;
            if (IsServiceName(source) || IsServiceName(receiver)) continue;

            var manualSource = ExcelOperationsReader.PositiveMass(ExcelOperationsReader.ToDouble(Cell(cells, idx.ManualSource)));
            var manualReceiver = ExcelOperationsReader.PositiveMass(ExcelOperationsReader.ToDouble(Cell(cells, idx.ManualReceiver)));

            // Колонки «Источник»/«Приемник» — эффективные массы. Если ручной ввод
            // применён, приборная масса из CSV неизвестна → measured = null.
            var measuredSource = manualSource.HasValue
                ? null
                : ExcelOperationsReader.SanitizeMass(ExcelOperationsReader.ToDouble(Cell(cells, idx.SourceMass)));
            var measuredReceiver = manualReceiver.HasValue
                ? null
                : ExcelOperationsReader.SanitizeMass(ExcelOperationsReader.ToDouble(Cell(cells, idx.ReceiverMass)));

            result.Add(new Operation
            {
                SourceName = source.Trim(),
                ReceiverName = receiver.Trim(),
                Start = ExcelOperationsReader.ToDate(Cell(cells, idx.Start)) ?? DateTime.MinValue,
                End = ExcelOperationsReader.ToDate(Cell(cells, idx.End)),
                SourceProduct = Clean(Cell(cells, idx.SourceProduct)),
                ReceiverProduct = Clean(Cell(cells, idx.ReceiverProduct)),
                SourceMeasuredMass = measuredSource,
                ReceiverMeasuredMass = measuredReceiver,
                ManualSourceMass = manualSource,
                ManualReceiverMass = manualReceiver,
                Uid = Clean(Cell(cells, idx.Uid)),
                SourceTag = Clean(Cell(cells, idx.SourceTag)),
                ReceiverTag = Clean(Cell(cells, idx.ReceiverTag)),
                ShiftMasses = Clean(Cell(cells, idx.ShiftMasses)),
                RowNumber = result.Count + 1
            });
        }
        return result;
    }

    /// <summary>Выгрузка журнала аудита (колонки как у oms.Audit); null-время → пусто.</summary>
    public static void WriteAudit(string path, IEnumerable<AuditEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var headers = new[] { "TransferId", "ActionTime", "ActionType", "UserName", "ObjectId", "Changeset" };
        var rows = entries.Select(e => (IReadOnlyList<string?>)new string?[]
        {
            e.TransferId, Csv.Date(e.ActionTime), e.ActionType, e.UserName, e.ObjectId, e.Changeset
        });
        Csv.Write(path, headers, rows);
    }

    private static bool IsServiceName(string? value)
    {
        var normalized = Normalize(value);
        return normalized is "итого" or "всего" or "итог" or "подытог" or "total" or "subtotal" or "grandtotal";
    }

    private static string Normalize(string? value)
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

    private static string? Cell(List<string> cells, int index) =>
        index >= 0 && index < cells.Count ? cells[index] : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
