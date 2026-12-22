namespace OpsVizRework.Core.Analysis;

public enum TagKind
{
    Unknown,
    Totalizer,
    Inventory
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
///  - Totalizer: суточный сумматор/расходомер (Q_..., ...SUM..., TOT..., РАСХОД...);
///    ожидается неотрицательное изменение; снижение = подозрение на сброс/обнуление;
///  - Inventory: масса/запас в резервуаре (M_R..., M_..., MASS..., LEVEL..., УРОВ...);
///    у источника при откачке снижается, у приёмника при приходе растёт;
///  - Unknown: направление не проверяется, сравнивается |кон − нач|.
/// </summary>
public static class TagSemantics
{
    private static readonly string[] TotalizerMarkers =
    {
        "Q_", "_Q_", "SUM", "TOT", "TOTAL", "РАСХОД", "СУМ", "СЧЕТ", "ACCUM", "METER", "MASSFLOW", "FLOW"
    };

    private static readonly string[] InventoryMarkers =
    {
        "M_R", ":M_", "MASS", "MASSA", "LEVEL", "LVL", "УРОВ", "ЗАПАС", "ОСТАТ"
    };

    public static TagKind Infer(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return TagKind.Unknown;
        var t = tag.Trim().ToUpperInvariant().Replace('Ё', 'Е');

        // Явные признаки сумматора приоритетнее: Q_..._SUM...:T, 489:..._TOT.
        if (TotalizerMarkers.Any(m => t.Contains(m, StringComparison.Ordinal))) return TagKind.Totalizer;
        if (t.StartsWith("M_", StringComparison.Ordinal) ||
            InventoryMarkers.Any(m => t.Contains(m, StringComparison.Ordinal)))
            return TagKind.Inventory;
        return TagKind.Unknown;
    }

    public static string KindLabel(TagKind kind) => kind switch
    {
        TagKind.Totalizer => "суточный сумматор",
        TagKind.Inventory => "масса/запас в ёмкости",
        _ => "тип не определён"
    };

    public static string KindShort(TagKind kind) => kind switch
    {
        TagKind.Totalizer => "сумматор",
        TagKind.Inventory => "запас",
        _ => "тег"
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
            case TagKind.Inventory:
            {
                // Источник-резервуар при откачке теряет массу; приёмник-резервуар — набирает.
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

