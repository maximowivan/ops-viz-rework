using System.Data;
using System.Globalization;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Import;

/// <summary>
/// Запрос операций из I-OMS и разбор строки результата. Вынесен отдельно,
/// чтобы одинаково работать через SqlClient и через OLE DB (SQLOLEDB).
/// SQL сохранён из проверенной версии OpsViz2 без изменений: только SELECT.
/// </summary>
public static class TransferQuery
{
    public const string Sql = """
        SELECT oms.Transfer.TransferUID, oms.Transfer.StartTime, oms.Transfer.EndTime,
               ObjectSource.ObjectName AS SourceName, ObjectDestination.ObjectName AS DestinationName,
               ProductSource.ProductName AS SourceProduct, ProductDestination.ProductName AS DestProduct,
               oms.Transfer.SourceFlow, oms.Transfer.DestFlow,
               oms.Transfer.SourceMass, oms.Transfer.DestinationMass, oms.Transfer.ShiftMasses,
               oms.Transfer.SourceTagMass, oms.Transfer.DestTagMass,
               oms.Transfer.SourceMassManualInput, oms.Transfer.DestinationMassManualInput
        FROM oms.Transfer
        INNER JOIN oms.Object AS ObjectSource ON oms.Transfer.SourceUID = ObjectSource.ObjectUID
        INNER JOIN oms.Object AS ObjectDestination ON oms.Transfer.DestinationUID = ObjectDestination.ObjectUID
        LEFT OUTER JOIN oms.Product AS ProductDestination ON oms.Transfer.DestProductUID = ProductDestination.ProductUID
        LEFT OUTER JOIN oms.Product AS ProductSource ON oms.Transfer.SourceProductUID = ProductSource.ProductUID
        WHERE (ObjectSource.ObjectName <> ObjectDestination.ObjectName)
          AND oms.Transfer.StartTime >= @startTime AND oms.Transfer.StartTime <= @endTime
          AND (oms.Transfer.EndTime <= @endTime OR oms.Transfer.EndTime IS NULL)
        ORDER BY oms.Transfer.StartTime, oms.Transfer.EndTime
        """;

    /// <summary>
    /// Разбирает строку результата в <see cref="Operation"/>.
    /// Приборные массы: отрицательная = нет данных, ноль сохраняется как валидный ноль.
    /// Ручной ввод применяется только если он &gt; 0. Эффективные массы вычисляет модель.
    /// <paramref name="rowNumber"/> — 1-based номер среди успешно отображённых строк;
    /// загрузчики передают его явно, чтобы номера были уникальны в рамках выгрузки.
    /// </summary>
    public static Operation? Map(IDataRecord row, int rowNumber = 1)
    {
        ArgumentNullException.ThrowIfNull(row);

        var sourceName = Text(row["SourceName"]);
        var destinationName = Text(row["DestinationName"]);
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(destinationName)) return null;

        var sourceProduct = Text(row["SourceProduct"]);
        var sourceFlow = Text(row["SourceFlow"]);
        var destProduct = Text(row["DestProduct"]);
        var destFlow = Text(row["DestFlow"]);

        var sourceMeasured = SanitizeMeasured(NullableDouble(row["SourceMass"]));
        var destMeasured = SanitizeMeasured(NullableDouble(row["DestinationMass"]));
        var sourceManual = PositiveMass(NullableDouble(row["SourceMassManualInput"]));
        var destManual = PositiveMass(NullableDouble(row["DestinationMassManualInput"]));

        var start = NullableDate(row["StartTime"]);
        var end = NullableDate(row["EndTime"]);

        return new Operation
        {
            SourceName = sourceName.Trim(),
            ReceiverName = destinationName.Trim(),
            Start = start ?? DateTime.MinValue,
            End = end,
            SourceProduct = CombineProduct(sourceProduct, sourceFlow),
            ReceiverProduct = CombineProduct(destProduct, destFlow),
            SourceMeasuredMass = sourceMeasured,
            ReceiverMeasuredMass = destMeasured,
            ManualSourceMass = sourceManual,
            ManualReceiverMass = destManual,
            Uid = CleanText(row["TransferUID"]),
            SourceTag = CleanText(row["SourceTagMass"]),
            ReceiverTag = CleanText(row["DestTagMass"]),
            ShiftMasses = CleanText(row["ShiftMasses"]),
            RowNumber = rowNumber > 0 ? rowNumber : 1
        };
    }

    /// <summary>
    /// Читает все строки результата до конца, присваивая RowNumber = 1, 2, … только
    /// успешно отображённым операциям (пропущенные строки не создают дыр в нумерации).
    /// Используется обоими путями загрузки — SqlClient и OLE DB.
    /// </summary>
    public static List<Operation> MapAll(IDataReader reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var list = new List<Operation>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var operation = Map(reader, list.Count + 1);
            if (operation is not null) list.Add(operation);
        }
        return list;
    }

    /// <summary>Как в старой версии: «Продукт. Поток» (или только непустая часть).</summary>
    public static string? CombineProduct(string? product, string? flow)
    {
        var p = (product ?? "").Trim();
        var f = (flow ?? "").Trim();
        var text = f.Length > 0
            ? (p.Length > 0 ? p + ". " + f : f)
            : p;
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>Приборная масса: отрицательная/NaN/∞ = нет данных; ноль сохраняется.</summary>
    public static double? SanitizeMeasured(double? value) =>
        value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value.Value < 0
            ? null
            : value;

    /// <summary>Ручной ввод применяется только если он положительный и конечный.</summary>
    public static double? PositiveMass(double? value) =>
        value is > 0 && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) ? value : null;

    private static string Text(object? value) => value is null or DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static string? CleanText(object? value)
    {
        var text = Text(value).Trim();
        return text.Length == 0 ? null : text;
    }

    private static double? NullableDouble(object? value)
    {
        switch (value)
        {
            case null:
            case DBNull:
                return null;
            case string s:
                return ExcelOperationsReader.ToDouble(s);
            case double d:
                return d;
            case float f:
                return f;
            case decimal m:
                return (double)m;
            default:
                try
                {
                    return Convert.ToDouble(value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    return ExcelOperationsReader.ToDouble(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
        }
    }

    private static DateTime? NullableDate(object? value)
    {
        switch (value)
        {
            case null:
            case DBNull:
                return null;
            case DateTime dt:
                return dt;
            case DateTimeOffset dto:
                return dto.DateTime;
            case string s:
                return ExcelOperationsReader.ToDate(s);
            case double:
            case float:
            case decimal:
                return ExcelOperationsReader.ToDate(value);
            default:
                try
                {
                    return Convert.ToDateTime(value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    return ExcelOperationsReader.ToDate(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
        }
    }
}
