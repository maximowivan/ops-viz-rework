using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Graph;

/// <summary>Тип объекта схемы, определённый эвристикой по названию.</summary>
public enum GraphObjectKind
{
    Tank,
    Unit,
    Line,
    Other
}

/// <summary>Подписи типов объектов для UI и легенды.</summary>
public static class GraphObjectKindExtensions
{
    public static string Label(this GraphObjectKind kind) => kind switch
    {
        GraphObjectKind.Tank => "Резервуар",
        GraphObjectKind.Unit => "Установка",
        GraphObjectKind.Line => "Линия",
        _ => "Прочий объект"
    };

    /// <summary>Короткая буква для иконки на карточке узла.</summary>
    public static string Letter(this GraphObjectKind kind) => kind switch
    {
        GraphObjectKind.Tank => "Р",
        GraphObjectKind.Unit => "У",
        GraphObjectKind.Line => "Л",
        _ => "О"
    };
}

/// <summary>
/// Эвристика типа объекта по названию: резервуар/РВС/ёмкость, установка/узел/ЭП/ГО,
/// линия/виртуальная линия/трубопровод, иначе «объект». Регистр, «ё» и пунктуация
/// не важны. Используется только для оформления схемы, не для аналитики.
/// </summary>
public static class GraphObjectKinds
{
    public static GraphObjectKind Infer(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return GraphObjectKind.Other;
        var s = name.Trim().ToLowerInvariant().Replace('ё', 'е');
        var tokens = Tokenize(s);

        // Линия — раньше резервуара/установки: «виртуальная линия 12» однозначно линия.
        if (s.Contains("виртуальн", StringComparison.Ordinal) ||
            s.Contains("лини", StringComparison.Ordinal) ||
            s.Contains("трубопровод", StringComparison.Ordinal) ||
            s.Contains("труб", StringComparison.Ordinal) ||
            s.Contains("коллектор", StringComparison.Ordinal) ||
            HasToken(tokens, "line", "pipeline", "pipe"))
            return GraphObjectKind.Line;

        if (s.Contains("резервуар", StringComparison.Ordinal) ||
            s.Contains("емкост", StringComparison.Ordinal) ||
            s.Contains("хранилищ", StringComparison.Ordinal) ||
            HasToken(tokens, "рвс", "рез", "бак", "tank"))
            return GraphObjectKind.Tank;

        if (s.Contains("установ", StringComparison.Ordinal) ||
            s.Contains("узел", StringComparison.Ordinal) ||
            s.Contains("узл", StringComparison.Ordinal) ||
            s.Contains("эстакад", StringComparison.Ordinal) ||
            s.Contains("насосн", StringComparison.Ordinal) ||
            s.Contains("компрессор", StringComparison.Ordinal) ||
            s.Contains("печн", StringComparison.Ordinal) ||
            HasToken(tokens, "эп", "го", "уст", "unit", "node"))
            return GraphObjectKind.Unit;

        return GraphObjectKind.Other;
    }

    private static HashSet<string> Tokenize(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isToken = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isToken && start < 0) start = i;
            else if (!isToken && start >= 0)
            {
                set.Add(text.Substring(start, i - start));
                start = -1;
            }
        }
        return set;
    }

    private static bool HasToken(HashSet<string> tokens, params string[] candidates)
    {
        foreach (var candidate in candidates)
            if (tokens.Contains(candidate)) return true;
        return false;
    }
}

/// <summary>Параметры построения схемы потоков. Период уже применён к списку операций.</summary>
public sealed class GraphOptions
{
    /// <summary>Склеить параллельные операции одной пары объектов в одну связь.</summary>
    public bool GroupParallel { get; init; }

    /// <summary>Показывать только операции выбранного продукта (по любой из сторон).</summary>
    public string? ProductFilter { get; init; }

    /// <summary>Скрытые объекты (по именам, без учёта регистра); операции с ними не попадают на схему.</summary>
    public IReadOnlySet<string>? Hidden { get; init; }

    /// <summary>Допуск расхождения масс, % — для счётчиков проблемных операций на узлах и рёбрах.</summary>
    public double ThresholdPct { get; init; } = 5.0;
}

/// <summary>Точка в координатах схемы (не зависит от UI-фреймворка).</summary>
public readonly record struct GraphPoint(double X, double Y);

