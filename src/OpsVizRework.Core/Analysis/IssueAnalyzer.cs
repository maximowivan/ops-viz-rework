using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Analysis;

[Flags]
public enum IssueFlags
{
    None = 0,
    MissingMass = 1,
    ZeroMass = 2,
    Imbalance = 4,
    ManualInput = 8,
    OpenOperation = 16
}

/// <summary>Результат классификации операции без обращения к PI.</summary>
public sealed class OperationAssessment
{
    public required Operation Operation { get; init; }
    public IssueFlags Flags { get; init; }
    public required IReadOnlyList<Finding> Findings { get; init; }
    /// <summary>Короткая подпись для очереди/таблицы: «приёмник 0 т», «Δ 12,3%», «ручной ввод».</summary>
    public string IssueLabel { get; init; } = "";
    /// <summary>Совместимый со старым отчётом признак: «нет массы» / «нулевая масса» / «расхождение N%».</summary>
    public string LegacyIssue { get; init; } = "";
    public FindingSeverity Severity { get; init; }
    public double Priority { get; init; }
    public double ThresholdPct { get; init; }

    public bool HasMissingMass => Flags.HasFlag(IssueFlags.MissingMass);
    public bool HasZeroMass => Flags.HasFlag(IssueFlags.ZeroMass);
    public bool HasImbalance => Flags.HasFlag(IssueFlags.Imbalance);
    public bool HasManualInput => Flags.HasFlag(IssueFlags.ManualInput);
    public bool IsOpen => Flags.HasFlag(IssueFlags.OpenOperation);

    /// <summary>Операция требует разбора: нет массы, нулевая масса или разбаланс выше допуска.</summary>
    public bool RequiresAttention => HasMissingMass || HasZeroMass || HasImbalance;

    public bool HasAnyFlag => Flags != IssueFlags.None;

    public string FlagsKey =>
        (RequiresAttention ? "attention " : "") +
        (HasMissingMass ? "missing " : "") +
        (HasZeroMass ? "zero " : "") +
        (HasImbalance ? "imbalance " : "") +
        (HasManualInput ? "manual " : "") +
        (IsOpen ? "open" : "");
}

/// <summary>
/// Классификация операций смены: нет массы, нулевая масса, разбаланс, ручной ввод,
/// незакрытая операция. Не зависит от UI и PI; используется очередью, таблицей,
/// схемой, инспектором и отчётом.
/// </summary>
public static class IssueAnalyzer
{
    public const string IssueMissing = "нет массы";
    public const string IssueZero = "нулевая масса";

