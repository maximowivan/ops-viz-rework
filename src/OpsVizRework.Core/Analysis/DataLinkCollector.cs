using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Analysis;

/// <summary>
/// Один тег для выгрузки в PI DataLink / PI SDK: тег, моменты времени, на которые
/// нужны значения, и цепочка связей от исходного (отмеченного) тега до этого тега.
/// </summary>
public sealed record DataLinkSample(
    string Tag,
    IReadOnlyList<DateTime> Times,
    IReadOnlyList<string> Chain);

/// <summary>
/// Замена прежнего <c>TagCollector</c> / VBA-макроса findrecursive: по отмеченным
/// операциям собирает теги и моменты начала/конца (для незакрытых — время разбора),
/// затем по неориентированному графу «тег источника ↔ тег приёмника» находит
/// связанные теги других операций смены и тоже добавляет их моменты времени.
/// <para>
/// В отличие от прежней версии моменты времени не фильтруются по периоду: в
/// результат попадают все операции, где встречается тег. Границы смен 08:01:00 и
/// 07:59:59 приводятся к 08:00:01 и 08:00:00 тех же суток — совместимость с
/// выгрузкой I-OMS и старым findrecursive.
/// </para>
/// </summary>
public static class DataLinkCollector
{
    public const int DefaultMaxDepth = 12;
    public const int DefaultMaxTags = 500;

