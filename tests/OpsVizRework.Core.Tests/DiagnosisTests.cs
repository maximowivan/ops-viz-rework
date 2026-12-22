using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Models;
using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Tests;

/// <summary>Ревью и регрессионные проверки логики IssueAnalyzer (lead-owned).</summary>
public class IssueAnalyzerTests
{
    private static Operation MassOp(
        double? source = 100, double? receiver = 100,
        double? manualSource = null, double? manualReceiver = null,
        bool open = false)
    {
        var start = new DateTime(2026, 12, 22, 9, 0, 0);
        return new Operation
        {
            SourceName = "Источник 1",
            ReceiverName = "Приёмник 1",
            Start = start,
            End = open ? null : start.AddHours(1),
            SourceMeasuredMass = source,
            ReceiverMeasuredMass = receiver,
            ManualSourceMass = manualSource,
            ManualReceiverMass = manualReceiver
        };
    }

    [Fact]
    public void Missing_mass_is_critical_and_labelled_for_each_side()
    {
        var onlySource = IssueAnalyzer.Analyze(MassOp(source: null, receiver: 100));
        Assert.Equal(IssueFlags.MissingMass, onlySource.Flags);
        Assert.True(onlySource.RequiresAttention);
        Assert.Equal(IssueAnalyzer.IssueMissing, onlySource.LegacyIssue);
        Assert.Equal("нет массы: источник", onlySource.IssueLabel);
        Assert.Equal(FindingSeverity.Critical, onlySource.Severity);
        Assert.Equal(1250, onlySource.Priority);
        var finding = Assert.Single(onlySource.Findings);
        Assert.Equal("mass.missing.source", finding.Code);
        Assert.Equal(FindingSeverity.Critical, finding.Severity);
        Assert.Equal("Нет массы: источник", finding.Title);
        Assert.Contains("источник", finding.Detail);
        Assert.False(string.IsNullOrWhiteSpace(finding.Recommendation));

        var onlyReceiver = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: null));
        Assert.Equal(IssueFlags.MissingMass, onlyReceiver.Flags);
        Assert.Equal("нет массы: приёмник", onlyReceiver.IssueLabel);
        // Формула приоритета: нет массы приёмника — 1000 + 300 (штраф за сторону-приёмник); источник — 1000 + 250.
        Assert.Equal(1300, onlyReceiver.Priority);
        var recFinding = Assert.Single(onlyReceiver.Findings);
        Assert.Equal("mass.missing.receiver", recFinding.Code);
        Assert.Equal("Нет массы: приёмник", recFinding.Title);

        var both = IssueAnalyzer.Analyze(MassOp(source: null, receiver: null));
        Assert.Equal(IssueFlags.MissingMass, both.Flags);
        Assert.False(both.HasZeroMass);
        Assert.False(both.HasImbalance);
        Assert.Equal("нет массы: обе стороны", both.IssueLabel);
        Assert.Equal("нет массы", both.LegacyIssue);
        Assert.Equal(1400, both.Priority);
        var bothFinding = Assert.Single(both.Findings);
        Assert.Equal("mass.missing.both", bothFinding.Code);
        Assert.Equal("Нет массы с обеих сторон", bothFinding.Title);
    }

    [Fact]
    public void Zero_mass_is_critical_and_never_an_imbalance()
    {
        var receiverZero = IssueAnalyzer.Analyze(MassOp(source: 210, receiver: 0));
        Assert.Equal(IssueFlags.ZeroMass, receiverZero.Flags);
        Assert.False(receiverZero.HasMissingMass);
        Assert.False(receiverZero.HasImbalance);
        Assert.True(receiverZero.RequiresAttention);
        Assert.Equal("нулевая масса", receiverZero.LegacyIssue);
        Assert.Equal("приёмник 0 т", receiverZero.IssueLabel);
        Assert.Equal(FindingSeverity.Critical, receiverZero.Severity);
        Assert.Equal(1300, receiverZero.Priority);
        var recFinding = Assert.Single(receiverZero.Findings);
        Assert.Equal("mass.zero.receiver", recFinding.Code);
        Assert.Equal(FindingSeverity.Critical, recFinding.Severity);
        Assert.Equal("Нулевая масса приёмника", recFinding.Title);
        // DeltaPct арифметически 100%, но разбалансом это не считается.
        Assert.Equal(100, receiverZero.Operation.DeltaPct!.Value, 6);

        var sourceZero = IssueAnalyzer.Analyze(MassOp(source: 0, receiver: 100));
        Assert.Equal(IssueFlags.ZeroMass, sourceZero.Flags);
        Assert.False(sourceZero.HasImbalance);
        Assert.Equal("источник 0 т", sourceZero.IssueLabel);
        Assert.Equal(1250, sourceZero.Priority);
        var srcFinding = Assert.Single(sourceZero.Findings);
        Assert.Equal("mass.zero.source", srcFinding.Code);
        Assert.Equal("Нулевая масса источника", srcFinding.Title);

        var bothZero = IssueAnalyzer.Analyze(MassOp(source: 0, receiver: 0));
        Assert.Equal(IssueFlags.ZeroMass, bothZero.Flags);
        Assert.False(bothZero.HasMissingMass);
        Assert.False(bothZero.HasImbalance);
        Assert.Equal("нули: обе стороны", bothZero.IssueLabel);
        Assert.Equal("нулевая масса", bothZero.LegacyIssue);
        Assert.Equal(1400, bothZero.Priority);
        var bothFinding = Assert.Single(bothZero.Findings);
        Assert.Equal("mass.zero.both", bothFinding.Code);
        Assert.Equal("Нулевые массы с обеих сторон", bothFinding.Title);
    }

    [Fact]
    public void Imbalance_is_strictly_above_threshold_for_positive_masses()
    {
        var over = IssueAnalyzer.Analyze(MassOp(source: 210, receiver: 196));
        Assert.Equal(IssueFlags.Imbalance, over.Flags);
        Assert.False(over.HasZeroMass);
        Assert.False(over.HasMissingMass);
        Assert.True(over.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, over.Severity);
        Assert.Equal(5.0, over.ThresholdPct);
        Assert.Equal(506.6667, over.Priority, 3);
        Assert.StartsWith("расхождение", over.LegacyIssue);
        Assert.Contains("6,7", over.LegacyIssue);
        Assert.Equal("Δ 6,7%", over.IssueLabel);
        var finding = Assert.Single(over.Findings);
        Assert.Equal("mass.imbalance", finding.Code);
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Расхождение масс 6,7%", finding.Title);
        Assert.Contains("приёмник меньше источника на 14 т", finding.Detail);
        Assert.Contains("Допуск 5%", finding.Detail);

        // Ровно 5% (95 / 100) — ещё не разбаланс: сравнение строгое.
        var boundary = IssueAnalyzer.Analyze(MassOp(source: 95, receiver: 100));
        Assert.Equal(IssueFlags.None, boundary.Flags);
        Assert.False(boundary.RequiresAttention);
        Assert.Equal("", boundary.LegacyIssue);
        Assert.Equal("", boundary.IssueLabel);
        Assert.Empty(boundary.Findings);
        Assert.Equal(0, boundary.Priority);

        // Чуть выше 5% (5,1%) — уже разбаланс.
        var justOver = IssueAnalyzer.Analyze(MassOp(source: 94.9, receiver: 100));
        Assert.Equal(IssueFlags.Imbalance, justOver.Flags);
        Assert.Contains("5,1", justOver.LegacyIssue);

        // Приёмник больше источника — тоже разбаланс.
        var receiverHigher = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 110));
        Assert.Equal(IssueFlags.Imbalance, receiverHigher.Flags);
        Assert.Contains("приёмник больше источника на 10 т", receiverHigher.Findings.Single().Detail);

        // Настраиваемый допуск: 7,4% при допуске 10% — не разбаланс, при 5% — разбаланс.
        Assert.False(IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 108), thresholdPct: 10).HasImbalance);
        Assert.True(IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 108), thresholdPct: 5).HasImbalance);
        Assert.True(IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 104), thresholdPct: 2).HasImbalance);

        // Некорректный допуск (NaN/отрицательный) приводится к 0 — тогда разбаланс любой ненулевой разницы.
        var nan = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 104), thresholdPct: double.NaN);
        Assert.Equal(0, nan.ThresholdPct);
        Assert.True(nan.HasImbalance);
        var negative = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 104), thresholdPct: -5);
        Assert.Equal(0, negative.ThresholdPct);
        Assert.True(negative.HasImbalance);
    }

    [Fact]
    public void Manual_input_replaces_measured_mass_only_when_positive()
    {
        var op = new Operation
        {
            SourceName = "Источник 1", ReceiverName = "Приёмник 1",
            Start = new DateTime(2026, 12, 22, 9, 0, 0), End = new DateTime(2026, 12, 22, 10, 0, 0),
            SourceMeasuredMass = 70, ManualSourceMass = 75,
            ReceiverMeasuredMass = 75, ManualReceiverMass = null
        };
        Assert.Equal(75, op.SourceMass);
        Assert.Equal(75, op.ReceiverMass);
        Assert.Equal(70, op.SourceMeasuredMass);
        Assert.True(op.HasManualSource);
        Assert.False(op.HasManualReceiver);
        Assert.True(op.HasManualInput);
        Assert.Equal(75, op.AppliedManualSourceMass);
        Assert.Null(op.AppliedManualReceiverMass);
        Assert.Equal(0, op.Delta);

        var assessment = IssueAnalyzer.Analyze(op);
        Assert.Equal(IssueFlags.ManualInput, assessment.Flags);
        Assert.False(assessment.RequiresAttention);
        Assert.Equal("ручной ввод", assessment.IssueLabel);
        Assert.Equal("", assessment.LegacyIssue);
        Assert.Equal(FindingSeverity.Info, assessment.Severity);
        Assert.Equal(20, assessment.Priority);
        var finding = Assert.Single(assessment.Findings);
        Assert.Equal("mass.manual", finding.Code);
        Assert.Equal(FindingSeverity.Info, finding.Severity);
        Assert.Equal("Ручной ввод массы", finding.Title);
        Assert.Contains("источник: вручную 75 т (приборная 70 т)", finding.Detail);
        Assert.DoesNotContain("приёмник:", finding.Detail);

        // Ноль и отрицательный ручной ввод не применяются: эффективная масса = приборная (70 и 75).
        var zeroManual = new Operation
        {
            Start = op.Start, End = op.End,
            SourceMeasuredMass = 70, ManualSourceMass = 0,
            ReceiverMeasuredMass = 75, ManualReceiverMass = -1
        };
        Assert.Equal(70, zeroManual.SourceMass);
        Assert.Equal(75, zeroManual.ReceiverMass);
        Assert.False(zeroManual.HasManualSource);
        Assert.False(zeroManual.HasManualReceiver);
        Assert.False(zeroManual.HasManualInput);
        // Ручной ввод не применён, поэтому флага ManualInput нет; эффективные массы 70 и 75 дают разбаланс 6,67%.
        var zeroManualAssessment = IssueAnalyzer.Analyze(zeroManual);
        Assert.Equal(IssueFlags.Imbalance, zeroManualAssessment.Flags);
        Assert.Equal("Δ 6,7%", zeroManualAssessment.IssueLabel);
        Assert.Equal(FindingSeverity.Warning, zeroManualAssessment.Severity);
        Assert.Equal(506.6667, zeroManualAssessment.Priority, 3);
    }

    [Fact]
    public void Open_flag_combines_with_other_flags_and_priorities()
    {
        var openHealthy = IssueAnalyzer.Analyze(MassOp(open: true));
        Assert.Equal(IssueFlags.OpenOperation, openHealthy.Flags);
        Assert.Equal("не закрыта", openHealthy.IssueLabel);
        Assert.Equal(FindingSeverity.Info, openHealthy.Severity);
        Assert.Equal(10, openHealthy.Priority);
        var openFinding = Assert.Single(openHealthy.Findings);
        Assert.Equal("operation.open", openFinding.Code);
        Assert.Equal("Операция не закрыта", openFinding.Title);
        Assert.Contains("время окончания отсутствует", openFinding.Detail);

        var openImbalance = IssueAnalyzer.Analyze(MassOp(source: 210, receiver: 196, open: true));
        Assert.Equal(IssueFlags.Imbalance | IssueFlags.OpenOperation, openImbalance.Flags);
        Assert.Equal("Δ 6,7% · не закрыта", openImbalance.IssueLabel);
        Assert.Equal(FindingSeverity.Warning, openImbalance.Severity);
        Assert.Equal(506.6667, openImbalance.Priority, 3);
        Assert.Equal(new[] { "mass.imbalance", "operation.open" }, openImbalance.Findings.Select(f => f.Code));

        // Ручной ввод 90 при приёмнике 100: эффективные массы 90 и 100 дают разбаланс 10% вместе с ручным вводом и незакрытостью.
        var openManual = IssueAnalyzer.Analyze(MassOp(manualSource: 90, open: true));
        Assert.Equal(IssueFlags.Imbalance | IssueFlags.ManualInput | IssueFlags.OpenOperation, openManual.Flags);
        Assert.Equal("Δ 10% · ручной ввод · не закрыта", openManual.IssueLabel);
        Assert.Equal(FindingSeverity.Warning, openManual.Severity);
        Assert.Equal(510, openManual.Priority);
        Assert.Equal(new[] { "mass.imbalance", "mass.manual", "operation.open" }, openManual.Findings.Select(f => f.Code));

        // Ручной ввод без разбаланса (75/75 при приборных 70/75) — только ручной ввод: приоритет 20.
        var balancedManual = IssueAnalyzer.Analyze(MassOp(source: 70, receiver: 75, manualSource: 75));
        Assert.Equal(IssueFlags.ManualInput, balancedManual.Flags);
        Assert.Equal("ручной ввод", balancedManual.IssueLabel);
        Assert.Equal(FindingSeverity.Info, balancedManual.Severity);
        Assert.Equal(20, balancedManual.Priority);

        // Нули важнее незакрытости: Severity остаётся Critical.
        var openZero = IssueAnalyzer.Analyze(MassOp(source: 0, receiver: 100, open: true));
        Assert.Equal(IssueFlags.ZeroMass | IssueFlags.OpenOperation, openZero.Flags);
        Assert.Equal(FindingSeverity.Critical, openZero.Severity);
        Assert.Equal(1250, openZero.Priority);
    }

    [Fact]
    public void Healthy_operation_has_no_flags_findings_or_attention()
    {
        var assessment = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 100));
        Assert.Equal(IssueFlags.None, assessment.Flags);
        Assert.False(assessment.HasAnyFlag);
        Assert.False(assessment.RequiresAttention);
        Assert.Empty(assessment.Findings);
        Assert.Equal("", assessment.IssueLabel);
        Assert.Equal("", assessment.LegacyIssue);
        Assert.Equal("", assessment.FlagsKey);
        Assert.Equal(FindingSeverity.Info, assessment.Severity);
        Assert.Equal(0, assessment.Priority);
        Assert.Equal("", IssueAnalyzer.LegacyIssueFor(assessment.Operation));
    }

    [Fact]
    public void Within_tolerance_positive_masses_are_healthy_not_imbalance()
    {
        // 100 → 104: 4% при допуске 5%.
        var assessment = IssueAnalyzer.Analyze(MassOp(source: 100, receiver: 104));
        Assert.Equal(IssueFlags.None, assessment.Flags);
        Assert.False(assessment.RequiresAttention);
        Assert.Empty(assessment.Findings);
    }
}

