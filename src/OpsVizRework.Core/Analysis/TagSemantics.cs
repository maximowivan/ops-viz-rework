namespace OpsVizRework.Core.Analysis;

public enum TagKind
{
    Unknown,
    Totalizer,
    /// <summary>Масса резервуара / запас продукта в ёмкости (M_R…, M_E…, M_LINEREZ…, MASS…).</summary>
    TankMass,
    /// <summary>Историческое имя того же вида, что и <see cref="TankMass"/>; оставлено для совместимости.</summary>
    Inventory = TankMass,
    /// <summary>Уровень продукта в резервуаре (LEVEL…, УРОВ…): ведёт себя как запас — у источника снижается.</summary>
    Level
}

/// <summary>Результат интерпретации изменения тега между началом и концом операции.</summary>
public readonly record struct TagDeltaEvaluation(
    double SignedDelta,
    double? ExpectedPositiveDelta,
    TagKind Kind,
    bool DirectionKnown,
    bool ResetSuspected,
    bool DirectionAnomaly);

/// <summary>
/// Семантика тегов по имени (эвристика, явно показывается пользователю):
///  - Totalizer: суточный сумматор расхода (Q_..., ...SUM..., ...TOT..., РАСХОД...);
///    ожидается неотрицательное изменение; снижение = подозрение на сброс/обнуление;
///  - TankMass: масса резервуара / запас в ёмкости (M_R..., M_E..., M_LINEREZ..., MASS...);
///    у источника при откачке снижается, у приёмника при приходе растёт;
///  - Level: уровень продукта в резервуаре (LEVEL..., УРОВ...); направление как у запаса;
///  - Unknown (другой тег): давление, температура, мгновенный расход и т.п. —
///    направление не проверяется, сравнивается |кон − нач|.
/// В рабочей выгрузке A:\asudnn — копия\Просмотр операций_v5 — копия.xlsm
/// встретились 115 суточных сумматоров (Q_...SUM/DAY) и 141 тег массы резервуара
/// (M_R..., M_E..., M_LINEREZ...); LEVEL/прочих среди тегов операций не было.
/// </summary>
public static class TagSemantics
{
    private static readonly string[] TotalizerMarkers =
    {
        // Не любой Q_: мгновенный расход/поток без признака накопления — «другой тег».
        "SUM", "TOT", "TOTAL", "ACCUM", "РАСХОД", "СУМ", "СЧЕТ", "METER", "DAY"
    };

    private static readonly string[] TankMassMarkers =
    {
        "MASS", "MASSA", "МАССА", "ЗАПАС", "ОСТАТ"
    };

    private static readonly string[] LevelMarkers =
    {
        "LEVEL", "LVL", "УРОВ"
    };

    public static TagKind Infer(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return TagKind.Unknown;
        var t = tag.Trim().ToUpperInvariant().Replace('Ё', 'Е');

        // Явные признаки сумматора приоритетнее: Q_..._SUM...:T, 489:..._TOT, Q_..._DAY:T.
        if (TotalizerMarkers.Any(m => t.Contains(m, StringComparison.Ordinal))) return TagKind.Totalizer;
        // Уровень — отдельный вид; проверяем раньше массы, чтобы M_LEVEL… не считался массой.
        if (LevelMarkers.Any(m => t.Contains(m, StringComparison.Ordinal))) return TagKind.Level;
        // «MASSFLOW», «…_FLOW», мгновенный расход — ещё не накопленная масса резервуара.
        if (t.Contains("MASSFLOW", StringComparison.Ordinal) || t.Contains("FLOW", StringComparison.Ordinal))
            return TagKind.Unknown;
        // Масса резервуара: любой сегмент тега начинается с M_ (M_R5, M_E9, M_LINEREZ…),
        // а также явные MASS/ЗАПАС/ОСТАТ. Так ловятся и теги вида «751:M_E9:O».
        var segments = t.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s.StartsWith("M_", StringComparison.Ordinal)) ||
            TankMassMarkers.Any(m => t.Contains(m, StringComparison.Ordinal)))
            return TagKind.TankMass;
        return TagKind.Unknown;
    }

    public static string KindLabel(TagKind kind) => kind switch
    {
        TagKind.Totalizer => "суточный сумматор",
        TagKind.TankMass => "масса резервуара",
        TagKind.Level => "уровень резервуара",
        _ => "другой тег"
    };

    public static string KindShort(TagKind kind) => kind switch
    {
        TagKind.Totalizer => "сумматор",
        TagKind.TankMass => "масса резервуара",
        TagKind.Level => "уровень",
        _ => "прочий тег"
    };

    /// <summary>
    /// Оценить изменение тега. ExpectedPositiveDelta — положительная величина,
    /// которую можно сравнивать с массой стороны; null при подозрении на сброс.
    /// </summary>
    public static TagDeltaEvaluation Evaluate(double start, double end, TagKind kind, Side side)
    {
        var signed = end - start;
        var tolerance = Math.Max(0.01, Math.Abs(start) * 0.001);

        switch (kind)
        {
            case TagKind.Totalizer:
            {
                if (signed < -tolerance)
                    return new TagDeltaEvaluation(signed, null, kind, true, ResetSuspected: true, DirectionAnomaly: false);
                return new TagDeltaEvaluation(signed, Math.Max(0, signed), kind, true, false, false);
            }
            case TagKind.TankMass:
            case TagKind.Level:
            {
                // Источник-резервуар при откачке теряет массу/уровень; приёмник — набирает.
                var expectedSigned = side == Side.Source ? start - end : end - start;
                var anomaly = expectedSigned < -tolerance;
                return new TagDeltaEvaluation(signed, anomaly ? 0 : Math.Max(0, expectedSigned), kind, true, false, anomaly);
            }
            default:
            {
                // Направление неизвестно: не штрафуем за снижение, сравниваем по модулю.
                return new TagDeltaEvaluation(signed, Math.Abs(signed), kind, false, false, false);
            }
        }
    }

    public static TagDeltaEvaluation Evaluate(double start, double end, string? tag, Side side) =>
        Evaluate(start, end, Infer(tag), side);

    public static bool ResetSuspected(double start, double end, string? tag) =>
        Evaluate(start, end, Infer(tag), Side.Source).ResetSuspected;
}