    private static readonly StringComparer TagComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Собрать теги и моменты времени для DataLink.
    /// </summary>
    /// <param name="marked">Отмеченные операции — их теги становятся начальными (глубина 0).</param>
    /// <param name="all">Все операции смены: дают связи тегов и моменты времени.</param>
    /// <param name="processedAt">Время разбора: используется как конец для незакрытых операций.</param>
    /// <param name="maxDepth">Максимальная глубина цепочки в переходах тег → операция → тег.</param>
    /// <param name="maxTags">Максимум тегов в результате: сначала начальные, затем в порядке обхода.</param>
    public static IReadOnlyList<DataLinkSample> Collect(
        IEnumerable<Operation> marked,
        IEnumerable<Operation> all,
        DateTime processedAt,
        int maxDepth = DefaultMaxDepth,
        int maxTags = DefaultMaxTags)
    {
        ArgumentNullException.ThrowIfNull(marked);
        ArgumentNullException.ThrowIfNull(all);

        var markedList = marked.Where(op => op is not null).ToList();

        // Все операции: `all` плюс отмеченные, которых в `all` не оказалось (по ссылке/UID/строке).
        var ops = all.Where(op => op is not null).ToList();
        foreach (var op in markedList)
        {
            if (!ops.Any(existing => TagGraph.IsSameOperation(existing, op))) ops.Add(op);
        }

        // Каноническое написание тега: отмеченные операции — первыми, дальше по порядку all.
        var canonical = new Dictionary<string, string>(TagComparer);
        void Register(string? raw)
        {
            var tag = TagGraph.TrimTag(raw);
            if (tag is not null && !canonical.ContainsKey(tag)) canonical[tag] = tag;
        }

        var seeds = new List<string>();
        foreach (var op in markedList)
        {
            foreach (var raw in new[] { op.SourceTag, op.ReceiverTag })
            {
                var tag = TagGraph.TrimTag(raw);
                if (tag is null) continue;
                Register(tag);
                if (!seeds.Contains(tag, TagComparer)) seeds.Add(tag);
            }
        }
        foreach (var op in ops)
        {
            Register(op.SourceTag);
            Register(op.ReceiverTag);
        }
        string Canon(string tag) => canonical.TryGetValue(tag, out var name) ? name : tag;

        // Неориентированный граф: операция связывает тег источника и тег приёмника.
        var adjacency = new Dictionary<string, HashSet<string>>(TagComparer);
        void Link(string a, string b)
        {
            if (!adjacency.TryGetValue(a, out var from)) adjacency[a] = from = new HashSet<string>(TagComparer);
            from.Add(b);
            if (!adjacency.TryGetValue(b, out var back)) adjacency[b] = back = new HashSet<string>(TagComparer);
            back.Add(a);
        }
        foreach (var op in ops)
        {
            var s = TagGraph.TrimTag(op.SourceTag);
            var r = TagGraph.TrimTag(op.ReceiverTag);
            if (s is null || r is null) continue;
            var cs = Canon(s);
            var cr = Canon(r);
            if (TagComparer.Equals(cs, cr)) continue;
            Link(cs, cr);
        }

        // Моменты времени: для каждой операции, содержащей тег, — нормализованные
        // начало и конец (для незакрытой операции конец = время разбора).
        var times = new Dictionary<string, HashSet<DateTime>>(TagComparer);
        void AddTime(string tag, DateTime time)
        {
            if (!times.TryGetValue(tag, out var set)) times[tag] = set = new HashSet<DateTime>();
            set.Add(time);
        }
        foreach (var op in ops)
        {
            var s = TagGraph.TrimTag(op.SourceTag);
            var r = TagGraph.TrimTag(op.ReceiverTag);
            if (s is null && r is null) continue;
            var start = op.Start > DateTime.MinValue ? NormalizeStart(op.Start) : DateTime.MinValue;
            var end = NormalizeEnd(op.End ?? processedAt);
            foreach (var tag in new[] { s, r })
            {
                if (tag is null) continue;
                var c = Canon(tag);
                if (start > DateTime.MinValue) AddTime(c, start);
                AddTime(c, end);
            }
        }

        // Многоисточниковый BFS от начальных тегов. Цепочка — кратчайший путь от
        // ближайшего начального тега; соседи перебираются в устойчивом порядке.
        var orderedSeeds = seeds.OrderBy(t => t, TagComparer).ToList();
        var chains = new Dictionary<string, List<string>>(TagComparer);
        var discovery = new List<string>();
        var queue = new Queue<string>();
        foreach (var seed in orderedSeeds)
        {
            if (chains.ContainsKey(seed)) continue;
            chains[seed] = new List<string> { seed };
            discovery.Add(seed);
            queue.Enqueue(seed);
        }

        var depthLimit = Math.Max(0, maxDepth);
        while (queue.Count > 0)
        {
            var tag = queue.Dequeue();
            var chain = chains[tag];
            if (chain.Count - 1 >= depthLimit) continue;
            if (!adjacency.TryGetValue(tag, out var neighbours)) continue;
            foreach (var next in neighbours.OrderBy(n => n, TagComparer))
            {
                if (chains.ContainsKey(next)) continue;
                var nextChain = new List<string>(chain) { next };
                chains[next] = nextChain;
                discovery.Add(next);
                queue.Enqueue(next);
            }
        }

        // Ограничение: сначала начальные теги, затем теги в порядке обнаружения BFS.
        // Вывод — по алфавиту (без учёта регистра), как в прежнем TagCollector.
        var selected = discovery.Take(Math.Max(0, maxTags)).OrderBy(t => t, TagComparer).ToList();
        var result = new List<DataLinkSample>(selected.Count);
        foreach (var tag in selected)
        {
            var sampleTimes = times.TryGetValue(tag, out var set)
                ? (IReadOnlyList<DateTime>)set.OrderBy(t => t).ToList()
                : Array.Empty<DateTime>();
            result.Add(new DataLinkSample(tag, sampleTimes, chains[tag]));
        }
        return result;
    }

    /// <summary>
    /// Нормализация начала операции: граница смены 08:01:00 приводится к 08:00:01
    /// тех же суток (как в VBA findrecursive / старом TagCollector).
    /// </summary>
    public static DateTime NormalizeStart(DateTime value) =>
        value.TimeOfDay == new TimeSpan(8, 1, 0) ? value.Date.AddHours(8).AddSeconds(1) : value;

    /// <summary>
    /// Нормализация конца операции: граница смены 07:59:59 приводится к 08:00:00
    /// тех же суток (как в VBA findrecursive / старом TagCollector).
    /// </summary>
    public static DateTime NormalizeEnd(DateTime value) =>
        value.TimeOfDay == new TimeSpan(7, 59, 59) ? value.Date.AddHours(8) : value;
}
