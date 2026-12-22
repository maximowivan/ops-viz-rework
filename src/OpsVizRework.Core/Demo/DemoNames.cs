namespace OpsVizRework.Core.Demo;

/// <summary>
/// Имена демо-набора: объекты и продукты помечены префиксом «ДЕМО:», теги — «DEMO:».
/// Синтетические данные, не связанные с реальными объектами предприятия.
/// </summary>
public static class DemoNames
{
    public const string SourceTitle = "Демо-набор (синтетические данные)";
    public const string ProviderName = "Демо-PI";
    public const string ObjectPrefix = "ДЕМО:";
    public const string TagPrefix = "DEMO:";

    public const string ProductBenzin = "Бензин";
    public const string ProductDiesel = "Дизель";
    public const string ProductHeavyBenzin = "Тяжёлый бензин";

    public const string OperatorShiftA = "ДЕМО:Оператор А. Смирнова";
    public const string OperatorShiftB = "ДЕМО:Оператор Б. Кузнецов";
    public const string OperatorMaster = "ДЕМО:Мастер смены";

    // Объекты (резервуары, установки, виртуальная линия).
    public const string Tank1140 = "ДЕМО:Резервуар 1140 (бензин)";
    public const string Tank1150 = "ДЕМО:Резервуар 1150 (бензин)";
    public const string Tank1160 = "ДЕМО:Резервуар 1160 (дизель)";
    public const string Tank1170 = "ДЕМО:Резервуар 1170 (тяжёлый бензин)";
    public const string Tank1180 = "ДЕМО:Резервуар 1180 (бензин)";
    public const string Tank1190 = "ДЕМО:Резервуар 1190 (дизель)";
    public const string Unit1110 = "ДЕМО:Установка 1110 (тяжёлый бензин)";
    public const string Unit1120 = "ДЕМО:Установка 1120 (дизель)";
    public const string Unit1130 = "ДЕМО:Установка 1130 (бензин)";
    public const string VirtualLine12 = "ДЕМО:Виртуальная линия 12";

    // Теги (имена в стиле реальных: резервуарные M_R…, суточные сумматоры Q_…_SUM…).
    public const string TagTank1140 = "DEMO:1140:M_R5:L";
    public const string TagUnit1130In = "DEMO:1130:Q_BENZIN_IN_SUM:T";
    public const string TagUnit1130Out = "DEMO:1130:Q_BENZIN_OUT_SUM:T";
    public const string TagTank1150 = "DEMO:1150:M_R5:L";
    public const string TagUnit1120Out = "DEMO:1120:Q_DIESEL_OUT_SUM:T";
    public const string TagTank1160In = "DEMO:1160:Q_DIESEL_IN_SUM:T";
    public const string TagTank1160 = "DEMO:1160:M_R5:L";
    public const string TagTank1170 = "DEMO:1170:M_R5:L";
    public const string TagUnit1110In = "DEMO:1110:Q_HEAVYBENZIN_IN_SUM:T";
    public const string TagTank1180 = "DEMO:1180:M_R5:L";
    public const string TagVirtualLine12 = "DEMO:VL12:Q_BENZIN_OUT_SUM:T";
    public const string TagTank1190 = "DEMO:1190:M_R5:L";
}