/// <summary>Ревью семантики тегов: направление, сброс сумматора, тип по имени.</summary>
public class TagSemanticsTests
{
    [Theory]
    [InlineData("DEMO:1140:M_R5:L", TagKind.TankMass)]
    [InlineData("M_R5:L", TagKind.TankMass)]
    [InlineData("m_r5:l", TagKind.TankMass)]
    [InlineData("DEMO:1150:MASS_R6", TagKind.TankMass)]
    // Реальные теги массы резервуара из выгрузки «Просмотр операций_v5 — копия.xlsm».
    [InlineData("751:M_E9:O", TagKind.TankMass)]
    [InlineData("719:M_R22:O", TagKind.TankMass)]
    [InlineData("NPZ:M_LINEREZ_NEFT:L", TagKind.TankMass)]
    [InlineData("718:M_R23:C", TagKind.TankMass)]
    [InlineData("DEMO:1160:M_LEVEL_R7", TagKind.Level)]
    [InlineData("УРОВЕНЬ_Резервуар_1", TagKind.Level)]
    [InlineData("DEMO:1130:Q_BENZIN_OUT_SUM:T", TagKind.Totalizer)]
    [InlineData("Q_SRC_TOT:T", TagKind.Totalizer)]
    [InlineData("q_out_sum:t", TagKind.Totalizer)]
    [InlineData("N449:Q_BENZ_KK_V_E7101_VX_DAY:T", TagKind.Totalizer)]
    [InlineData("1210:Q_GAZ_KOMP_VN_DAY:C", TagKind.Totalizer)]
    [InlineData("TOTAL_OUT", TagKind.Totalizer)]
    [InlineData("P_TEMP_1", TagKind.Unknown)]
    [InlineData("265:P_DAVLENIE_1:T", TagKind.Unknown)]
    [InlineData("269:Q_INSTANT_FLOW:T", TagKind.Unknown)]
    [InlineData("MASSFLOW_1", TagKind.Unknown)]
    [InlineData("TEMP_123", TagKind.Unknown)]
    [InlineData("  ", TagKind.Unknown)]
    [InlineData("", TagKind.Unknown)]
    [InlineData(null, TagKind.Unknown)]
    public void Infer_uses_documented_name_markers(string? tag, TagKind expected)
    {
        Assert.Equal(expected, TagSemantics.Infer(tag));
    }

