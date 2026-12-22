using System.Runtime.CompilerServices;

namespace OpsVizRework.Core.Models;

/// <summary>
/// Одна операция перекачки из I-OMS (oms.Transfer) или из Excel/CSV-выгрузки.
/// Хранит приборные массы и ручной ввод отдельно: эффективная масса стороны —
/// ручной ввод, если он &gt; 0, иначе приборная масса. Отрицательная приборная
/// масса означает «нет данных», ноль — валидный нулевой расход.
/// </summary>
public sealed record Operation
{
    public string SourceName { get; init; } = "";
    public string ReceiverName { get; init; } = "";
    public DateTime Start { get; init; }
    public DateTime? End { get; init; }
    public string? SourceProduct { get; init; }
    public string? ReceiverProduct { get; init; }

    /// <summary>Приборная масса источника до применения ручного ввода.</summary>
    public double? SourceMeasuredMass { get; init; }
    /// <summary>Приборная масса приёмника до применения ручного ввода.</summary>
    public double? ReceiverMeasuredMass { get; init; }
    public double? ManualSourceMass { get; init; }
    public double? ManualReceiverMass { get; init; }

    public string? SourceTag { get; init; }
    public string? ReceiverTag { get; init; }
    public string? Uid { get; init; }
    public string? ShiftMasses { get; init; }

    /// <summary>Номер строки в источнике (1-based), используется как стабильный ключ в рамках смены.</summary>
    public int RowNumber { get; init; }

    /// <summary>
    /// Эффективная масса источника: ручной ввод (&gt; 0) имеет приоритет.
    /// Отрицательная приборная масса трактуется как «нет данных» даже при прямой
    /// конструкции объекта (загрузчики санируют её заранее).
    /// </summary>
    public double? SourceMass => ManualSourceMass is > 0 ? ManualSourceMass
        : SourceMeasuredMass is >= 0 ? SourceMeasuredMass : null;

    /// <summary>Эффективная масса приёмника: ручной ввод (&gt; 0) имеет приоритет; отрицательная приборная — нет данных.</summary>
    public double? ReceiverMass => ManualReceiverMass is > 0 ? ManualReceiverMass
        : ReceiverMeasuredMass is >= 0 ? ReceiverMeasuredMass : null;

    /// <summary>Фактически применённый ручной ввод источника (только &gt; 0).</summary>
    public double? AppliedManualSourceMass => ManualSourceMass is > 0 ? ManualSourceMass : null;

    /// <summary>Фактически применённый ручной ввод приёмника (только &gt; 0).</summary>
    public double? AppliedManualReceiverMass => ManualReceiverMass is > 0 ? ManualReceiverMass : null;

    public bool HasManualSource => AppliedManualSourceMass.HasValue;
    public bool HasManualReceiver => AppliedManualReceiverMass.HasValue;
    public bool HasManualInput => HasManualSource || HasManualReceiver;

    /// <summary>Операция ещё не закрыта (нет времени окончания).</summary>
    public bool IsOpen => End is null;

    /// <summary>Разница приёмник − источник, т.</summary>
    public double? Delta => SourceMass.HasValue && ReceiverMass.HasValue
        ? ReceiverMass.Value - SourceMass.Value
        : null;

    /// <summary>Расхождение по модулю, % от максимума модулей масс.</summary>
    public double? DeltaPct
    {
        get
        {
            if (!SourceMass.HasValue || !ReceiverMass.HasValue) return null;
            var max = Math.Max(Math.Abs(SourceMass.Value), Math.Abs(ReceiverMass.Value));
            if (max <= 0) return null;
            return Math.Abs(ReceiverMass.Value - SourceMass.Value) / max * 100.0;
        }
    }

    /// <summary>Знаковая разница в процентах: положительная — приёмник больше источника.</summary>
    public double? DeltaPctSigned
    {
        get
        {
            if (!SourceMass.HasValue || !ReceiverMass.HasValue) return null;
            var max = Math.Max(Math.Abs(SourceMass.Value), Math.Abs(ReceiverMass.Value));
            if (max <= 0) return null;
            return (ReceiverMass.Value - SourceMass.Value) / max * 100.0;
        }
    }

    public bool NoData => !SourceMass.HasValue || !ReceiverMass.HasValue;

    /// <summary>Масса для схемы: максимум известных эффективных масс (0, если данных нет).</summary>
    public double GraphMass => Math.Max(SourceMass ?? 0, ReceiverMass ?? 0);

    public TimeSpan? Duration => End.HasValue ? End.Value - Start : null;

    /// <summary>Стабильный в рамках загруженного набора ключ операции.</summary>
    public string Key => RowNumber > 0
        ? $"row:{RowNumber}"
        : !string.IsNullOrWhiteSpace(Uid)
            ? "uid:" + Uid.Trim().ToUpperInvariant()
            : "op:" + RuntimeHelpers.GetHashCode(this).ToString("X8");

    /// <summary>Строка для быстрого поиска: имена, продукты, теги, UID.</summary>
    public string SearchText => string.Join('\u0001', new[]
    {
        SourceName, ReceiverName, SourceProduct, ReceiverProduct, SourceTag, ReceiverTag, Uid, ShiftMasses
    });
}
