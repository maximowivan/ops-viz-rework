using OpsVizRework.Core.Analysis;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Graph;

/// <summary>
/// Граф потоков массы: узлы — объекты, рёбра — перекачки. Раскладка слоями
/// (longest path по DAG) с уменьшением пересечений барицентром; для больших
/// «веерных» графов (много источников-листьев на приёмники) — компактная
/// кластерная сетка «листья → узел». Без зависимостей от UI.
/// </summary>
public sealed class FlowGraph
{
    public const double StandardNodeW = 200;
    public const double StandardNodeH = 66;
    public const double FanLeafW = 176;
    public const double FanLeafH = 52;
    public const double FanHubW = 190;
    public const double FanHubH = 66;

    private const double Pad = 28;
    private const double LayerGap = 112;
    private const double RowGap = 24;
    private const double BackBaseGap = 46;
    private const double BackLaneGap = 26;

    // Кластерная сетка для больших веерных графов.
    private const double FanLeafGapX = 10;
    private const double FanLeafGapY = 8;
    private const double FanHubLeftGap = 58;
    private const double FanCellGapX = 40;
    private const double FanCellGapY = 38;
    private const int FanMaxRowsPerColumn = 14;
    private const int FanMinNodes = 3;

    public List<FlowNode> Nodes { get; } = new();
    public List<FlowEdge> Edges { get; } = new();
    public GraphRect Bounds { get; private set; } = new(0, 0, 200, 200);

    public double MaxEdgeMass { get; private set; } = 1;
    public bool IsFanLayout { get; private set; }

    /// <summary>Сколько операций представлено на схеме (с учётом группировки — все операции рёбер).</summary>
    public int OperationCount { get; private set; }

    /// <summary>Сколько операций на схеме требуют внимания (критичные или разбаланс выше допуска).</summary>
    public int AttentionOperationCount { get; private set; }
    public int CriticalOperationCount { get; private set; }
    public int WarningOperationCount { get; private set; }

    public double ThresholdPct { get; private set; } = 5.0;

    private double _maxNodeThroughput = 1;

    // ================= построение =================

    public static FlowGraph Build(IEnumerable<Operation> operations, GraphOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        options ??= new GraphOptions();

        var graph = new FlowGraph();
        var nodeMap = new Dictionary<string, FlowNode>(StringComparer.OrdinalIgnoreCase);
        FlowNode Node(string name)
        {
            if (nodeMap.TryGetValue(name, out var existing)) return existing;
            var node = new FlowNode { Name = name, Kind = GraphObjectKinds.Infer(name) };
            nodeMap[name] = node;
            graph.Nodes.Add(node);
            return node;
        }

        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (options.Hidden is not null)
            foreach (var h in options.Hidden)
            {
                var t = h?.Trim();
                if (!string.IsNullOrEmpty(t)) hidden.Add(t);
            }

        var productFilter = options.ProductFilter?.Trim();
        var hasFilter = !string.IsNullOrEmpty(productFilter);

        // Хронологический порядок делает раскладку и нумерацию портов детерминированными.
        var kept = new List<Operation>();
        foreach (var op in operations.OrderBy(o => o.Start).ThenBy(o => o.RowNumber))
        {
            if (op is null) continue;
            var src = op.SourceName?.Trim() ?? "";
            var dst = op.ReceiverName?.Trim() ?? "";
            if (src.Length == 0 || dst.Length == 0) continue;
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) continue;
            if (hidden.Count > 0 && (hidden.Contains(src) || hidden.Contains(dst))) continue;
            if (hasFilter && !MatchesProduct(op, productFilter!)) continue;
            kept.Add(op);
        }

        if (options.GroupParallel)
        {
            var map = new Dictionary<string, FlowEdge>(StringComparer.OrdinalIgnoreCase);
            foreach (var op in kept)
            {
                var src = op.SourceName!.Trim();
                var dst = op.ReceiverName!.Trim();
                var key = src + "\u0001" + dst;
                if (!map.TryGetValue(key, out var edge))
                {
                    edge = new FlowEdge { Src = Node(src), Dst = Node(dst) };
                    map[key] = edge;
                    graph.Edges.Add(edge);
                }
                AddOperation(edge, op);
            }
        }
        else
        {
            foreach (var op in kept)
            {
                var edge = new FlowEdge { Src = Node(op.SourceName!.Trim()), Dst = Node(op.ReceiverName!.Trim()) };
                AddOperation(edge, op);
                graph.Edges.Add(edge);
            }
        }