    [Fact]
    public void Kind_labels_are_human_readable_and_distinct()
    {
        Assert.Equal("суточный сумматор", TagSemantics.KindLabel(TagKind.Totalizer));
        Assert.Equal("масса резервуара", TagSemantics.KindLabel(TagKind.TankMass));
        Assert.Equal("уровень резервуара", TagSemantics.KindLabel(TagKind.Level));
        Assert.Equal("другой тег", TagSemantics.KindLabel(TagKind.Unknown));
        Assert.Equal("сумматор", TagSemantics.KindShort(TagKind.Totalizer));
        Assert.Equal("масса резервуара", TagSemantics.KindShort(TagKind.TankMass));
        Assert.Equal("уровень", TagSemantics.KindShort(TagKind.Level));
        Assert.Equal("прочий тег", TagSemantics.KindShort(TagKind.Unknown));
        // Исторический алиас Inventory указывает на тот же вид, что TankMass.
        Assert.Equal(TagKind.TankMass, TagKind.Inventory);
    }

    [Fact]
    public void Totalizer_growth_is_valid_and_drop_suspected_as_reset()
    {
        var growth = TagSemantics.Evaluate(350, 546, TagKind.Totalizer, Side.Source);
        Assert.Equal(196, growth.SignedDelta);
        Assert.Equal(196, growth.ExpectedPositiveDelta);
        Assert.Equal(TagKind.Totalizer, growth.Kind);
        Assert.True(growth.DirectionKnown);
        Assert.False(growth.ResetSuspected);
        Assert.False(growth.DirectionAnomaly);

        var drop = TagSemantics.Evaluate(350, 196, TagKind.Totalizer, Side.Receiver);
        Assert.Equal(-154, drop.SignedDelta);
        Assert.Null(drop.ExpectedPositiveDelta);
        Assert.True(drop.ResetSuspected);
        Assert.False(drop.DirectionAnomaly);
        Assert.True(drop.DirectionKnown);

        var flat = TagSemantics.Evaluate(350, 350, TagKind.Totalizer, Side.Source);
        Assert.Equal(0, flat.SignedDelta);
        Assert.Equal(0, flat.ExpectedPositiveDelta);
        Assert.False(flat.ResetSuspected);
        Assert.False(flat.DirectionAnomaly);
    }

    [Fact]
    public void Totalizer_small_drop_within_noise_tolerance_is_not_a_reset()
    {
        // start=1000 → допуск 0.01..1.0; снижение на 0.5 меньше допуска.
        var noise = TagSemantics.Evaluate(1000, 999.5, TagKind.Totalizer, Side.Source);
        Assert.Equal(-0.5, noise.SignedDelta, 9);
        Assert.False(noise.ResetSuspected);
        Assert.Equal(0, noise.ExpectedPositiveDelta);
        Assert.False(noise.DirectionAnomaly);

        // Снижение на 1.5 уже больше допуска — сброс.
        var reset = TagSemantics.Evaluate(1000, 998.5, TagKind.Totalizer, Side.Source);
        Assert.True(reset.ResetSuspected);
        Assert.Null(reset.ExpectedPositiveDelta);
    }

    [Fact]
    public void Inventory_decrease_for_source_and_growth_for_receiver_are_valid()
    {
        var sourceDrop = TagSemantics.Evaluate(500, 320, TagKind.Inventory, Side.Source);
        Assert.Equal(-180, sourceDrop.SignedDelta);
        Assert.Equal(180, sourceDrop.ExpectedPositiveDelta);
        Assert.True(sourceDrop.DirectionKnown);
        Assert.False(sourceDrop.ResetSuspected);
        Assert.False(sourceDrop.DirectionAnomaly);

        var receiverGrowth = TagSemantics.Evaluate(300, 480, TagKind.Inventory, Side.Receiver);
        Assert.Equal(180, receiverGrowth.SignedDelta);
        Assert.Equal(180, receiverGrowth.ExpectedPositiveDelta);
        Assert.False(receiverGrowth.DirectionAnomaly);
    }

    [Fact]
    public void Inventory_change_in_the_wrong_direction_is_a_direction_anomaly()
    {
        // Источник-резервуар вырос при откачке.
        var sourceGrowth = TagSemantics.Evaluate(320, 500, TagKind.Inventory, Side.Source);
        Assert.Equal(180, sourceGrowth.SignedDelta);
        Assert.Equal(0, sourceGrowth.ExpectedPositiveDelta);
        Assert.True(sourceGrowth.DirectionAnomaly);
        Assert.False(sourceGrowth.ResetSuspected);

        // Приёмник-резервуар снизился при приходе.
        var receiverDrop = TagSemantics.Evaluate(480, 300, TagKind.Inventory, Side.Receiver);
        Assert.Equal(-180, receiverDrop.SignedDelta);
        Assert.Equal(0, receiverDrop.ExpectedPositiveDelta);
        Assert.True(receiverDrop.DirectionAnomaly);
        Assert.False(receiverDrop.ResetSuspected);
    }

    [Fact]
    public void Unknown_kind_compares_by_absolute_change_and_never_flags_direction()
    {
        var falling = TagSemantics.Evaluate(100, 80, TagKind.Unknown, Side.Source);
        Assert.Equal(-20, falling.SignedDelta);
        Assert.Equal(20, falling.ExpectedPositiveDelta);
        Assert.False(falling.DirectionKnown);
        Assert.False(falling.ResetSuspected);
        Assert.False(falling.DirectionAnomaly);

        var rising = TagSemantics.Evaluate(80, 100, TagKind.Unknown, Side.Receiver);
        Assert.Equal(20, rising.SignedDelta);
        Assert.Equal(20, rising.ExpectedPositiveDelta);
        Assert.False(rising.DirectionKnown);
        Assert.False(rising.DirectionAnomaly);

        var flat = TagSemantics.Evaluate(100, 100, TagKind.Unknown, Side.Source);
        Assert.Equal(0, flat.ExpectedPositiveDelta);
        Assert.False(flat.ResetSuspected);
        Assert.False(flat.DirectionAnomaly);
    }

    [Fact]
    public void Tag_overload_infers_kind_and_convenience_reset_uses_source_inventory_semantics()
    {
        var reset = TagSemantics.Evaluate(350, 196, "Q_SRC_SUM:T", Side.Source);
        Assert.Equal(TagKind.Totalizer, reset.Kind);
        Assert.True(reset.ResetSuspected);

        var inventorySource = TagSemantics.Evaluate(500, 320, "DEMO:1140:M_R5:L", Side.Source);
        Assert.Equal(TagKind.Inventory, inventorySource.Kind);
        Assert.Equal(180, inventorySource.ExpectedPositiveDelta);
        Assert.False(inventorySource.DirectionAnomaly);

        var inventoryReceiver = TagSemantics.Evaluate(300, 480, "DEMO:1140:M_R5:L", Side.Receiver);
        Assert.Equal(180, inventoryReceiver.ExpectedPositiveDelta);
        Assert.False(inventoryReceiver.DirectionAnomaly);

        Assert.True(TagSemantics.ResetSuspected(350, 196, "Q_SRC_SUM:T"));
        Assert.False(TagSemantics.ResetSuspected(500, 320, "M_R5:L"));   // запас законно снижается
        Assert.False(TagSemantics.ResetSuspected(300, 480, "M_R5:L"));   // рост запаса — не сброс
        Assert.False(TagSemantics.ResetSuspected(350, 196, null));       // тип не определён
    }
}

