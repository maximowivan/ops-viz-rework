using System.Globalization;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Import;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Demo;

/// <summary>
/// Синтетический журнал аудита демо-набора (как oms.Audit в I-OMS): для каждой
/// операции — событие создания; для закрытых — событие закрытия; для операции с
/// ручным вводом (кейс 7) — отдельное событие ручного ввода массы приёмника.
/// Записи упорядочены по времени. TransferId = Uid операции.
/// </summary>
public static class DemoAudit
{
    public const string ActionCreate = "Создание операции";
    public const string ActionClose = "Закрытие операции";
    public const string ActionManualInput = "Ручной ввод массы";

    public static IReadOnlyList<AuditEntry> Build(IReadOnlyList<Operation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var entries = new List<AuditEntry>();

        for (var i = 0; i < operations.Count; i++)
        {
            var op = operations[i];
            var transferId = string.IsNullOrWhiteSpace(op.Uid) ? op.Key : op.Uid!.Trim();
            var user = i < 6 ? DemoNames.OperatorShiftA : DemoNames.OperatorShiftB;

            entries.Add(new AuditEntry(
                transferId,
                op.Start,
                ActionCreate,
                user,
                transferId,
                CreateChangeset(op)));

            if (op.End is { } end)
            {
                entries.Add(new AuditEntry(
                    transferId,
                    end,
                    ActionClose,
                    user,
                    transferId,
                    CloseChangeset(op)));
            }

            if (op.HasManualInput)
            {
                entries.Add(new AuditEntry(
                    transferId,
                    ManualInputTime(op),
                    ActionManualInput,
                    DemoNames.OperatorMaster,
                    transferId,
                    ManualChangeset(op)));
            }
        }

        return entries
            .OrderBy(e => e.ActionTime ?? DateTime.MinValue)
            .ThenBy(e => e.TransferId, StringComparer.Ordinal)
            .ThenBy(e => e.ActionType, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Момент ручного ввода: за 3 минуты до закрытия операции (или +10 минут от начала, если открыта).</summary>
    private static DateTime ManualInputTime(Operation op) =>
        op.End is { } end ? end.AddMinutes(-3) : op.Start.AddMinutes(10);

    private static string CreateChangeset(Operation op)
    {
        var product = op.SourceProduct ?? "не указан";
        return $"Создана операция: {op.SourceName} → {op.ReceiverName}; продукт: {product}; " +
               $"начало: {op.Start.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)}.";
    }

    private static string CloseChangeset(Operation op) =>
        "Операция закрыта. Источник: " + MassText(op.SourceMeasuredMass, op.AppliedManualSourceMass) +
        "; приёмник: " + MassText(op.ReceiverMeasuredMass, op.AppliedManualReceiverMass) + ".";

    private static string ManualChangeset(Operation op)
    {
        var parts = new List<string>
        {
            "Изменены массы операции. Источник: " + MassText(op.SourceMeasuredMass, op.AppliedManualSourceMass),
            "приёмник: " + MassText(op.ReceiverMeasuredMass, op.AppliedManualReceiverMass)
        };
        return string.Join("; ", parts) + ".";
    }

    private static string MassText(double? measured, double? manual) =>
        manual is > 0
            ? $"ручной ввод {Num.Mass(manual)} т" + (measured.HasValue ? $" (приборная масса {Num.Mass(measured)} т)" : " (приборная масса отсутствует)")
            : $"приборная масса {Num.Mass(measured)} т";
}
