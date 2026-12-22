using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Graph;

/// <summary>
/// Навигация по цепочке на схеме. Ключевой момент: соседей и цепочку считаем по
/// ПОЛНОМУ графу (без учёта скрытых объектов), но с текущим фильтром продукта.
/// Иначе после первого двойного клика по объекту граф сужался бы до его соседей,
/// и следующий двойной клик по соседу упирался бы в «тупик» — дальше по цепочке
/// было бы не перейти. Так работает «идти по цепочке от соседа к соседу»:
/// каждый следующий двойной клик раскрывает соседей выбранного объекта в полном графе.
/// </summary>
public static class GraphNavigation
{
    /// <summary>Полный граф за период (скрытые объекты не учитываются, фильтр продукта и группировка — учитываются).</summary>
    public static FlowGraph BuildFullGraph(
        IEnumerable<Operation> operations,
        string? productFilter = null,
        bool groupParallel = false,
        double thresholdPct = 5.0) =>
        FlowGraph.Build(operations, new GraphOptions
        {
            GroupParallel = groupParallel,
            ProductFilter = productFilter,
            Hidden = null,
            ThresholdPct = thresholdPct
        });

    /// <summary>Объект и его непосредственные соседи по потоку (в обе стороны) из полного графа.</summary>
    public static HashSet<string> NeighborhoodNames(
        IEnumerable<Operation> operations,
        string focusObject,
        string? productFilter = null,
        bool groupParallel = false,
        double thresholdPct = 5.0)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { focusObject };
        var graph = BuildFullGraph(operations, productFilter, groupParallel, thresholdPct);
        var node = graph.FindNode(focusObject);
        if (node is null) return result;
        foreach (var neighbor in graph.Neighborhood(node))
            result.Add(neighbor.Name);
        return result;
    }

    /// <summary>Вся связная цепочка объекта (в обе стороны) из полного графа.</summary>
    public static HashSet<string> ChainNames(
        IEnumerable<Operation> operations,
        string focusObject,
        string? productFilter = null,
        bool groupParallel = false,
        double thresholdPct = 5.0)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { focusObject };
        var graph = BuildFullGraph(operations, productFilter, groupParallel, thresholdPct);
        var node = graph.FindNode(focusObject);
        if (node is null) return result;
        foreach (var member in graph.ChainNodes(node))
            result.Add(member.Name);
        return result;
    }
}
