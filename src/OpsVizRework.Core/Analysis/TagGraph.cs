using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Analysis;

/// <summary>
/// Граф связей тегов через операции смены. Вершины — теги (без учёта регистра и
/// крайних пробелов), операция связывает тег источника и тег приёмника.
/// <para>
/// <see cref="BuildContext"/> отвечает на три вопроса разбора:
///  - какие теги связаны с прямыми тегами операции через другие операции (с объяснением пути);
///  - какие операции смены используют эти теги (глубина = минимальное число переходов);
///  - какие теги встречаются у того же объекта в других операциях, если у стороны
///    операции тег не указан (например, виртуальная линия).
/// Связь через другие операции — это только подсказка/направление для тренда,
/// а не подтверждение массы стороны.
/// </para>
/// </summary>
public static class TagGraph
{
    public const int DefaultMaxDepth = 2;
    public const int DefaultMaxRelatedTags = 16;
    public const int DefaultMaxRelatedOps = 12;
    public const int MaxSuggestionsPerSide = 3;

    private static readonly StringComparer TagComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Построить контекст связей для операции <paramref name="target"/> по всем
    /// операциям смены <paramref name="all"/>. Исходная операция в результаты не
    /// попадает (исключается по ссылке, UID и номеру строки). Если связей и
    /// подсказок нет — возвращается <see cref="TagContext.Empty"/>.
    /// </summary>
    /// <param name="target">Разбираемая операция.</param>
    /// <param name="all">Все операции смены (включая, как правило, саму целевую).</param>
    /// <param name="maxDepth">Максимальная глубина цепочки в переходах тег → операция → тег.</param>
    /// <param name="maxRelatedTags">Максимум связанных тегов в результате (сначала ближайшие).</param>
    /// <param name="maxRelatedOps">Максимум связанных операций в результате (сначала ближайшие).</param>
    public static TagContext BuildContext(
        Operation target,
        IEnumerable<Operation> all,
        int maxDepth = DefaultMaxDepth,
        int maxRelatedTags = DefaultMaxRelatedTags,
        int maxRelatedOps = DefaultMaxRelatedOps)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(all);

        var ordered = OrderOperations(all);
        var directTags = DirectTags(target);
        var otherOps = ordered.Where(op => !IsSameOperation(target, op)).ToList();

        // Каноническое написание тега: первое встреченное (прямые теги цели — первыми),
        // сравнение везде без учёта регистра.
        var canonical = new Dictionary<string, string>(TagComparer);
        void Register(string? raw)
        {
            var tag = TrimTag(raw);
            if (tag is not null && !canonical.ContainsKey(tag)) canonical[tag] = tag;
        }

        foreach (var tag in directTags) Register(tag);
        foreach (var op in otherOps)
        {
            Register(op.SourceTag);
            Register(op.ReceiverTag);
        }

        string Canon(string tag) => canonical.TryGetValue(tag, out var name) ? name : tag;

        // ---- Обход графа тегов от прямых тегов цели (BFS по переходам тег → операция → тег).
        var distance = new Dictionary<string, int>(TagComparer);
        var bridge = new Dictionary<string, Operation>(TagComparer);
        var discovered = new List<string>();
        foreach (var tag in directTags)
        {
            var c = Canon(tag);
            if (distance.TryAdd(c, 0)) discovered.Add(c);
        }

        var depthLimit = Math.Max(0, maxDepth);
        if (depthLimit > 0 && directTags.Count > 0)
        {
            var frontier = directTags.Select(Canon).Distinct(TagComparer).ToList();
            for (var depth = 0; depth < depthLimit && frontier.Count > 0; depth++)
            {
                var frontierSet = new HashSet<string>(frontier, TagComparer);
                var next = new List<string>();
                foreach (var op in otherOps)
                {
                    var s = TrimTag(op.SourceTag);
                    var r = TrimTag(op.ReceiverTag);
                    if (s is null || r is null) continue;
                    var cs = Canon(s);
                    var cr = Canon(r);
                    if (TagComparer.Equals(cs, cr)) continue;

                    if (frontierSet.Contains(cs) && !distance.ContainsKey(cr))
                    {
                        distance[cr] = depth + 1;
                        bridge[cr] = op;
                        discovered.Add(cr);
                        next.Add(cr);
                    }
                    else if (frontierSet.Contains(cr) && !distance.ContainsKey(cs))
                    {
                        distance[cs] = depth + 1;
                        bridge[cs] = op;
                        discovered.Add(cs);
                        next.Add(cs);
                    }
                }
                frontier = next;
            }
        }

