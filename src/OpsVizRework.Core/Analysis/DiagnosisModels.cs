using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Analysis;

public enum SideTagState
{
    /// <summary>У стороны нет тега.</summary>
    NoTag,
    /// <summary>Тег есть, но значений PI в кэше нет (не читали).</summary>
    NotRead,
    /// <summary>PI вернул ошибку по тегу.</summary>
    ReadError,
    /// <summary>Значений нет на одной из границ (PI вернул null).</summary>
    NoData,
    /// <summary>Масса стороны не заполнена — подтверждать нечего.</summary>
    MassMissing,
    /// <summary>Сумматор снизился — подозрение на сброс/обнуление, Δ недействительна.</summary>
    ResetSuspected,
    /// <summary>Тег массы/запаса изменился в противоположную ожидаемой сторону.</summary>
    DirectionAnomaly,
    /// <summary>Тег не изменился за операцию (нач = кон).</summary>
    TagUnchanged,
    /// <summary>Масса стороны совпадает с ожидаемым изменением тега в допуске.</summary>
    Confirmed,
    /// <summary>Масса стороны не совпадает с изменением тега.</summary>
    Inconsistent
}

/// <summary>Разбор одной стороны операции: масса, тег, значения PI и вывод по стороне.</summary>
public sealed class SideDiagnosis
{
    public required Side Side { get; init; }
    public required Operation Operation { get; init; }
    public string? Tag { get; init; }
    public double? Mass { get; init; }
    public double? MeasuredMass { get; init; }
    public double? ManualMass { get; init; }
    public TagKind TagKind { get; init; }
    public DateTime StartMoment { get; init; }
    public DateTime EndMoment { get; init; }
    public PiReading? StartReading { get; init; }
    public PiReading? EndReading { get; init; }
    public SideTagState State { get; init; }
    public string StatusLabel { get; init; } = "";
    public string StatusDetail { get; init; } = "";
    public double? SignedTagDelta { get; init; }
    /// <summary>Ожидаемое положительное изменение тега, соответствующее расходу; null — недействительно.</summary>
    public double? ExpectedTagDelta { get; init; }
    public double? MassMinusExpected { get; init; }
    public double? DifferencePct { get; init; }
    public bool? ConfirmedByTag { get; init; }
    public bool IsStale { get; init; }
    public IReadOnlyList<Finding> Findings { get; init; } = Array.Empty<Finding>();

    public bool HasTag => !string.IsNullOrWhiteSpace(Tag);
    public bool HasReadings => StartReading is not null || EndReading is not null;
    public bool HasValues => StartReading?.HasValue == true && EndReading?.HasValue == true;
    public bool HasManual => ManualMass is > 0;
    public bool IsResetSuspected => State == SideTagState.ResetSuspected;
    public string SideRu => Side.Ru();
    public string MassText => Formatting.Num.Tons(Mass);
    public string TagKindLabel => TagSemantics.KindLabel(TagKind);
}

/// <summary>Полный разбор операции: классификация, стороны, выводы, вердикт и следующий шаг.</summary>
public sealed class OperationDiagnosis
{
    public required Operation Operation { get; init; }
    public required OperationAssessment Assessment { get; init; }
    public required SideDiagnosis Source { get; init; }
    public required SideDiagnosis Receiver { get; init; }
    public required IReadOnlyList<Finding> Findings { get; init; }
    public required string Verdict { get; init; }
    public required string NextStep { get; init; }
    public required FindingSeverity Severity { get; init; }
    public required TagContext TagContext { get; init; }
    public DateTime ProcessedAt { get; init; }
    public DiagnosisOptions Options { get; init; } = DiagnosisOptions.Default;

    public bool HasPiReadings => Source.HasReadings || Receiver.HasReadings;
    public bool HasPiValues => Source.HasValues || Receiver.HasValues;
    public bool RequiresAttention => Assessment.RequiresAttention;
    public bool HasImbalance => Assessment.HasImbalance;
    public bool HasManualInput => Assessment.HasManualInput;
    public bool IsOpen => Assessment.IsOpen;

    public SideDiagnosis SideOf(Side side) => side == Side.Source ? Source : Receiver;

    /// <summary>Есть ли предупреждения/критические выводы (для подсветки).</summary>
    public bool HasAlarm => Findings.Any(f => f.Severity >= FindingSeverity.Warning);
}

/// <summary>Параметры диагностики (допуск, устаревание, абсолютный порог подтверждения).</summary>
public sealed record DiagnosisOptions
{
    public double ThresholdPct { get; init; } = 5.0;
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromMinutes(15);
    public double MatchAbsToleranceTons { get; init; } = 0.05;

    public static DiagnosisOptions Default { get; } = new();
}