/// <summary>Прямоугольник в координатах схемы.</summary>
public readonly record struct GraphRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool IntersectsWith(GraphRect other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public GraphRect Inflate(double dx, double dy) => new(X - dx, Y - dy, Width + dx * 2, Height + dy * 2);

    public GraphRect Union(GraphRect other)
    {
        var x = Math.Min(X, other.X);
        var y = Math.Min(Y, other.Y);
        return new GraphRect(x, y, Math.Max(Right, other.Right) - x, Math.Max(Bottom, other.Bottom) - y);
    }
}

/// <summary>
/// Объект схемы (резервуар, установка, линия…). Содержит агрегаты по операциям,
/// координаты и размеры карточки; координаты могут меняться при перетаскивании.
/// </summary>
public sealed class FlowNode
{
    public required string Name { get; init; }
    public GraphObjectKind Kind { get; internal set; } = GraphObjectKind.Other;

    /// <summary>Суммарная масса входящих операций по стороне приёмника (что реально принято по учёту).</summary>
    public double InMass { get; internal set; }

    /// <summary>Суммарная масса исходящих операций по стороне источника (что реально отпущено по учёту).</summary>
    public double OutMass { get; internal set; }

    public int Layer { get; internal set; }
    public int Order { get; internal set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; internal set; }
    public double H { get; internal set; }

    public List<FlowEdge> In { get; } = new();
    public List<FlowEdge> Out { get; } = new();

    /// <summary>Все операции, входящие в инцидентные рёбра (каждая ровно один раз).</summary>
    public List<Operation> Operations { get; } = new();

    /// <summary>Операции с критичными признаками (нет массы / нулевая масса).</summary>
    public int CriticalOps { get; internal set; }

    /// <summary>Операции с разбалансом выше допуска.</summary>
    public int WarningOps { get; internal set; }

    /// <summary>Операции с ручным вводом (информационно).</summary>
    public int ManualOps { get; internal set; }

    /// <summary>Незакрытые операции (информационно).</summary>
    public int OpenOps { get; internal set; }

    public int AttentionOps => CriticalOps + WarningOps;
    public double Throughput => Math.Max(InMass, OutMass);

    public bool IsSource => In.Count == 0 && Out.Count > 0;
    public bool IsSink => Out.Count == 0 && In.Count > 0;
    public bool IsIsolated => In.Count == 0 && Out.Count == 0;

    public override string ToString() => Name;
}

/// <summary>
/// Связь схемы: поток от источника к приёмнику. При группировке содержит несколько
/// параллельных операций; масса — сумма максимумов масс сторон по операциям.
/// </summary>
public sealed class FlowEdge
{
    public required FlowNode Src { get; init; }
    public required FlowNode Dst { get; init; }

    public double Mass { get; internal set; }
    /// <summary>Сумма масс сторон источника по операциям связи (для исходящего итога узла).</summary>
    public double SourceMass { get; internal set; }
    /// <summary>Сумма масс сторон приёмника по операциям связи (для входящего итога узла).</summary>
    public double ReceiverMass { get; internal set; }
    public int Count { get; internal set; }
    public string MainProduct { get; internal set; } = "";

    /// <summary>Масса по продуктам (продукт операции: источник, иначе приёмник, иначе «—»).</summary>
    public Dictionary<string, double> Products { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Operation> Ops { get; } = new();

    /// <summary>Возвратное/циклическое ребро (пунктир, обход снизу).</summary>
    public bool IsBack { get; internal set; }

    /// <summary>Толщина линии в координатах схемы (1.5–14).</summary>
    public double Thickness { get; internal set; }

    /// <summary>Точки кривой для хит-теста и подписей (в координатах схемы).</summary>
    public GraphPoint[] Samples { get; internal set; } = Array.Empty<GraphPoint>();

    /// <summary>Опорные точки кубической кривой Безье (для отрисовки).</summary>
    public GraphPoint P0 { get; internal set; }
    public GraphPoint C1 { get; internal set; }
    public GraphPoint C2 { get; internal set; }
    public GraphPoint P3 { get; internal set; }

    public double SrcPortY { get; internal set; }
    public double DstPortY { get; internal set; }

    public int CriticalOps { get; internal set; }
    public int WarningOps { get; internal set; }
    public int ManualOps { get; internal set; }
    public int OpenOps { get; internal set; }
    public int AttentionOps => CriticalOps + WarningOps;

    public bool HasAttention => AttentionOps > 0;

    public override string ToString() => Src.Name + " → " + Dst.Name;
}