/// <summary>Ревью DiagnosisBuilder: подтверждение масс тегами, сброс, устаревание, ручной ввод, вердикты.</summary>
public class DiagnosisBuilderTests
{
    private const string SrcTag = "Q_SRC_SUM:T";
    private const string RcvTag = "Q_DST_SUM:T";
    private static readonly DateTime Start = new(2026, 12, 22, 9, 0, 0);
    private static readonly DateTime End = Start.AddHours(1);
    private static readonly DateTime Processed = Start.AddHours(9);

    private static Operation Make(
        double? sourceMeasured = 100, double? receiverMeasured = 100,
        double? manualSource = null, double? manualReceiver = null,
        string? sourceTag = SrcTag, string? receiverTag = RcvTag,
        bool open = false, DateTime? end = null, string? uid = "UID-1", int row = 1) => new()
        {
            RowNumber = row,
            Uid = uid,
            SourceName = "Резервуар Р-5",
            ReceiverName = "Установка 5",
            SourceProduct = "Бензин",
            ReceiverProduct = "Бензин",
            Start = Start,
            End = open ? null : (end ?? End),
            SourceMeasuredMass = sourceMeasured,
            ReceiverMeasuredMass = receiverMeasured,
            ManualSourceMass = manualSource,
            ManualReceiverMass = manualReceiver,
            SourceTag = sourceTag,
            ReceiverTag = receiverTag
        };

    private static PiReading R(string tag, DateTime requested, double? value, DateTime? archive = null, string? error = null) =>
        new()
        {
            Tag = tag,
            RequestedAt = requested,
            Value = value,
            ArchiveTime = archive ?? requested,
            Error = error
        };

    private static PiReadCache Cache(params PiReading[] readings)
    {
        var cache = new PiReadCache();
        cache.PutRange(readings);
        return cache;
    }

    private static OperationDiagnosis Diagnose(Operation op, PiReadCache? cache = null, TagContext? context = null,
        DiagnosisOptions? options = null, DateTime? processedAt = null) =>
        DiagnosisBuilder.Build(op, readings: cache, tagContext: context, processedAt: processedAt ?? Processed, options: options);

    private static string[] Codes(OperationDiagnosis diagnosis) =>
        diagnosis.Findings.Select(f => f.Code).ToArray();

