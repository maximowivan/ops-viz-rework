using System.Globalization;

namespace OpsVizRework.Core.Formatting;

/// <summary>Единое форматирование чисел для отчётов, подсказок и тестов (русская локаль).</summary>
public static class Num
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Короткое число без лишних нулей: 100,5 / 0 / −12,34.</summary>
    public static string Short(double? value, string format = "0.###") =>
        value.HasValue ? value.Value.ToString(format, Ru) : "";

    public static string Short(double value, string format = "0.###") => value.ToString(format, Ru);

    /// <summary>Масса с тремя знаками и разделителем разрядов: 1 283,410.</summary>
    public static string Mass(double? value, string format = "N3") =>
        value.HasValue ? value.Value.ToString(format, Ru) : "";

    /// <summary>Знаковая величина: +12,3 / −12,3 / 0.</summary>
    public static string Signed(double? value, string format = "+0.###;-0.###;0") =>
        value.HasValue ? value.Value.ToString(format, Ru) : "";

    public static string Pct(double? value, string format = "0.#") =>
        value.HasValue ? value.Value.ToString(format, Ru) : "";

    public static string Tons(double? value, string format = "0.###") =>
        value.HasValue ? value.Value.ToString(format, Ru) + " т" : "—";
}