    public static OperationAssessment Analyze(Operation operation, double thresholdPct = AppSettingsDefaults.ThresholdPct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (double.IsNaN(thresholdPct) || double.IsInfinity(thresholdPct) || thresholdPct < 0) thresholdPct = 0;

        var src = operation.SourceMass;
        var dst = operation.ReceiverMass;
        var srcMissing = !src.HasValue;
        var dstMissing = !dst.HasValue;
        var srcZero = src is { } sv && sv == 0;
        var dstZero = dst is { } dv && dv == 0;
        var missing = srcMissing || dstMissing;
        var zero = srcZero || dstZero;
        var imbalance = !srcMissing && !dstMissing && src > 0 && dst > 0 &&
                        operation.DeltaPct is { } pct && pct > thresholdPct;
        var manual = operation.HasManualInput;
        var open = operation.IsOpen;

        var flags = IssueFlags.None;
        if (missing) flags |= IssueFlags.MissingMass;
        if (zero) flags |= IssueFlags.ZeroMass;
        if (imbalance) flags |= IssueFlags.Imbalance;
        if (manual) flags |= IssueFlags.ManualInput;
        if (open) flags |= IssueFlags.OpenOperation;

        var findings = new List<Finding>();
        var sourceLabel = string.IsNullOrWhiteSpace(operation.SourceName) ? "источник" : operation.SourceName.Trim();
        var receiverLabel = string.IsNullOrWhiteSpace(operation.ReceiverName) ? "приёмник" : operation.ReceiverName.Trim();

        if (missing)
        {
            if (srcMissing && dstMissing)
            {
                findings.Add(new Finding(
                    "mass.missing.both", FindingSeverity.Critical,
                    "Нет массы с обеих сторон",
                    "В операции не заполнена ни масса источника, ни масса приёмника — учитывать нечего.",
                    "Проверить привязку тегов и закрытие операции; сверить значения PI на границах; при необходимости — аудит I-OMS."));
            }
            else
            {
                var side = srcMissing ? Side.Source : Side.Receiver;
                var otherMass = srcMissing ? dst : src;
                var otherText = otherMass.HasValue ? Num.Tons(otherMass) : "нет данных";
                findings.Add(new Finding(
                    $"mass.missing.{side.ToString().ToLowerInvariant()}", FindingSeverity.Critical,
                    $"Нет массы: {side.Ru()}",
                    $"Масса стороны «{side.Ru()}» отсутствует; масса другой стороны — {otherText}.",
                    "Проверить приборный тег стороны, закрытие операции и запись массы в I-OMS; сверить с PI и аудитом."));
            }
        }

        if (zero)
        {
            if (srcZero && dstZero)
            {
                findings.Add(new Finding(
                    "mass.zero.both", FindingSeverity.Critical,
                    "Нулевые массы с обеих сторон",
                    "Масса источника = 0 т и масса приёмника = 0 т.",
                    "Проверить, была ли фактическая перекачка, и менялись ли теги; проверить закрытие операции и аудит."));
            }
            else if (srcZero)
            {
                findings.Add(new Finding(
                    "mass.zero.source", FindingSeverity.Critical,
                    "Нулевая масса источника",
                    $"Масса источника = 0 т; масса приёмника — {Num.Tons(dst)}.",
                    "Проверить тег источника: менялся ли он за операцию; проверить ручной ввод, закрытие операции и аудит."));
            }
            else
            {
                findings.Add(new Finding(
                    "mass.zero.receiver", FindingSeverity.Critical,
                    "Нулевая масса приёмника",
                    $"Масса приёмника = 0 т; масса источника — {Num.Tons(src)}.",
                    "Проверить тег приёмника: менялся ли он за операцию; проверить ручной ввод, закрытие операции и аудит."));
            }
        }

        if (imbalance)
        {
            var delta = dst!.Value - src!.Value;
            var direction = delta < 0
                ? $"приёмник меньше источника на {Num.Tons(Math.Abs(delta))}"
                : $"приёмник больше источника на {Num.Tons(Math.Abs(delta))}";
            findings.Add(new Finding(
                "mass.imbalance", FindingSeverity.Warning,
                $"Расхождение масс {Num.Pct(operation.DeltaPct)}%",
                $"Источник {Num.Tons(src)}, приёмник {Num.Tons(dst)}: {direction} (Δ {Num.Signed(delta)} т). Допуск {Num.Short(thresholdPct)}%.",
                "Сверить обе массы с изменением их тегов, проверить ручной ввод и аудит. Если теги подтверждают обе массы — искать причину в измерениях/потерях, а не в учёте."));
        }

        if (manual)
        {
            var parts = new List<string>();
            if (operation.HasManualSource)
                parts.Add($"источник: вручную {Num.Tons(operation.AppliedManualSourceMass)}" +
                          (operation.SourceMeasuredMass.HasValue ? $" (приборная {Num.Tons(operation.SourceMeasuredMass)})" : " (приборная отсутствует)"));
            if (operation.HasManualReceiver)
                parts.Add($"приёмник: вручную {Num.Tons(operation.AppliedManualReceiverMass)}" +
                          (operation.ReceiverMeasuredMass.HasValue ? $" (приборная {Num.Tons(operation.ReceiverMeasuredMass)})" : " (приборная отсутствует)"));
            findings.Add(new Finding(
                "mass.manual", FindingSeverity.Info,
                "Ручной ввод массы",
                string.Join("; ", parts) + ".",
                "Сверить ручной ввод с приборными значениями и журналом аудита: ручная масса заменяет приборную в расчёте."));
        }

        if (open)
        {
            findings.Add(new Finding(
                "operation.open", FindingSeverity.Info,
                "Операция не закрыта",
                operation.Start > DateTime.MinValue
                    ? $"Время начала — {operation.Start:dd.MM.yyyy HH:mm}, время окончания отсутствует."
                    : "Время начала отсутствует, время окончания отсутствует.",
                "Проверить, должна ли операция быть закрыта; для чтения PI на конец используется время разбора."));
        }

        var severity = missing || zero ? FindingSeverity.Critical
            : imbalance ? FindingSeverity.Warning
            : manual || open ? FindingSeverity.Info
            : FindingSeverity.Info;

        var priority = 0.0;
        if (missing || zero)
        {
            priority = 1000;
            if ((srcMissing || srcZero) && (dstMissing || dstZero)) priority += 400;
            else if (dstMissing || dstZero) priority += 300;
            else priority += 250;
        }
        else if (imbalance)
        {
            priority = 500 + (operation.DeltaPct ?? 0);
        }
        else
        {
            if (manual) priority += 20;
            if (open) priority += 10;
        }

        var legacy = missing ? IssueMissing
            : zero ? IssueZero
            : imbalance ? $"расхождение {Num.Pct(operation.DeltaPct)}%"
            : "";

        return new OperationAssessment
        {
            Operation = operation,
            Flags = flags,
            Findings = findings,
            IssueLabel = BuildIssueLabel(operation, srcMissing, dstMissing, srcZero, dstZero, imbalance, manual, open),
            LegacyIssue = legacy,
            Severity = severity,
            Priority = priority,
            ThresholdPct = thresholdPct
        };
    }

    public static IReadOnlyList<OperationAssessment> AnalyzeMany(IEnumerable<Operation> operations, double thresholdPct = AppSettingsDefaults.ThresholdPct) =>
        operations.Select(o => Analyze(o, thresholdPct)).ToList();

    /// <summary>Короткий признак, почему операция попала в разбор (совместимость со старым отчётом).</summary>
    public static string LegacyIssueFor(Operation operation, double thresholdPct = AppSettingsDefaults.ThresholdPct) =>
        Analyze(operation, thresholdPct).LegacyIssue;

    private static string BuildIssueLabel(Operation op, bool srcMissing, bool dstMissing, bool srcZero, bool dstZero, bool imbalance, bool manual, bool open)
    {
        var parts = new List<string>();
        if (srcMissing || dstMissing)
        {
            parts.Add(srcMissing && dstMissing ? "нет массы: обе стороны"
                : srcMissing ? "нет массы: источник"
                : "нет массы: приёмник");
        }
        if (srcZero || dstZero)
        {
            if (srcZero && dstZero) parts.Add("нули: обе стороны");
            else if (srcZero) parts.Add("источник 0 т");
            else parts.Add("приёмник 0 т");
        }
        if (imbalance) parts.Add($"Δ {Num.Pct(op.DeltaPct)}%");
        if (manual) parts.Add("ручной ввод");
        if (open) parts.Add("не закрыта");
        return string.Join(" · ", parts);
    }
}

/// <summary>Значения по умолчанию для ядра, чтобы не тащить Config в анализ.</summary>
public static class AppSettingsDefaults
{
    public const double ThresholdPct = 5.0;
    public const int StaleMinutes = 15;
}