        // ---- Связанные теги: глубина 1..maxDepth, порядок «глубина, затем тег».
        var relatedTags = distance
            .Where(kv => kv.Value >= 1)
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => kv.Key, TagComparer)
            .Take(Math.Max(0, maxRelatedTags))
            .Select(kv => new RelatedTag(kv.Key, kv.Value, BuildTagReason(kv.Value, bridge[kv.Key])))
            .ToList();

        // ---- Связанные операции: используют любой прямой или обнаруженный тег.
        // Глубина операции = 1 + минимальная глубина общего тега (прямой тег → 1).
        var relatedOps = new List<RelatedOperation>();
        foreach (var op in otherOps)
        {
            var shared = OperationTags(op)
                .Select(Canon)
                .Distinct(TagComparer)
                .Where(distance.ContainsKey)
                .Select(tag => (Tag: tag, Depth: distance[tag]))
                .OrderBy(x => x.Depth)
                .ThenBy(x => x.Tag, TagComparer)
                .ToList();
            if (shared.Count == 0) continue;
            relatedOps.Add(new RelatedOperation(
                op,
                shared[0].Depth + 1,
                shared.Select(x => x.Tag).ToList()));
        }

        // otherOps уже упорядочены по (Start, RowNumber, исходный порядок) — стабильная
        // сортировка по Depth сохраняет этот порядок внутри одной глубины.
        relatedOps = relatedOps
            .OrderBy(r => r.Depth)
            .ThenBy(r => r.Operation.Start)
            .ThenBy(r => r.Operation.RowNumber)
            .Take(Math.Max(0, maxRelatedOps))
            .ToList();

        // ---- Подсказки для сторон без тега: теги того же объекта в других операциях.
        var suggestions = new List<TagSuggestion>();
        suggestions.AddRange(SuggestForSide(target, otherOps, Side.Source));
        suggestions.AddRange(SuggestForSide(target, otherOps, Side.Receiver));

        if (suggestions.Count == 0 && relatedTags.Count == 0 && relatedOps.Count == 0)
            return TagContext.Empty;

        return new TagContext
        {
            Suggestions = suggestions,
            RelatedTags = relatedTags,
            RelatedOperations = relatedOps
        };
    }

    /// <summary>Тег без крайних пробелов; пустой/пробельный — null.</summary>
    public static string? TrimTag(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();

    /// <summary>Те же операции в устойчивом порядке: начало, номер строки, исходный порядок.</summary>
    private static List<Operation> OrderOperations(IEnumerable<Operation> all) =>
        all.Where(op => op is not null)
            .Select((op, index) => (Op: op, Index: index))
            .OrderBy(x => x.Op.Start)
            .ThenBy(x => x.Op.RowNumber)
            .ThenBy(x => x.Index)
            .Select(x => x.Op)
            .ToList();

    /// <summary>Прямые теги операции: источника и приёмника, без пустых и без повторов.</summary>
    private static List<string> DirectTags(Operation op)
    {
        var result = new List<string>(2);
        var seen = new HashSet<string>(TagComparer);
        foreach (var raw in new[] { op.SourceTag, op.ReceiverTag })
        {
            var tag = TrimTag(raw);
            if (tag is not null && seen.Add(tag)) result.Add(tag);
        }
        return result;
    }

    private static IEnumerable<string> OperationTags(Operation op)
    {
        var s = TrimTag(op.SourceTag);
        var r = TrimTag(op.ReceiverTag);
        if (s is not null) yield return s;
        if (r is not null) yield return r;
    }

    /// <summary>Та же операция: по ссылке, UID (без учёта регистра) или номеру строки.</summary>
    internal static bool IsSameOperation(Operation target, Operation candidate)
    {
        if (ReferenceEquals(target, candidate)) return true;
        if (!string.IsNullOrWhiteSpace(target.Uid))
        {
            var uid = target.Uid.Trim();
            var otherUid = candidate.Uid?.Trim();
            if (!string.IsNullOrWhiteSpace(otherUid) && string.Equals(uid, otherUid, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return target.RowNumber > 0 && candidate.RowNumber == target.RowNumber;
    }

    private static string BuildTagReason(int depth, Operation bridgeOp)
    {
        var label = OperationLabel(bridgeOp);
        return depth <= 1
            ? $"через операцию «{label}»"
            : $"через {depth} {OperationWord(depth)} (последняя — «{label}»)";
    }

    private static string OperationLabel(Operation op)
    {
        var source = string.IsNullOrWhiteSpace(op.SourceName) ? "источник" : op.SourceName.Trim();
        var receiver = string.IsNullOrWhiteSpace(op.ReceiverName) ? "приёмник" : op.ReceiverName.Trim();
        return $"{source} → {receiver}";
    }

    private static string OperationWord(int count)
    {
        var mod100 = count % 100;
        if (mod100 is >= 11 and <= 14) return "операций";
        return (count % 10) switch
        {
            1 => "операцию",
            2 or 3 or 4 => "операции",
            _ => "операций"
        };
    }

    private sealed class SuggestionCount
    {
        public required string Tag { get; init; }
        public int SameRole { get; set; }
        public int Total { get; set; }
    }

    private static List<TagSuggestion> SuggestForSide(Operation target, IReadOnlyList<Operation> otherOps, Side side)
    {
        var missingTag = side == Side.Source ? target.SourceTag : target.ReceiverTag;
        if (TrimTag(missingTag) is not null) return new List<TagSuggestion>();

        var objectRaw = side == Side.Source ? target.SourceName : target.ReceiverName;
        var objectName = objectRaw?.Trim();
        if (string.IsNullOrEmpty(objectName)) return new List<TagSuggestion>();

        // Кандидаты: тег, который несёт тот же объект в другой операции. Для стороны
        // «источник» это SourceTag операций, где объект — источник (та же роль), и
        // ReceiverTag операций, где объект — приёмник (другая роль). Для «приёмника» —
        // зеркально. Одна операция даёт не больше одного вхождения каждого тега.
        var counts = new Dictionary<string, SuggestionCount>(TagComparer);
        var order = new List<string>();
        foreach (var op in otherOps)
        {
            var opSource = op.SourceName?.Trim();
            var opReceiver = op.ReceiverName?.Trim();
            var sameRoleTag = side == Side.Source
                ? (string.Equals(opSource, objectName, StringComparison.OrdinalIgnoreCase) ? TrimTag(op.SourceTag) : null)
                : (string.Equals(opReceiver, objectName, StringComparison.OrdinalIgnoreCase) ? TrimTag(op.ReceiverTag) : null);
            var crossRoleTag = side == Side.Source
                ? (string.Equals(opReceiver, objectName, StringComparison.OrdinalIgnoreCase) ? TrimTag(op.ReceiverTag) : null)
                : (string.Equals(opSource, objectName, StringComparison.OrdinalIgnoreCase) ? TrimTag(op.SourceTag) : null);

            if (sameRoleTag is null && crossRoleTag is null) continue;

            // Если обе роли операции дали один и тот же тег — это одно вхождение с
            // приоритетом «та же роль».
            if (sameRoleTag is not null && crossRoleTag is not null &&
                TagComparer.Equals(sameRoleTag, crossRoleTag))
            {
                crossRoleTag = null;
            }

            foreach (var (tag, sameRole) in new[] { (Tag: sameRoleTag, SameRole: true), (Tag: crossRoleTag, SameRole: false) })
            {
                if (tag is null) continue;
                if (!counts.TryGetValue(tag, out var entry))
                {
                    entry = new SuggestionCount { Tag = tag };
                    counts[tag] = entry;
                    order.Add(tag);
                }
                entry.Total++;
                if (sameRole) entry.SameRole++;
            }
        }

        if (counts.Count == 0) return new List<TagSuggestion>();

        var reason = $"в других операциях объекта «{objectName}»";
        return order
            .Select(tag => counts[tag])
            .OrderByDescending(c => c.SameRole > 0 ? 1 : 0)
            .ThenByDescending(c => c.Total)
            .ThenBy(c => c.Tag, TagComparer)
            .Take(MaxSuggestionsPerSide)
            .Select(c => new TagSuggestion(c.Tag, side, reason, c.Total))
            .ToList();
    }
}