        foreach (var edge in graph.Edges)
        {
            edge.Src.Out.Add(edge);
            edge.Dst.In.Add(edge);
            // Итоги узла — по ролям: «расход» объекта = массы источников его исходящих
            // операций, «приход» = массы приёмников входящих. Толщина/подпись ребра при
            // этом по-прежнему ориентируются на максимум сторон (edge.Mass), чтобы связь
            // с нулевой стороной не исчезала со схемы.
            edge.Src.OutMass += edge.SourceMass;
            edge.Dst.InMass += edge.ReceiverMass;
            edge.Src.Operations.AddRange(edge.Ops);
            edge.Dst.Operations.AddRange(edge.Ops);
            edge.MainProduct = edge.Products
                .OrderByDescending(p => p.Value)
                .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Key)
                .FirstOrDefault() ?? "";
        }

        foreach (var node in graph.Nodes)
        {
            node.Operations.Sort((a, b) =>
            {
                var byStart = a.Start.CompareTo(b.Start);
                return byStart != 0 ? byStart : a.RowNumber.CompareTo(b.RowNumber);
            });
        }

        graph.Nodes.RemoveAll(n => n.In.Count == 0 && n.Out.Count == 0);
        graph.MaxEdgeMass = graph.Edges.Count > 0 ? Math.Max(1, graph.Edges.Max(e => e.Mass)) : 1;
        graph.OperationCount = graph.Edges.Sum(e => e.Count);
        graph.MarkDivergence(options.ThresholdPct);
        graph.Layout();
        return graph;
    }

    private static bool MatchesProduct(Operation op, string product) =>
        string.Equals(op.SourceProduct?.Trim(), product, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(op.ReceiverProduct?.Trim(), product, StringComparison.OrdinalIgnoreCase);

    /// <summary>Продукт операции для схемы: продукт источника, иначе приёмника, иначе «—».</summary>
    public static string ProductOf(Operation op)
    {
        var s = op.SourceProduct?.Trim();
        if (!string.IsNullOrEmpty(s)) return s!;
        var r = op.ReceiverProduct?.Trim();
        return !string.IsNullOrEmpty(r) ? r! : "—";
    }

    private static void AddOperation(FlowEdge edge, Operation op)
    {
        var srcMass = op.SourceMass;
        var dstMass = op.ReceiverMass;
        var src = srcMass is { } s && !double.IsNaN(s) && !double.IsInfinity(s) && s > 0 ? s : 0;
        var dst = dstMass is { } d && !double.IsNaN(d) && !double.IsInfinity(d) && d > 0 ? d : 0;
        var mass = Math.Max(src, dst);
        if (double.IsNaN(mass) || double.IsInfinity(mass) || mass < 0) mass = 0;
        edge.SourceMass += src;
        edge.ReceiverMass += dst;
        edge.Mass += mass;
        edge.Count++;
        edge.Ops.Add(op);
        var product = ProductOf(op);
        edge.Products[product] = edge.Products.TryGetValue(product, out var m) ? m + mass : mass;
    }

    // ================= проблемные операции =================

    /// <summary>
    /// Пересчитывает счётчики критичных/предупреждающих операций на рёбрах и узлах
    /// под текущий допуск. Возвращает число операций, требующих внимания.
    /// </summary>
    public int MarkDivergence(double thresholdPct)
    {
        if (double.IsNaN(thresholdPct) || double.IsInfinity(thresholdPct) || thresholdPct < 0) thresholdPct = 5.0;
        ThresholdPct = thresholdPct;

        foreach (var node in Nodes)
        {
            node.CriticalOps = 0;
            node.WarningOps = 0;
            node.ManualOps = 0;
            node.OpenOps = 0;
        }

        var critical = 0;
        var warning = 0;
        var attention = 0;
        foreach (var edge in Edges)
        {
            edge.CriticalOps = 0;
            edge.WarningOps = 0;
            edge.ManualOps = 0;
            edge.OpenOps = 0;
            foreach (var op in edge.Ops)
            {
                var a = IssueAnalyzer.Analyze(op, thresholdPct);
                var isCritical = a.HasMissingMass || a.HasZeroMass;
                var isWarning = a.HasImbalance;
                if (isCritical) edge.CriticalOps++;
                if (isWarning) edge.WarningOps++;
                if (a.HasManualInput) edge.ManualOps++;
                if (a.IsOpen) edge.OpenOps++;
                if (isCritical) critical++;
                if (isWarning) warning++;
                if (isCritical || isWarning) attention++;
            }

            edge.Src.CriticalOps += edge.CriticalOps;
            edge.Src.WarningOps += edge.WarningOps;
            edge.Src.ManualOps += edge.ManualOps;
            edge.Src.OpenOps += edge.OpenOps;
            edge.Dst.CriticalOps += edge.CriticalOps;
            edge.Dst.WarningOps += edge.WarningOps;
            edge.Dst.ManualOps += edge.ManualOps;
            edge.Dst.OpenOps += edge.OpenOps;
        }

        CriticalOperationCount = critical;
        WarningOperationCount = warning;
        AttentionOperationCount = attention;
        return attention;
    }

    // ================= раскладка =================

    private void Layout()
    {
        if (Nodes.Count == 0)
        {
            Bounds = new GraphRect(0, 0, 200, 200);
            return;
        }

        IsFanLayout = TryLayoutFanForest();
        if (IsFanLayout)
        {
            foreach (var edge in Edges) edge.IsBack = false;
            Reroute();
            return;
        }

        LayoutLayered();
    }

    private void LayoutLayered()
    {
        MarkBackEdges();

        var layer = Nodes.ToDictionary(n => n, _ => 0);
        var changed = true;
        var guard = 0;
        while (changed && guard++ < Nodes.Count + 2)
        {
            changed = false;
            foreach (var edge in Edges)
            {
                if (edge.IsBack) continue;
                var next = layer[edge.Src] + 1;
                if (next > layer[edge.Dst])
                {
                    layer[edge.Dst] = next;
                    changed = true;
                }
            }
        }
        foreach (var node in Nodes)
        {
            node.Layer = layer[node];
            node.W = StandardNodeW;
            node.H = StandardNodeH;
        }

        var layerOrder = Nodes.GroupBy(n => n.Layer).OrderBy(g => g.Key).Select(g => g.Key).ToList();
        var layers = layerOrder
            .Select(key => Nodes.Where(n => n.Layer == key)
                .OrderByDescending(n => n.Throughput)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .ToList())
            .ToList();

        for (var pass = 0; pass < 6; pass++)
        {
            for (var i = 1; i < layers.Count; i++)
                OrderByBarycenter(layers[i], n => n.In.Where(e => !e.IsBack).Select(e => e.Src), layers[i - 1]);
            for (var i = layers.Count - 2; i >= 0; i--)
                OrderByBarycenter(layers[i], n => n.Out.Where(e => !e.IsBack).Select(e => e.Dst), layers[i + 1]);
        }

        _maxNodeThroughput = Math.Max(1, Nodes.Max(n => n.Throughput));
        var columnHeights = layers
            .Select(col => col.Sum(n => n.H) + RowGap * Math.Max(0, col.Count - 1))
            .ToList();
        var maxColumnHeight = columnHeights.Count > 0 ? columnHeights.Max() : 0;

        for (var i = 0; i < layers.Count; i++)
        {
            var y = Pad + (maxColumnHeight - columnHeights[i]) / 2;
            var order = 0;
            foreach (var node in layers[i])
            {
                node.Order = order++;
                node.X = Pad + i * (StandardNodeW + LayerGap);
                node.Y = y;
                y += node.H + RowGap;
            }
        }

        Reroute();
    }

    private static void OrderByBarycenter(
        List<FlowNode> column,
        Func<FlowNode, IEnumerable<FlowNode>> neighbors,
        List<FlowNode> reference)
    {
        var index = new Dictionary<FlowNode, int>();
        for (var i = 0; i < reference.Count; i++) index[reference[i]] = i;

        var keyed = column.Select((node, i) =>
        {
            var ns = neighbors(node).Where(index.ContainsKey).Select(x => index[x]).ToList();
            return (Node: node, Key: ns.Count == 0 ? (double)i : ns.Average(), Index: i);
        }).OrderBy(a => a.Key).ThenBy(a => a.Index).ToList();

        column.Clear();
        foreach (var item in keyed) column.Add(item.Node);
    }

    private sealed class DfsFrame
    {
        public required FlowNode Node;
        public int Index;
    }

    /// <summary>
    /// Возвратные рёбра: обход в глубину явным стеком (длинные цепочки не
    /// переполняют стек), ребро в «серый» узел — возвратное (цикл).
    /// </summary>
    private void MarkBackEdges()
    {
        var state = Nodes.ToDictionary(n => n, _ => 0);
        foreach (var edge in Edges) edge.IsBack = false;
        var stack = new Stack<DfsFrame>();
        foreach (var root in Nodes)
        {
            if (state[root] != 0) continue;
            state[root] = 1;
            stack.Push(new DfsFrame { Node = root, Index = 0 });
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                var outs = frame.Node.Out;
                if (frame.Index >= outs.Count)
                {
                    state[frame.Node] = 2;
                    stack.Pop();
                    continue;
                }
                var edge = outs[frame.Index++];
                var s = state[edge.Dst];
                if (s == 1) edge.IsBack = true;
                else if (s == 0)
                {
                    state[edge.Dst] = 1;
                    stack.Push(new DfsFrame { Node = edge.Dst, Index = 0 });
                }
            }
        }
    }

    // ---------- компактная кластерная сетка для больших веерных графов ----------

    /// <summary>
    /// Если граф — большой «веерный лес» (все объекты делятся на источники-листья
    /// с одним исходящим ребром и приёмники без исходящих рёбер), слоистая раскладка
    /// вытягивает сотни листьев в один столбец. Такие графы раскладываются сеткой
    /// кластеров: у каждого приёмника — свой столбец листьев слева, кластеры — по
    /// сетке. Рёбра остаются короткими и не пересекают чужие карточки.
    /// </summary>
    private bool TryLayoutFanForest()
    {
        if (Nodes.Count < FanMinNodes) return false;

        var hubs = new List<FlowNode>();
        var leaves = new List<FlowNode>();
        foreach (var node in Nodes)
        {
            if (node.Out.Count == 0 && node.In.Count > 0) hubs.Add(node);
            else if (node.In.Count == 0 && node.Out.Count == 1) leaves.Add(node);
            else return false;
        }
        if (hubs.Count == 0 || leaves.Count < 2) return false;
        if (hubs.Count + leaves.Count != Nodes.Count) return false;

        // Листья каждого узла: продукт ребра, затем имя — стабильный порядок.
        var hubInfos = hubs
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .Select(hub =>
            {
                var items = hub.In
                    .OrderBy(e => e.MainProduct, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Src.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(e => (Edge: e, Leaf: e.Src))
                    .ToList();
                var n = Math.Max(1, items.Count);
                var cols = (int)Math.Ceiling(n / (double)FanMaxRowsPerColumn);
                var rows = (int)Math.Ceiling(n / (double)cols);
                var cellW = cols * (FanLeafW + FanLeafGapX) - FanLeafGapX + FanHubLeftGap + FanHubW;
                var cellH = Math.Max(FanHubH, rows * (FanLeafH + FanLeafGapY) - FanLeafGapY);
                return (Hub: hub, Items: items, Cols: cols, Rows: rows, CellW: cellW, CellH: cellH);
            })
            .ToList();

        var maxCellW = hubInfos.Max(h => h.CellW);
        var maxCellH = hubInfos.Max(h => h.CellH);
        var hubCount = hubInfos.Count;

        // Подбираем число колонок сетки под пропорции рабочей области (~1.55:1).
        var bestCols = 1;
        var bestScore = double.NegativeInfinity;
        for (var cols = 1; cols <= Math.Min(hubCount, 16); cols++)
        {
            var rows = (int)Math.Ceiling(hubCount / (double)cols);
            var width = cols * maxCellW + (cols - 1) * FanCellGapX;
            var height = rows * maxCellH + (rows - 1) * FanCellGapY;
            var score = Math.Min(1.55 / width, 1.0 / height);
            if (score > bestScore + 1e-12) { bestScore = score; bestCols = cols; }
        }

        var gridCols = bestCols;
        var gridRows = (int)Math.Ceiling(hubCount / (double)gridCols);
        var colWidths = new double[gridCols];
        var rowHeights = new double[gridRows];
        for (var k = 0; k < hubInfos.Count; k++)
        {
            var c = k % gridCols;
            var r = k / gridCols;
            colWidths[c] = Math.Max(colWidths[c], hubInfos[k].CellW);
            rowHeights[r] = Math.Max(rowHeights[r], hubInfos[k].CellH);
        }

        var colX = new double[gridCols];
        var rowY = new double[gridRows];
        for (var c = 1; c < gridCols; c++) colX[c] = colX[c - 1] + colWidths[c - 1] + FanCellGapX;
        for (var r = 1; r < gridRows; r++) rowY[r] = rowY[r - 1] + rowHeights[r - 1] + FanCellGapY;

        for (var k = 0; k < hubInfos.Count; k++)
        {
            var info = hubInfos[k];
            var c = k % gridCols;
            var r = k / gridCols;
            var cellX = Pad + colX[c] + (colWidths[c] - info.CellW) / 2;
            var cellY = Pad + rowY[r] + (rowHeights[r] - info.CellH) / 2;

            var leafBlockH = info.Rows * (FanLeafH + FanLeafGapY) - FanLeafGapY;
            var leafTop = cellY + (info.CellH - leafBlockH) / 2;

            info.Hub.Layer = 1;
            info.Hub.W = FanHubW;
            info.Hub.H = FanHubH;
            info.Hub.X = cellX + info.Cols * (FanLeafW + FanLeafGapX) - FanLeafGapX + FanHubLeftGap;
            info.Hub.Y = cellY + (info.CellH - FanHubH) / 2;
            info.Hub.Order = 0;

            for (var i = 0; i < info.Items.Count; i++)
            {
                var leaf = info.Items[i].Leaf;
                var lc = i / info.Rows;
                var lr = i % info.Rows;
                leaf.Layer = 0;
                leaf.W = FanLeafW;
                leaf.H = FanLeafH;
                leaf.X = cellX + lc * (FanLeafW + FanLeafGapX);
                leaf.Y = leafTop + lr * (FanLeafH + FanLeafGapY);
                leaf.Order = i;
            }
        }

        return true;
    }

    // ================= маршруты и порты =================

    /// <summary>Пересчитать порты, толщину, кривые, стрелки и границы после перетаскивания узлов.</summary>
    public void Reroute()
    {
        if (Nodes.Count == 0)
        {
            Bounds = new GraphRect(0, 0, 200, 200);
            return;
        }

        foreach (var edge in Edges)
        {
            var ratio = MaxEdgeMass > 0 ? Math.Clamp(edge.Mass / MaxEdgeMass, 0, 1) : 0;
            edge.Thickness = Clamp(1.5 + 12.5 * Math.Sqrt(ratio), 1.5, 14);
        }

        foreach (var node in Nodes)
        {
            var outs = node.Out
                .OrderBy(e => e.Dst.Y + e.Dst.H / 2)
                .ThenBy(e => e.Dst.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var ins = node.In
                .OrderBy(e => e.Src.Y + e.Src.H / 2)
                .ThenBy(e => e.Src.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (var i = 0; i < outs.Count; i++) outs[i].SrcPortY = node.Y + node.H * (i + 1) / (outs.Count + 1);
            for (var i = 0; i < ins.Count; i++) ins[i].DstPortY = node.Y + node.H * (i + 1) / (ins.Count + 1);
        }

        var lane = 0;
        var bottom = Nodes.Max(n => n.Y + n.H);
        foreach (var edge in Edges)
        {
            if (!edge.IsBack)
            {
                var p0 = new GraphPoint(edge.Src.X + edge.Src.W, edge.SrcPortY);
                var p3 = new GraphPoint(edge.Dst.X, edge.DstPortY);
                var k = Math.Max(30, (p3.X - p0.X) * 0.5);
                edge.P0 = p0;
                edge.C1 = new GraphPoint(p0.X + k, p0.Y);
                edge.C2 = new GraphPoint(p3.X - k, p3.Y);
                edge.P3 = p3;
                edge.Samples = SampleBezier(edge.P0, edge.C1, edge.C2, edge.P3, 28);
            }
            else
            {
                var laneY = bottom + BackBaseGap + lane * BackLaneGap;
                lane++;
                var p0 = new GraphPoint(edge.Src.X + edge.Src.W / 2, edge.Src.Y + edge.Src.H);
                var p3 = new GraphPoint(edge.Dst.X + edge.Dst.W / 2, edge.Dst.Y + edge.Dst.H);
                edge.P0 = p0;
                edge.C1 = new GraphPoint(p0.X, laneY);
                edge.C2 = new GraphPoint(p3.X, laneY);
                edge.P3 = p3;
                edge.Samples = SampleBezier(edge.P0, edge.C1, edge.C2, edge.P3, 36);
            }
        }

        RecomputeBounds(lane);
    }

    private void RecomputeBounds(int backLanes)
    {
        if (Nodes.Count == 0) { Bounds = new GraphRect(0, 0, 200, 200); return; }
        var minX = Nodes.Min(n => n.X);
        var minY = Nodes.Min(n => n.Y);
        var maxX = Nodes.Max(n => n.X + n.W);
        var maxY = Nodes.Max(n => n.Y + n.H);
        if (backLanes > 0) maxY += BackBaseGap + backLanes * BackLaneGap + 16;
        Bounds = new GraphRect(
            minX - Pad,
            minY - Pad,
            (maxX - minX) + Pad * 2,
            (maxY - minY) + Pad * 2);
    }

    public static GraphPoint[] SampleBezier(GraphPoint p0, GraphPoint p1, GraphPoint p2, GraphPoint p3, int segments)
    {
        var points = new GraphPoint[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (double)segments;
            var u = 1 - t;
            points[i] = new GraphPoint(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
        }
        return points;
    }

    private static double Clamp(double value, double min, double max) =>
        value < min ? min : value > max ? max : value;

    // ================= поиск и цепочки =================

    public FlowNode? FindNode(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.Trim();
        foreach (var node in Nodes)
            if (string.Equals(node.Name, key, StringComparison.OrdinalIgnoreCase)) return node;
        return null;
    }

    public FlowEdge? FindEdge(string? srcName, string? dstName)
    {
        var src = FindNode(srcName);
        var dst = FindNode(dstName);
        if (src is null || dst is null) return null;
        foreach (var edge in Edges)
            if (ReferenceEquals(edge.Src, src) && ReferenceEquals(edge.Dst, dst)) return edge;
        return null;
    }

    /// <summary>Все рёбра, достижимые от узла вниз и/или вверх по потоку.</summary>
    public HashSet<FlowEdge> ChainEdges(FlowNode start, bool downstream, bool upstream)
    {
        var set = new HashSet<FlowEdge>();
        if (downstream) Walk(start, n => n.Out, set);
        if (upstream) Walk(start, n => n.In, set);
        return set;
    }

    /// <summary>Узлы всей цепочки выбранного объекта (сам объект, предки и потомки).</summary>
    public HashSet<FlowNode> ChainNodes(FlowNode start)
    {
        var set = new HashSet<FlowNode>();
        var queue = new Queue<FlowNode>();
        set.Add(start);
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var edge in node.In)
                if (set.Add(edge.Src)) queue.Enqueue(edge.Src);
            foreach (var edge in node.Out)
                if (set.Add(edge.Dst)) queue.Enqueue(edge.Dst);
        }
        return set;
    }

    /// <summary>Объект и его непосредственные соседи по потоку (в обе стороны).</summary>
    public HashSet<FlowNode> Neighborhood(FlowNode node, bool includeSelf = true)
    {
        var set = new HashSet<FlowNode>();
        if (includeSelf) set.Add(node);
        foreach (var edge in node.In) set.Add(edge.Src);
        foreach (var edge in node.Out) set.Add(edge.Dst);
        return set;
    }

    private static void Walk(FlowNode start, Func<FlowNode, List<FlowEdge>> next, HashSet<FlowEdge> set)
    {
        var queue = new Queue<FlowNode>();
        queue.Enqueue(start);
        var seen = new HashSet<FlowNode> { start };
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var edge in next(node))
            {
                if (!set.Add(edge)) continue;
                var other = ReferenceEquals(edge.Src, node) ? edge.Dst : edge.Src;
                if (seen.Add(other)) queue.Enqueue(other);
            }
        }
    }
}
