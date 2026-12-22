using Avalonia.Media;
using OpsVizRework.Core.Analysis;

namespace OpsVizRework;

/// <summary>Цвета приложения: продукты, отметки, важность, серии тренда.</summary>
public static class Palette
{
    public static readonly Color Ink = Color.Parse("#14212B");
    public static readonly Color InkSoft = Color.Parse("#35485A");
    public static readonly Color Muted = Color.Parse("#6B7A89");
    public static readonly Color Faint = Color.Parse("#9AA7B4");
    public static readonly Color Surface = Color.Parse("#FFFFFF");
    public static readonly Color SurfaceAlt = Color.Parse("#F7F9FB");
    public static readonly Color SurfaceMuted = Color.Parse("#EEF2F6");
    public static readonly Color AppBg = Color.Parse("#F1F4F7");
    public static readonly Color BorderSoft = Color.Parse("#EDF1F5");
    public static readonly Color Border = Color.Parse("#E1E7ED");
    public static readonly Color BorderStrong = Color.Parse("#CBD5DF");
    public static readonly Color Accent = Color.Parse("#0B8A8F");
    public static readonly Color AccentDark = Color.Parse("#086F73");
    public static readonly Color AccentSoft = Color.Parse("#E2F4F4");
    public static readonly Color AccentBorder = Color.Parse("#B3E1E1");
    public static readonly Color Danger = Color.Parse("#C93636");
    public static readonly Color DangerSoft = Color.Parse("#FDECEB");
    public static readonly Color DangerBorder = Color.Parse("#F2BCB9");
    public static readonly Color Warning = Color.Parse("#B86E00");
    public static readonly Color WarningSoft = Color.Parse("#FFF4E0");
    public static readonly Color WarningBorder = Color.Parse("#F0D39B");
    public static readonly Color Success = Color.Parse("#157A54");
    public static readonly Color SuccessSoft = Color.Parse("#E5F6EE");
    public static readonly Color SuccessBorder = Color.Parse("#B7E1CD");
    public static readonly Color Info = Color.Parse("#2E5FB2");
    public static readonly Color InfoSoft = Color.Parse("#EAF0FB");
    public static readonly Color InfoBorder = Color.Parse("#C7D7F3");
    public static readonly Color HeaderBg = Color.Parse("#0C1B29");
    public static readonly Color HeaderBg2 = Color.Parse("#163247");
    public static readonly Color HeaderText = Color.Parse("#F1F7FB");
    public static readonly Color HeaderMuted = Color.Parse("#9AB0C1");

    /// <summary>Палитра отметок (как цветное выделение строк в Excel).</summary>
    public static readonly (string Name, Color Background, Color Foreground)[] Marks =
    {
        ("Жёлтый", Color.Parse("#FFF1A8"), Color.Parse("#7A5B00")),
        ("Зелёный", Color.Parse("#C9F3D2"), Color.Parse("#146B36")),
        ("Голубой", Color.Parse("#CDEAFF"), Color.Parse("#0A5687")),
        ("Розовый", Color.Parse("#FFD6E7"), Color.Parse("#98295D")),
        ("Оранжевый", Color.Parse("#FFE0C2"), Color.Parse("#9B4400")),
        ("Сиреневый", Color.Parse("#E6DAFF"), Color.Parse("#5735A3"))
    };

    public const int MarkCount = 6;

    /// <summary>Палитра линий тренда: контрастные, различимые на светлом фоне.</summary>
    public static readonly Color[] Series =
    {
        Color.Parse("#0B8A8F"), Color.Parse("#D97706"), Color.Parse("#2E5FB2"), Color.Parse("#C93636"),
        Color.Parse("#7C3AED"), Color.Parse("#15803D"), Color.Parse("#BE185D"), Color.Parse("#0369A1"),
        Color.Parse("#B45309"), Color.Parse("#4D7C0F"), Color.Parse("#9333EA"), Color.Parse("#0F766E"),
        Color.Parse("#B91C1C"), Color.Parse("#1D4ED8"), Color.Parse("#A16207"), Color.Parse("#475569"),
        Color.Parse("#DB2777"), Color.Parse("#059669"), Color.Parse("#6D28D9"), Color.Parse("#EA580C"),
        Color.Parse("#2563EB"), Color.Parse("#65A30D"), Color.Parse("#DC2626"), Color.Parse("#0891B2")
    };

    private static readonly Color[] ProductColors =
    {
        Color.Parse("#0B8A8F"), Color.Parse("#D97706"), Color.Parse("#2E5FB2"), Color.Parse("#7C3AED"),
        Color.Parse("#BE185D"), Color.Parse("#15803D"), Color.Parse("#C93636"), Color.Parse("#0369A1"),
        Color.Parse("#B45309"), Color.Parse("#0F766E"), Color.Parse("#9333EA"), Color.Parse("#4D7C0F"),
        Color.Parse("#A21CAF"), Color.Parse("#2563EB"), Color.Parse("#CA8A04"), Color.Parse("#475569")
    };

    private static readonly Dictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public static IBrush Brush(Color color) => new SolidColorBrush(color);

    public static Color SeriesColor(int index) => Series[((index % Series.Length) + Series.Length) % Series.Length];

    public static Color MarkColor(int index) => index >= 0 && index < Marks.Length ? Marks[index].Background : Color.Parse("#E9EEF3");
    public static Color MarkForeground(int index) => index >= 0 && index < Marks.Length ? Marks[index].Foreground : Muted;

    public static Color SeverityColor(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => Danger,
        FindingSeverity.Warning => Warning,
        FindingSeverity.Success => Success,
        _ => Info
    };

    public static Color SeveritySoftColor(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => DangerSoft,
        FindingSeverity.Warning => WarningSoft,
        FindingSeverity.Success => SuccessSoft,
        _ => InfoSoft
    };

    public static Color SeverityBorderColor(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => Color.Parse("#F2BCB9"),
        FindingSeverity.Warning => Color.Parse("#F0D39B"),
        FindingSeverity.Success => Color.Parse("#B7E1CD"),
        _ => Color.Parse("#C7D7F3")
    };

    public static IBrush ProductBrush(string? product)
    {
        var key = string.IsNullOrWhiteSpace(product) ? "—" : product.Trim();
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue("p:" + key, out var cached)) return cached;
            var hash = 17;
            foreach (var ch in key) hash = unchecked(hash * 31 + ch);
            var brush = new SolidColorBrush(ProductColors[(hash & 0x7FFFFFFF) % ProductColors.Length]);
            BrushCache["p:" + key] = brush;
            return brush;
        }
    }

    public static IBrush SeriesBrush(string? tag, int fallbackIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(tag)) return new SolidColorBrush(SeriesColor(fallbackIndex));
        var key = tag.Trim();
        lock (BrushCache)
        {
            if (BrushCache.TryGetValue("s:" + key, out var cached)) return cached;
            var hash = 23;
            foreach (var ch in key.ToUpperInvariant()) hash = unchecked(hash * 31 + ch);
            var brush = new SolidColorBrush(Series[(hash & 0x7FFFFFFF) % Series.Length]);
            BrushCache["s:" + key] = brush;
            return brush;
        }
    }
}
