namespace OpsVizRework.Core.Demo;

/// <summary>
/// Расписание демо-смены: все моменты заданы смещением в минутах от начала
/// операционных суток (shiftStart, обычно 12:00:01). Один источник правды и для
/// операций <see cref="DemoDataset"/>, и для кривых <see cref="DemoPiArchive"/>.
/// </summary>
internal static class DemoTimeline
{
    public const int Op1Start = 20, Op1End = 100;    // 12:20–13:40: резервуар → установка, норма
    public const int Op2Start = 110, Op2End = 200;   // 13:50–15:20: установка → резервуар, норма
    public const int Op3Start = 120, Op3End = 180;   // 14:00–15:00: приёмник 0 при положительном источнике
    public const int Op4Start = 150, Op4End = 190;   // 14:30–15:10: обе массы 0
    public const int Op5Start = 210, Op5End = 260;   // 15:30–16:20: разбаланс, подтверждён обоими тегами
    public const int Op6Start = 220, Op6End = 290;   // 15:40–16:50: разбаланс, приёмник не подтверждён тегом
    public const int Op7Start = 270, Op7End = 320;   // 16:30–17:20: ручной ввод массы приёмника
    public const int Op8Start = 280, Op8End = 330;   // 16:40–17:30: сброс сумматора источника в 17:00
    public const int Op9Start = 360, Op9End = 410;   // 18:00–18:50: устаревшее значение источника на начало
    public const int Op10Start = 210, Op10End = 250; // 15:30–16:10: виртуальная линия без тега приёмника
    public const int Op11Start = 260, Op11End = 300; // 16:20–17:00: виртуальная линия → резервуар

    /// <summary>Момент сброса сумматора источника: 17:00:01 (через 5 часов после начала смены).</summary>
    public const int Reset = 300;

    /// <summary>Открытая операция начинается за час до конца смены.</summary>
    public const int OpenStart = 23 * 60;

    /// <summary>Конец операционных суток (и время разбора демо-набора).</summary>
    public const int ShiftEnd = 24 * 60;

    /// <summary>Момент, на который запрошено устаревшее значение тега (начало операции 9).</summary>
    public const int StaleRequested = Op9Start;

    /// <summary>Фактическое время последней архивной записи устаревшего тега (совпадает со сбросом).</summary>
    public const int StaleArchive = Reset;
}
