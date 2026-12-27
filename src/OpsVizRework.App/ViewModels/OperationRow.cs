using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Formatting;
using OpsVizRework.Core.Models;

namespace OpsVizRework.ViewModels;

/// <summary>Строка операции для UI: модель + классификация + отметка + отформатированные поля.</summary>
public sealed partial class OperationRow : ObservableObject
{
    public Operation Operation { get; }
    public OperationAssessment Assessment { get; private set; }
    public int Index { get; }
    public string Key => Operation.Key;

    [ObservableProperty]
    private int _mark = -1;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnMarkChanged(int value)
    {
        OnPropertyChanged(nameof(IsMarked));
        OnPropertyChanged(nameof(MarkAccessibleText));
    }

    public OperationRow(Operation operation, OperationAssessment assessment, int index)
    {
        Operation = operation;
        Assessment = assessment;
        Index = index;
    }

    public void UpdateAssessment(OperationAssessment assessment)
    {
        Assessment = assessment;
        OnPropertyChanged(nameof(Assessment));
        OnPropertyChanged(nameof(Severity));
        OnPropertyChanged(nameof(IssueLabel));
        OnPropertyChanged(nameof(LegacyIssue));
        OnPropertyChanged(nameof(IsAttention));
        OnPropertyChanged(nameof(IsCritical));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(HasImbalance));
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(HasZero));
        OnPropertyChanged(nameof(HasManual));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(Priority));
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(SourceMassText));
        OnPropertyChanged(nameof(ReceiverMassText));
        OnPropertyChanged(nameof(DeltaText));
        OnPropertyChanged(nameof(DeltaPctText));
        OnPropertyChanged(nameof(FlagsKey));
    }

    // --- операция ---
    public string SourceName => Operation.SourceName;
    public string ReceiverName => Operation.ReceiverName;
    public string RouteText => $"{SourceName} → {ReceiverName}";
    public string Uid => Operation.Uid ?? "";
    public string SourceTag => Operation.SourceTag ?? "";
    public string ReceiverTag => Operation.ReceiverTag ?? "";
    public DateTime Start => Operation.Start;
    public DateTime? End => Operation.End;

    public string ProductShort => FirstNonEmpty(Operation.SourceProduct, Operation.ReceiverProduct, "—");
    public string SourceProductText => FirstNonEmpty(Operation.SourceProduct, "—");
    public string ReceiverProductText => FirstNonEmpty(Operation.ReceiverProduct, "—");
    public string UidText => string.IsNullOrWhiteSpace(Operation.Uid) ? "—" : Operation.Uid!.Trim();
    public string SourceTagText => string.IsNullOrWhiteSpace(Operation.SourceTag) ? "—" : Operation.SourceTag!.Trim();
    public string ReceiverTagText => string.IsNullOrWhiteSpace(Operation.ReceiverTag) ? "—" : Operation.ReceiverTag!.Trim();
    public double? ManualSourceValue => Operation.ManualSourceMass;
    public double? ManualReceiverValue => Operation.ManualReceiverMass;
    public string SourceManualText => Operation.ManualSourceMass is > 0 ? Num.Mass(Operation.ManualSourceMass) : "—";
    public string ReceiverManualText => Operation.ManualReceiverMass is > 0 ? Num.Mass(Operation.ManualReceiverMass) : "—";
    public string ShiftMassesText => string.IsNullOrWhiteSpace(Operation.ShiftMasses) ? "—" : Operation.ShiftMasses!.Trim();
    public string ProductText
    {
        get
        {
            var s = Operation.SourceProduct?.Trim();
            var r = Operation.ReceiverProduct?.Trim();
            if (string.Equals(s, r, StringComparison.OrdinalIgnoreCase)) return string.IsNullOrEmpty(s) ? "—" : s!;
            if (string.IsNullOrEmpty(s)) return r ?? "—";
            if (string.IsNullOrEmpty(r)) return s!;
            return $"ист.: {s}; приём.: {r}";
        }
    }

    public string TimeText => Operation.Start > DateTime.MinValue ? Operation.Start.ToString("dd.MM HH:mm") : "—";
    public string StartFullText => Operation.Start > DateTime.MinValue ? Operation.Start.ToString("dd.MM.yyyy HH:mm:ss") : "—";
    public string EndText => Operation.End?.ToString("dd.MM HH:mm") ?? "не закрыта";
    public string EndFullText => Operation.End?.ToString("dd.MM.yyyy HH:mm:ss") ?? "не закрыта";
    public string DurationText
    {
        get
        {
            if (Operation.End is not { } end) return "—";
            var dur = end - Operation.Start;
            if (dur < TimeSpan.Zero) return "—";
            return dur.TotalDays >= 1
                ? $"{(int)dur.TotalDays} д {dur.Hours:00}:{dur.Minutes:00}"
                : $"{(int)dur.TotalHours:00}:{dur.Minutes:00}";
        }
    }

    public string SourceMassText => Operation.SourceMass.HasValue ? Num.Mass(Operation.SourceMass) : "—";
    public string ReceiverMassText => Operation.ReceiverMass.HasValue ? Num.Mass(Operation.ReceiverMass) : "—";
    public string DeltaText => Operation.Delta.HasValue ? Num.Signed(Operation.Delta, "+#,##0.000;-#,##0.000;0") : "—";
    public string DeltaPctText => Operation.DeltaPct.HasValue ? Num.Pct(Operation.DeltaPct) + " %" : "—";
    public double? SourceMassValue => Operation.SourceMass;
    public double? ReceiverMassValue => Operation.ReceiverMass;
    public double? DeltaPctValue => Operation.DeltaPct;

    // --- классификация ---
    public FindingSeverity Severity => Assessment.Severity;
    public string IssueLabel => Assessment.IssueLabel;
    public string LegacyIssue => Assessment.LegacyIssue;
    public bool IsAttention => Assessment.RequiresAttention;
    public bool IsCritical => Assessment.HasMissingMass || Assessment.HasZeroMass;
    public bool IsWarning => Assessment.HasImbalance;
    public bool IsNormal => !Assessment.HasAnyFlag;
    public bool HasImbalance => Assessment.HasImbalance;
    public bool HasMissing => Assessment.HasMissingMass;
    public bool HasZero => Assessment.HasZeroMass;
    public bool HasManual => Assessment.HasManualInput;
    public bool IsOpen => Assessment.IsOpen;
    public bool HasAnyFlag => Assessment.HasAnyFlag;
    public double Priority => Assessment.Priority;
    public string FlagsKey => Assessment.FlagsKey;
    public bool IsMarked => Mark >= 0;
    public string MarkAccessibleText => IsMarked ? $"Отметка: {Palette.Marks[Math.Clamp(Mark, 0, Palette.MarkCount - 1)].Name}" : "Без отметки";

    public string SearchText => string.Join('\u0001', Operation.SearchText, Assessment.IssueLabel, ProductText);

    /// <summary>Короткая подпись проблемных сторон для очереди/таблицы.</summary>
    public string MassPairText => $"ист. {SourceMassText} · приём. {ReceiverMassText}";

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}