    [Fact]
    public void Healthy_totalizer_operation_is_confirmed_on_both_sides()
    {
        var op = Make(100, 100);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600),
            R(RcvTag, Start, 300), R(RcvTag, End, 400));

        var d = Diagnose(op, cache);

        Assert.Same(op, d.Operation);
        Assert.Same(TagContext.Empty, d.TagContext);
        Assert.Equal(Processed, d.ProcessedAt);
        Assert.Equal(5.0, d.Options.ThresholdPct);
        Assert.Equal(TimeSpan.FromMinutes(15), d.Options.StaleAfter);
        Assert.False(d.RequiresAttention);
        Assert.False(d.HasAlarm);
        Assert.True(d.HasPiReadings);
        Assert.True(d.HasPiValues);
        Assert.Equal(FindingSeverity.Info, d.Severity);

        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", d.Verdict);
        Assert.Equal("Действий не требуется.", d.NextStep);

        foreach (var side in new[] { d.Source, d.Receiver })
        {
            Assert.Equal(SideTagState.Confirmed, side.State);
            Assert.True(side.ConfirmedByTag);
            Assert.Equal(100, side.Mass);
            Assert.Equal(100, side.ExpectedTagDelta);
            Assert.Equal(100, side.SignedTagDelta);
            Assert.Equal(0, side.MassMinusExpected);
            Assert.Equal(0, side.DifferencePct);
            Assert.Equal(TagKind.Totalizer, side.TagKind);
            Assert.Equal("суточный сумматор", side.TagKindLabel);
            Assert.Equal("подтверждается тегом", side.StatusLabel);
            Assert.False(side.IsStale);
            Assert.True(side.HasTag);
            Assert.False(side.HasManual);
            Assert.True(side.HasReadings);
            Assert.True(side.HasValues);
            Assert.Equal(Start, side.StartMoment);
            Assert.Equal(End, side.EndMoment);
        }
        Assert.Equal(500, d.Source.StartReading!.Value);
        Assert.Equal(600, d.Source.EndReading!.Value);
        Assert.Equal(300, d.Receiver.StartReading!.Value);
        Assert.Equal(400, d.Receiver.EndReading!.Value);

        Assert.Equal(new[] { "tag.confirmed.source", "tag.confirmed.receiver" }, Codes(d));
        Assert.All(d.Findings, f => Assert.Equal(FindingSeverity.Success, f.Severity));
        Assert.Equal("Масса источника подтверждается тегом", d.Source.Findings.Single().Title);
        Assert.Contains("прирост сумматора", d.Source.Findings.Single().Detail);
        Assert.Equal("Масса приёмника подтверждается тегом", d.Receiver.Findings.Single().Title);
    }

    [Fact]
    public void Inventory_source_decrease_confirms_mass_without_false_mismatch()
    {
        // Ключевой предметный случай: тег массы/запаса в резервуаре при откачке уменьшается (500 → 320),
        // а масса операции положительна (180 т). Это подтверждение, а не расхождение.
        var op = Make(180, 180,
            sourceTag: "DEMO:1140:M_R5:L",
            receiverTag: "DEMO:1130:Q_BENZIN_OUT_SUM:T");
        var cache = Cache(
            R("DEMO:1140:M_R5:L", Start, 500), R("DEMO:1140:M_R5:L", End, 320),
            R("DEMO:1130:Q_BENZIN_OUT_SUM:T", Start, 200), R("DEMO:1130:Q_BENZIN_OUT_SUM:T", End, 380));

        var d = Diagnose(op, cache);

        Assert.Equal(TagKind.TankMass, d.Source.TagKind);
        Assert.Equal("масса резервуара", d.Source.TagKindLabel);
        Assert.Equal(-180, d.Source.SignedTagDelta);
        Assert.Equal(180, d.Source.ExpectedTagDelta);
        Assert.Equal(0, d.Source.MassMinusExpected);
        Assert.Equal(SideTagState.Confirmed, d.Source.State);
        Assert.True(d.Source.ConfirmedByTag);
        Assert.Equal(0, d.Source.DifferencePct);
        var finding = d.Source.Findings.Single();
        Assert.Equal("tag.confirmed.source", finding.Code);
        Assert.Equal(FindingSeverity.Success, finding.Severity);
        Assert.Contains("снижение массы резервуара", finding.Detail);

        Assert.Equal(TagKind.Totalizer, d.Receiver.TagKind);
        Assert.Equal(SideTagState.Confirmed, d.Receiver.State);
        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", d.Verdict);
        Assert.DoesNotContain(d.Findings, f => f.Severity >= FindingSeverity.Warning);
    }

    [Fact]
    public void Inventory_growth_at_source_is_a_direction_anomaly_reported_in_verdict()
    {
        var op = Make(100, 100, sourceTag: "M_R5:L", receiverTag: RcvTag);
        var cache = Cache(
            R("M_R5:L", Start, 300), R("M_R5:L", End, 420),   // запас вырос на 120 при откачке
            R(RcvTag, Start, 300), R(RcvTag, End, 400));    // приёмник подтверждает 100 т

        var d = Diagnose(op, cache);

        Assert.Equal(TagKind.Inventory, d.Source.TagKind);
        Assert.Equal(SideTagState.DirectionAnomaly, d.Source.State);
        Assert.Null(d.Source.ConfirmedByTag);
        Assert.Equal(120, d.Source.SignedTagDelta);
        Assert.Null(d.Source.ExpectedTagDelta);
        Assert.Null(d.Source.MassMinusExpected);
        Assert.Equal("направление тега не то", d.Source.StatusLabel);
        var finding = d.Source.Findings.Single();
        Assert.Equal("tag.direction.source", finding.Code);
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Тег источника изменился не в ту сторону", finding.Title);
        Assert.Contains("ожидается снижение при откачке", finding.Detail);

        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.True(d.HasAlarm);
        Assert.False(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.StartsWith("Массы в допуске, но есть замечания по тегам:", d.Verdict);
        Assert.Contains("источник: тег изменился в неожиданную сторону", d.Verdict);
        Assert.StartsWith("Проверить, тот ли тег привязан к стороне", d.NextStep);
    }

    [Fact]
    public void Zero_receiver_with_unchanged_tag_and_confirmed_source()
    {
        var op = Make(210, 0);
        var cache = Cache(
            R(SrcTag, Start, 1000), R(SrcTag, End, 1210),   // источник подтверждает 210 т
            R(RcvTag, Start, 500), R(RcvTag, End, 500));     // приёмник: тег не менялся

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.ZeroMass, d.Assessment.Flags);
        Assert.False(d.Assessment.HasImbalance);
        Assert.Equal("приёмник 0 т", d.Assessment.IssueLabel);
        Assert.True(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Critical, d.Severity);

        Assert.Equal(SideTagState.Confirmed, d.Source.State);
        Assert.Equal(210, d.Source.ExpectedTagDelta);
        Assert.True(d.Source.ConfirmedByTag);
        Assert.Equal(SideTagState.TagUnchanged, d.Receiver.State);
        Assert.Equal(0, d.Receiver.ExpectedTagDelta);
        Assert.Equal(0, d.Receiver.SignedTagDelta);
        Assert.False(d.Receiver.IsStale);

        Assert.StartsWith("Нулевая масса приёмника:", d.Verdict);
        Assert.Contains("тег не менялся", d.Verdict);
        Assert.Contains("источник подтверждается тегом", d.Verdict);
        Assert.StartsWith("Проверить, была ли фактическая перекачка", d.NextStep);

        Assert.Equal(
            new[] { "mass.zero.receiver", "tag.confirmed.source", "tag.unchanged.receiver" },
            Codes(d));
        var unchanged = d.Findings.Single(f => f.Code == "tag.unchanged.receiver");
        Assert.Equal(FindingSeverity.Warning, unchanged.Severity);
        Assert.Equal("Тег приёмника не менялся за операцию", unchanged.Title);
        Assert.Contains("Прибор не зафиксировал изменения", unchanged.Detail);
        // Для нулевой массы рекомендация — проверить фактическую перекачку/обновление тега/закрытие операции.
        Assert.Contains("Проверить, была ли фактическая перекачка; обновляется ли тег/архив; корректно ли закрыта операция.", unchanged.Recommendation!);
        Assert.True(d.HasAlarm);
    }

    [Fact]
    public void Both_zero_masses_with_unchanged_tags_are_critical()
    {
        var op = Make(0, 0);
        var cache = Cache(
            R(SrcTag, Start, 100), R(SrcTag, End, 100),
            R(RcvTag, Start, 200), R(RcvTag, End, 200));

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.ZeroMass, d.Assessment.Flags);
        Assert.Equal("нули: обе стороны", d.Assessment.IssueLabel);
        Assert.True(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Critical, d.Severity);
        Assert.Equal(SideTagState.TagUnchanged, d.Source.State);
        Assert.Equal(SideTagState.TagUnchanged, d.Receiver.State);
        Assert.Equal(0, d.Source.ExpectedTagDelta);
        Assert.Equal(0, d.Receiver.ExpectedTagDelta);

        Assert.StartsWith("Обе массы нулевые:", d.Verdict);
        Assert.Contains("источник — тег не менялся — прибор не зафиксировал изменение", d.Verdict);
        Assert.Contains("приёмник — тег не менялся — прибор не зафиксировал изменение", d.Verdict);
        Assert.StartsWith("Проверить, была ли фактическая перекачка", d.NextStep);
        Assert.Contains("сверить аудит", d.NextStep);

        Assert.Equal(
            new[] { "mass.zero.both", "tag.unchanged.source", "tag.unchanged.receiver" },
            Codes(d));
        Assert.DoesNotContain(d.Findings, f => f.Code.StartsWith("tag.confirmed", StringComparison.Ordinal));
        Assert.Equal(FindingSeverity.Critical, d.Findings[0].Severity);
    }

    [Fact]
    public void Zero_receiver_with_tag_consumption_is_reported_as_unaccounted()
    {
        var op = Make(50, 0);
        var cache = Cache(
            R(SrcTag, Start, 100), R(SrcTag, End, 150),      // источник подтверждает 50 т
            R(RcvTag, Start, 10), R(RcvTag, End, 30));       // по тегу приёмника расход 20 т при массе 0

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.ZeroMass, d.Assessment.Flags);
        Assert.False(d.Assessment.HasImbalance);
        Assert.Equal(SideTagState.Confirmed, d.Source.State);
        Assert.True(d.Source.ConfirmedByTag);

        Assert.Equal(SideTagState.Inconsistent, d.Receiver.State);
        Assert.False(d.Receiver.ConfirmedByTag);
        Assert.Equal(20, d.Receiver.SignedTagDelta);
        Assert.Equal(20, d.Receiver.ExpectedTagDelta);
        Assert.Equal(-20, d.Receiver.MassMinusExpected);
        Assert.Equal(100, d.Receiver.DifferencePct);
        Assert.Equal("по тегу есть расход, масса 0", d.Receiver.StatusLabel);
        Assert.Equal("Масса стороны = 0 т, но тег изменился на +20 т.", d.Receiver.StatusDetail);
        Assert.False(d.Receiver.IsStale);

        var finding = d.Receiver.Findings.Single(f => f.Code == "tag.unaccounted.receiver");
        Assert.Equal(FindingSeverity.Critical, finding.Severity);
        Assert.Equal("По тегу приёмника расход есть, а масса стороны = 0", finding.Title);
        Assert.Contains("расход не учтён в массе", finding.Detail);
        Assert.Contains("масса в I-OMS занижена", finding.Recommendation!);

        Assert.StartsWith("Нулевая масса приёмника:", d.Verdict);
        Assert.Contains("по тегу есть расход (Δ +20 т), но масса стороны 0 — расход не учтён", d.Verdict);
        Assert.Contains("источник подтверждается тегом", d.Verdict);
        Assert.Contains("масса в I-OMS занижена", d.NextStep);
        Assert.Equal(FindingSeverity.Critical, d.Severity);
    }

    [Fact]
    public void Imbalance_confirmed_by_both_tags_is_explained_as_measurement_divergence()
    {
        var op = Make(210, 196);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 710),      // +210 = массе источника
            R(RcvTag, Start, 300), R(RcvTag, End, 496));     // +196 = массе приёмника

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.Imbalance, d.Assessment.Flags);
        Assert.True(d.HasImbalance);
        Assert.True(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.Contains("6,7", d.Assessment.LegacyIssue);
        Assert.Equal("Δ 6,7%", d.Assessment.IssueLabel);

        Assert.True(d.Source.ConfirmedByTag);
        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.Equal(210, d.Source.ExpectedTagDelta);
        Assert.Equal(196, d.Receiver.ExpectedTagDelta);
        Assert.Equal(0, d.Source.MassMinusExpected);
        Assert.Equal(0, d.Receiver.MassMinusExpected);

        Assert.StartsWith("Расхождение 14 т (6,7%): приёмник меньше источника", d.Verdict);
        Assert.Contains("Обе массы подтверждаются тегами", d.Verdict);
        Assert.Contains("расхождение измерений или фактические потери", d.Verdict);
        Assert.Contains("Проверить погрешность приборов и фактические потери", d.NextStep);
        Assert.Contains("не нужно", d.NextStep);

        Assert.Equal(
            new[] { "mass.imbalance", "tag.confirmed.source", "tag.confirmed.receiver", "imbalance.confirmed" },
            Codes(d));
        var confirmed = d.Findings.Single(f => f.Code == "imbalance.confirmed");
        Assert.Equal(FindingSeverity.Warning, confirmed.Severity);
        Assert.Equal("Расхождение подтверждается приборами с обеих сторон", confirmed.Title);
        Assert.Contains("масса 210 т ≈ Δ тега +210 т", confirmed.Detail);
        Assert.Contains("масса 196 т ≈ Δ тега +196 т", confirmed.Detail);
        Assert.Contains("Расхождение 14 т (6,7%)", confirmed.Detail);
        Assert.Contains("фактические потери", confirmed.Detail);
        Assert.NotNull(confirmed.Recommendation);
    }

    [Fact]
    public void Imbalance_with_unconfirmed_receiver_points_to_receiver_side()
    {
        var op = Make(120, 104);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 620),        // +120 = массе источника
            R(RcvTag, Start, 200), R(RcvTag, End, 311.5));     // +111,5 при массе 104 т → расхождение 7,5 т

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.Imbalance, d.Assessment.Flags);
        Assert.True(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, d.Severity);

        Assert.True(d.Source.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, d.Source.State);
        Assert.Equal(SideTagState.Inconsistent, d.Receiver.State);
        Assert.False(d.Receiver.ConfirmedByTag);
        Assert.Equal(111.5, d.Receiver.ExpectedTagDelta);
        Assert.Equal(111.5, d.Receiver.SignedTagDelta);
        Assert.Equal(-7.5, d.Receiver.MassMinusExpected);
        Assert.InRange(d.Receiver.DifferencePct!.Value, 6.72, 6.73);
        Assert.Equal("масса не подтверждается тегом", d.Receiver.StatusLabel);
        Assert.Equal("Масса 104 т, ожидаемое изменение тега +111,5 т; разница -7,5 т (6,7%).", d.Receiver.StatusDetail);
        Assert.Contains("разница -7,5 т", d.Receiver.StatusDetail);

        Assert.StartsWith("Расхождение 16 т (13,3%): приёмник меньше источника", d.Verdict);
        Assert.Contains("Сторона приёмника не подтверждается тегом", d.Verdict);
        Assert.Contains("Источник тегом подтверждается", d.Verdict);
        Assert.DoesNotContain("Обе массы подтверждаются тегами", d.Verdict);
        Assert.StartsWith("Сверить массу неподтверждённой стороны с Δ её тега", d.NextStep);

        Assert.Equal(
            new[] { "mass.imbalance", "tag.confirmed.source", "tag.mismatch.receiver" },
            Codes(d));
        Assert.DoesNotContain(d.Findings, f => f.Code == "imbalance.confirmed");
        var mismatch = d.Findings.Single(f => f.Code == "tag.mismatch.receiver");
        Assert.Equal(FindingSeverity.Warning, mismatch.Severity);
        Assert.Equal("Масса приёмника не подтверждается тегом", mismatch.Title);
        // diff = масса − ожидаемое Δ = 104 − 111,5 = −7,5 → знак сохраняется.
        Assert.Contains("Разница -7,5 т (6,7%)", mismatch.Detail);
    }

    [Fact]
    public void Reset_suspected_when_totalizer_drops_is_warned_and_not_used_as_delta()
    {
        var op = Make(196, 196);
        var cache = Cache(
            R(SrcTag, Start, 350), R(SrcTag, End, 196),      // снижение 350 → 196: сброс/обнуление
            R(RcvTag, Start, 300), R(RcvTag, End, 496));     // приёмник подтверждает 196 т

        var d = Diagnose(op, cache);

        Assert.Equal(IssueFlags.None, d.Assessment.Flags);
        Assert.False(d.RequiresAttention);
        Assert.True(d.HasAlarm);
        Assert.Equal(FindingSeverity.Warning, d.Severity);

        Assert.Equal(SideTagState.ResetSuspected, d.Source.State);
        Assert.True(d.Source.IsResetSuspected);
        Assert.Null(d.Source.ConfirmedByTag);
        Assert.Equal(-154, d.Source.SignedTagDelta);
        Assert.Null(d.Source.ExpectedTagDelta);
        Assert.Null(d.Source.MassMinusExpected);
        Assert.Equal("сброс сумматора", d.Source.StatusLabel);
        Assert.Contains("Показания снизились", d.Source.StatusDetail);
        Assert.Contains("Арифметическая Δ тега недействительна", d.Source.StatusDetail);

        var finding = d.Source.Findings.Single(f => f.Code == "tag.reset.source");
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Подозрение на сброс/обнуление сумматора", finding.Title);
        Assert.Contains("Показания сумматора снизились", finding.Detail);
        Assert.Contains("вероятен сброс или обнуление", finding.Detail);
        Assert.Contains("арифметическую Δ не использовать", finding.Recommendation!);

        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.Equal(SideTagState.Confirmed, d.Receiver.State);

        Assert.StartsWith("Массы в допуске, но есть замечания по тегам:", d.Verdict);
        Assert.Contains("источник: на теге возможен сброс/обнуление сумматора — Δ недостоверна", d.Verdict);
        Assert.StartsWith("Проверить сброс/обнуление сумматора в тренде", d.NextStep);
        Assert.Contains("арифметическую Δ тега использовать нельзя", d.NextStep);
    }

    [Fact]
    public void Stale_reading_is_warned_with_actual_archive_age_and_verdict()
    {
        var op = Make(200, 200);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 700, archive: End.AddMinutes(-40)),   // последнее значение на 09:20
            R(RcvTag, Start, 300), R(RcvTag, End, 500));

        var d = Diagnose(op, cache);

        Assert.Equal(SideTagState.Confirmed, d.Source.State);
        Assert.True(d.Source.ConfirmedByTag);
        Assert.True(d.Source.IsStale);
        Assert.Equal(End.AddMinutes(-40), d.Source.EndReading!.ArchiveTime);
        Assert.Equal("подтверждается тегом · значение устарело", d.Source.StatusLabel);
        Assert.False(d.Receiver.IsStale);
        Assert.True(d.HasAlarm);
        Assert.False(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, d.Severity);

        var stale = d.Findings.Single(f => f.Code == "tag.stale.source");
        Assert.Equal(FindingSeverity.Warning, stale.Severity);
        Assert.Equal("Устаревшее значение PI по тегу источника", stale.Title);
        Assert.Contains("на 40 мин раньше", stale.Detail);
        Assert.Contains("09:20:00", stale.Detail);
        Assert.False(string.IsNullOrWhiteSpace(stale.Recommendation));

        Assert.StartsWith("Массы в допуске, но есть замечания по тегам:", d.Verdict);
        Assert.Contains("источник: значение PI устарело", d.Verdict);
        Assert.StartsWith("Проверить, обновляется ли тег", d.NextStep);
        Assert.Contains("сравнить с трендом", d.NextStep);
    }

    [Fact]
    public void Stale_threshold_is_strict_and_exact_15_minutes_is_fresh()
    {
        // 15 минут ровно — ещё не устарело (условие age > maxAge).
        var atBoundary = Diagnose(Make(200, 200), Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 700, archive: End.AddMinutes(-15)),
            R(RcvTag, Start, 300), R(RcvTag, End, 500)));
        Assert.False(atBoundary.Source.IsStale);
        Assert.DoesNotContain(atBoundary.Findings, f => f.Code == "tag.stale.source");
        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", atBoundary.Verdict);
        Assert.Equal("Действий не требуется.", atBoundary.NextStep);

        // На секунду старше — уже устарело.
        var overBoundary = Diagnose(Make(200, 200), Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 700, archive: End.AddMinutes(-15).AddSeconds(-1)),
            R(RcvTag, Start, 300), R(RcvTag, End, 500)));
        Assert.True(overBoundary.Source.IsStale);
        Assert.Contains(overBoundary.Findings, f => f.Code == "tag.stale.source");
        Assert.Contains("источник: значение PI устарело", overBoundary.Verdict);
    }

    [Fact]
    public void Manual_input_keeps_measured_and_confirms_effective_manual_mass()
    {
        // Ручной ввод 75 при приборной 70; теги подтверждают именно эффективные 75 т.
        var op = Make(sourceMeasured: 70, receiverMeasured: 75, manualSource: 75);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 575),
            R(RcvTag, Start, 300), R(RcvTag, End, 375));

        var d = Diagnose(op, cache);

        Assert.Equal(75, op.SourceMass);
        Assert.Equal(70, op.SourceMeasuredMass);
        Assert.True(op.HasManualInput);
        Assert.Equal(IssueFlags.ManualInput, d.Assessment.Flags);
        Assert.False(d.RequiresAttention);
        Assert.False(d.HasAlarm);
        Assert.Equal(FindingSeverity.Info, d.Severity);

        Assert.Equal(75, d.Source.Mass);
        Assert.Equal(70, d.Source.MeasuredMass);
        Assert.Equal(75, d.Source.ManualMass);
        Assert.True(d.Source.HasManual);
        Assert.Equal(75, d.Receiver.Mass);
        Assert.Equal(75, d.Receiver.MeasuredMass);
        Assert.Null(d.Receiver.ManualMass);
        Assert.False(d.Receiver.HasManual);

        Assert.True(d.Source.ConfirmedByTag);
        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.Equal(75, d.Source.ExpectedTagDelta);
        Assert.Equal(75, d.Receiver.ExpectedTagDelta);

        Assert.Equal("Массы в допуске; есть ручной ввод массы. Обе массы подтверждаются тегами.", d.Verdict);
        Assert.Equal("Сверить ручной ввод с приборными значениями и журналом аудита: ручная масса заменяет приборную в расчёте.", d.NextStep);

        Assert.Equal(new[] { "mass.manual", "tag.confirmed.source", "tag.confirmed.receiver" }, Codes(d));
        var manual = d.Findings.Single(f => f.Code == "mass.manual");
        Assert.Equal(FindingSeverity.Info, manual.Severity);
        Assert.Contains("источник: вручную 75 т (приборная 70 т)", manual.Detail);
        Assert.DoesNotContain("приёмник:", manual.Detail);
    }

    [Fact]
    public void Manual_input_that_tags_do_not_confirm_is_flagged_as_mismatch()
    {
        // Теги подтверждают приборные 70, а ручной ввод 75 заменяет их → масса не подтверждается тегом.
        var op = Make(sourceMeasured: 70, receiverMeasured: 75, manualSource: 75);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 570),     // +70
            R(RcvTag, Start, 300), R(RcvTag, End, 375));    // +75

        var d = Diagnose(op, cache);

        Assert.Equal(SideTagState.Inconsistent, d.Source.State);
        Assert.False(d.Source.ConfirmedByTag);
        Assert.Equal(70, d.Source.ExpectedTagDelta);
        Assert.Equal(5, d.Source.MassMinusExpected);
        Assert.Equal(6.6667, d.Source.DifferencePct!.Value, 3);
        var mismatch = d.Source.Findings.Single(f => f.Code == "tag.mismatch.source");
        Assert.Equal(FindingSeverity.Warning, mismatch.Severity);
        Assert.Contains("вручную", d.Findings.Single(f => f.Code == "mass.manual").Detail);

        Assert.StartsWith("Массы в допуске, но есть замечания по тегам:", d.Verdict);
        Assert.Contains("источник: масса не подтверждается тегом", d.Verdict);
        Assert.StartsWith("Сверить массу стороны с Δ её тега", d.NextStep);
        Assert.DoesNotContain("Обе массы подтверждаются тегами", d.Verdict);
    }

    [Fact]
    public void Open_operation_reads_end_at_processed_time()
    {
        var op = Make(50, 50, open: true);
        var cache = Cache(
            R(SrcTag, Start, 100), R(SrcTag, Processed, 150),
            R(RcvTag, Start, 200), R(RcvTag, Processed, 250));

        var d = Diagnose(op, cache, processedAt: Processed);

        Assert.True(op.IsOpen);
        Assert.True(d.IsOpen);
        Assert.Equal(IssueFlags.OpenOperation, d.Assessment.Flags);
        Assert.Equal("не закрыта", d.Assessment.IssueLabel);
        Assert.Equal(Processed, d.ProcessedAt);
        Assert.Equal(Start, d.Source.StartMoment);
        Assert.Equal(Processed, d.Source.EndMoment);
        Assert.Equal(Processed, d.Receiver.EndMoment);
        Assert.Equal(150, d.Source.EndReading!.Value);
        Assert.Equal(250, d.Receiver.EndReading!.Value);
        Assert.True(d.Source.ConfirmedByTag);
        Assert.True(d.Receiver.ConfirmedByTag);

        var openFinding = d.Findings.Single(f => f.Code == "operation.open");
        Assert.Equal(FindingSeverity.Info, openFinding.Severity);
        Assert.Equal("Операция не закрыта", openFinding.Title);
        Assert.Equal("Массы в допуске; операция не закрыта. Обе массы подтверждаются тегами.", d.Verdict);
        Assert.Equal("Проверить, должна ли операция быть закрыта; для незакрытой операции конец периода — время разбора.", d.NextStep);
        Assert.False(d.HasAlarm);
        Assert.False(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Info, d.Severity);
    }

    [Fact]
    public void Not_read_tagged_operation_states_are_notread_and_no_findings_are_invented()
    {
        var op = Make(100, 100);

        var d = Diagnose(op, cache: null);

        Assert.False(d.HasPiReadings);
        Assert.False(d.HasPiValues);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.False(d.HasAlarm);
        Assert.Empty(d.Findings);
        foreach (var side in new[] { d.Source, d.Receiver })
        {
            Assert.Equal(SideTagState.NotRead, side.State);
            Assert.Equal("PI не прочитан", side.StatusLabel);
            Assert.Null(side.ConfirmedByTag);
            Assert.Null(side.ExpectedTagDelta);
            Assert.False(side.HasReadings);
            Assert.False(side.HasValues);
            Assert.Null(side.StartReading);
            Assert.Null(side.EndReading);
        }

        Assert.Equal("Массы в допуске; теги PI не проверялись.", d.Verdict);
        Assert.Equal("При необходимости прочитать PI на границы операции или открыть тренд; явных проблем с массами нет.", d.NextStep);
    }

    [Fact]
    public void Partial_read_reports_one_confirmed_side_and_one_notread_side()
    {
        var op = Make(100, 100);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600));   // только источник

        var d = Diagnose(op, cache);

        Assert.True(d.Source.ConfirmedByTag);
        Assert.Equal(SideTagState.NotRead, d.Receiver.State);
        Assert.Null(d.Receiver.ConfirmedByTag);
        Assert.True(d.HasPiReadings);
        Assert.True(d.HasPiValues);
        Assert.Equal("Массы в допуске; одна сторона подтверждается тегом, по второй нет полного подтверждения.", d.Verdict);
        Assert.Contains("прочитать PI", d.NextStep);
        Assert.Equal(new[] { "tag.confirmed.source" }, Codes(d));
        Assert.False(d.HasAlarm);
    }

    [Fact]
    public void Read_error_is_warned_in_findings_and_verdict_without_throwing()
    {
        var op = Make(100, 100);
        var cache = Cache(
            R(SrcTag, Start, null, error: "Тег не найден: Q_SRC_SUM:T"),
            R(RcvTag, Start, 300), R(RcvTag, End, 400));

        var d = Diagnose(op, cache);

        Assert.Equal(SideTagState.ReadError, d.Source.State);
        Assert.Equal("ошибка чтения PI", d.Source.StatusLabel);
        Assert.Equal("Ошибка чтения PI: Тег не найден: Q_SRC_SUM:T", d.Source.StatusDetail);
        Assert.Null(d.Source.ConfirmedByTag);
        Assert.True(d.Source.HasReadings);
        Assert.False(d.Source.HasValues);
        var finding = d.Source.Findings.Single(f => f.Code == "tag.readerror.source");
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Не удалось прочитать тег источника", finding.Title);
        Assert.Contains("Тег не найден: Q_SRC_SUM:T", finding.Detail);
        Assert.NotNull(finding.Recommendation);

        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.True(d.HasAlarm);
        Assert.False(d.RequiresAttention);
        Assert.Equal(FindingSeverity.Warning, d.Severity);
        Assert.Equal("Массы в допуске, но есть замечания по тегам: источник: ошибка чтения PI.", d.Verdict);
        Assert.Equal("Проверить доступность PI, имя тега и наличие архива; повторить чтение значений на границы операции.", d.NextStep);
    }

    [Fact]
    public void Missing_value_on_one_boundary_is_nodata_warning()
    {
        var op = Make(100, 100);
        var cache = Cache(
            R(SrcTag, Start, 500),
            R(SrcTag, End, null),                           // на конец значения нет (не ошибка)
            R(RcvTag, Start, 300), R(RcvTag, End, 400));

        var d = Diagnose(op, cache);

        Assert.Equal(SideTagState.NoData, d.Source.State);
        Assert.Equal("нет данных PI", d.Source.StatusLabel);
        Assert.Equal("В PI нет значения на конец (22.12 10:00:00).", d.Source.StatusDetail);
        Assert.Null(d.Source.ConfirmedByTag);
        Assert.False(d.Source.HasValues);
        var finding = d.Source.Findings.Single(f => f.Code == "tag.nodata.source");
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Нет значений PI по тегу источника", finding.Title);
        Assert.Contains("на конец (22.12 10:00:00)", finding.Detail);

        Assert.True(d.Receiver.ConfirmedByTag);
        Assert.Equal("Массы в допуске, но есть замечания по тегам: источник: в PI нет значений на границах операции.", d.Verdict);
        Assert.Equal("Проверить доступность PI, имя тега и наличие архива; повторить чтение значений на границы операции.", d.NextStep);
        Assert.True(d.HasAlarm);
    }

    [Fact]
    public void Missing_tag_adds_notag_and_suggestion_findings_and_points_to_binding()
    {
        var op = Make(100, 100, receiverTag: null);
        var context = new TagContext
        {
            Suggestions = new[]
            {
                new TagSuggestion("VL12_TAG", Side.Receiver, "в других операциях объекта «Виртуальная линия 12»", 2)
            }
        };
        var cache = Cache(R(SrcTag, Start, 500), R(SrcTag, End, 600));

        var d = Diagnose(op, cache, context: context);

        Assert.Same(context, d.TagContext);
        Assert.True(d.Source.ConfirmedByTag);
        Assert.Equal(SideTagState.NoTag, d.Receiver.State);
        Assert.Null(d.Receiver.Tag);
        Assert.Equal("тег не указан", d.Receiver.StatusLabel);
        Assert.Null(d.Receiver.ConfirmedByTag);
        Assert.False(d.Receiver.HasReadings);
        Assert.False(d.Receiver.HasTag);

        // Отсутствие тега — всегда Info-вывод (не Warning): это пробел привязки, а не подтверждённая проблема масс.
        var notag = d.Receiver.Findings.Single(f => f.Code == "tag.notag.receiver");
        Assert.Equal(FindingSeverity.Info, notag.Severity);
        Assert.Equal("Тег приёмника не указан", notag.Title);
        Assert.Contains("В операции отсутствует тег стороны «приёмник»", notag.Detail);
        Assert.Contains("виртуальная линия", notag.Recommendation!);
        Assert.Equal(Side.Receiver, notag.Side);

        var finding = d.Receiver.Findings.Single(f => f.Code == "tag.suggestion.receiver");
        Assert.Equal(FindingSeverity.Info, finding.Severity);
        Assert.Equal("Тег стороны не указан — есть возможные теги", finding.Title);
        Assert.Contains("«VL12_TAG»", finding.Detail);
        Assert.Contains("в других операциях объекта «Виртуальная линия 12»", finding.Detail);
        Assert.Contains("не подтверждение массы", finding.Recommendation!);
        Assert.Equal(Side.Receiver, finding.Side);
        Assert.Equal(new[] { "tag.notag.receiver", "tag.suggestion.receiver" }, d.Receiver.Findings.Select(f => f.Code));

        Assert.DoesNotContain(d.Findings, f => f.Severity >= FindingSeverity.Warning);
        Assert.False(d.HasAlarm);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        // Отсутствие тега отражается в вердикте как замечание по тегам; следующий шаг — проверить привязку/подсказки.
        Assert.Equal("Массы в допуске, но есть замечания по тегам: приёмник: тег не указан.", d.Verdict);
        Assert.Equal(
            "Проверить привязку тега стороны к объекту/операции; возможные теги из других операций того же объекта — в подсказках и тренде. Если тег есть, но не попадает в операцию — проверить выгрузку/закрытие.",
            d.NextStep);
    }

    [Fact]
    public void Both_tags_missing_are_reported_as_two_notag_warnings_with_binding_next_step()
    {
        var op = Make(100, 100, sourceTag: null, receiverTag: null);
        var d = Diagnose(op, cache: null);

        Assert.Equal(SideTagState.NoTag, d.Source.State);
        Assert.Equal(SideTagState.NoTag, d.Receiver.State);
        Assert.Equal(new[] { "tag.notag.source", "tag.notag.receiver" }, Codes(d));
        Assert.All(d.Findings, f => Assert.Equal(FindingSeverity.Info, f.Severity));
        Assert.False(d.HasAlarm);
        Assert.Equal(FindingSeverity.Info, d.Severity);
        Assert.Equal("Массы в допуске, но есть замечания по тегам: источник: тег не указан; приёмник: тег не указан.", d.Verdict);
        Assert.Equal(
            "Проверить привязку тега стороны к объекту/операции; возможные теги из других операций того же объекта — в подсказках и тренде. Если тег есть, но не попадает в операцию — проверить выгрузку/закрытие.",
            d.NextStep);
    }

    [Fact]
    public void Validation_tolerance_is_five_percent_of_larger_quantity_with_absolute_floor()
    {
        // Масса 100, Δ тега +96: разница 4 т ≤ 5% от 100 → подтверждается.
        var ok = Diagnose(Make(100, 100), Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 596),
            R(RcvTag, Start, 300), R(RcvTag, End, 400)));
        Assert.Equal(SideTagState.Confirmed, ok.Source.State);
        Assert.True(ok.Source.ConfirmedByTag);
        Assert.Equal(4, ok.Source.MassMinusExpected);
        Assert.Equal(4, ok.Source.DifferencePct);
        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", ok.Verdict);

        // Масса 100, Δ тега +93: разница 7 т > 5% → не подтверждается.
        var bad = Diagnose(Make(100, 100), Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 593),
            R(RcvTag, Start, 300), R(RcvTag, End, 400)));
        Assert.Equal(SideTagState.Inconsistent, bad.Source.State);
        Assert.False(bad.Source.ConfirmedByTag);
        Assert.Equal(93, bad.Source.ExpectedTagDelta);
        Assert.Equal(7, bad.Source.MassMinusExpected!.Value, 9);
        Assert.Equal(7, bad.Source.DifferencePct!.Value, 9);
        Assert.Equal("Масса 100 т, ожидаемое изменение тега +93 т; разница +7 т (7%).", bad.Source.StatusDetail);
        var finding = bad.Source.Findings.Single(f => f.Code == "tag.mismatch.source");
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Масса источника не подтверждается тегом", finding.Title);
        Assert.Contains("Разница +7 т", finding.Detail);
        Assert.True(bad.Receiver.ConfirmedByTag);
        Assert.StartsWith("Массы в допуске, но есть замечания по тегам:", bad.Verdict);
        Assert.Contains("источник: масса не подтверждается тегом", bad.Verdict);
        Assert.StartsWith("Сверить массу стороны с Δ её тега", bad.NextStep);
        Assert.True(bad.HasAlarm);
    }

    [Fact]
    public void Threshold_option_changes_both_imbalance_classification_and_confirmation()
    {
        var op = Make(100, 108);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600),     // +100
            R(RcvTag, Start, 300), R(RcvTag, End, 408));    // +108

        var strict = Diagnose(op, cache, options: new DiagnosisOptions { ThresholdPct = 5.0 });
        Assert.True(strict.HasImbalance);
        Assert.Equal(IssueFlags.Imbalance, strict.Assessment.Flags);
        Assert.StartsWith("Расхождение 8 т (7,4%): приёмник больше источника", strict.Verdict);
        Assert.Contains("Обе массы подтверждаются тегами", strict.Verdict);
        Assert.True(strict.Source.ConfirmedByTag);
        Assert.True(strict.Receiver.ConfirmedByTag);

        var lenient = Diagnose(op, cache, options: new DiagnosisOptions { ThresholdPct = 10.0 });
        Assert.False(lenient.HasImbalance);
        Assert.Equal(IssueFlags.None, lenient.Assessment.Flags);
        Assert.Equal(10.0, lenient.Options.ThresholdPct);
        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", lenient.Verdict);
        Assert.Equal("Действий не требуется.", lenient.NextStep);
        Assert.True(lenient.Receiver.ConfirmedByTag);
        Assert.False(lenient.RequiresAttention);
        Assert.False(lenient.HasAlarm);
        Assert.Equal(FindingSeverity.Info, lenient.Severity);
    }

    [Fact]
    public void BuildMany_builds_each_operation_with_shared_cache()
    {
        var healthy = Make(100, 100, uid: "U-1", row: 1);
        var bothZero = Make(0, 0, sourceTag: "Q_SRC2_SUM:T", receiverTag: "Q_DST2_SUM:T", uid: "U-2", row: 2);
        var cache = Cache(
            R(SrcTag, Start, 500), R(SrcTag, End, 600),
            R(RcvTag, Start, 300), R(RcvTag, End, 400),
            R("Q_SRC2_SUM:T", Start, 100), R("Q_SRC2_SUM:T", End, 100),
            R("Q_DST2_SUM:T", Start, 200), R("Q_DST2_SUM:T", End, 200));

        var list = DiagnosisBuilder.BuildMany(new[] { healthy, bothZero }, readings: cache, processedAt: Processed);

        Assert.Equal(2, list.Count);
        Assert.Same(healthy, list[0].Operation);
        Assert.Same(bothZero, list[1].Operation);
        Assert.Equal("Массы в допуске; обе стороны подтверждаются тегами.", list[0].Verdict);
        Assert.StartsWith("Обе массы нулевые", list[1].Verdict);
        Assert.Equal(Processed, list[0].ProcessedAt);
        Assert.Equal(Processed, list[1].ProcessedAt);
    }
}
