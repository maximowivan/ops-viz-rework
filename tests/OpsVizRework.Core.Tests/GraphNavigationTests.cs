using OpsVizRework.Core.Graph;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

/// <summary>Переходы по цепочке на схеме: соседи и цепочка считаются по полному графу.</summary>
public class GraphNavigationTests
{
    private static Operation Op(string src, string dst, string product = "Бензин") => new()
    {
        SourceName = src,
        ReceiverName = dst,
        Start = new DateTime(2026, 12, 22, 9, 0, 0),
        End = new DateTime(2026, 12, 22, 10, 0, 0),
        SourceProduct = product,
        ReceiverProduct = product,
        SourceMeasuredMass = 10,
        ReceiverMeasuredMass = 10
    };

    private static readonly Operation[] Chain =
    {
        Op("Резервуар A", "Установка B"),
        Op("Установка B", "Резервуар C"),
        Op("Резервуар C", "Установка D"),
        Op("Резервуар X", "Установка Y")
    };

    [Fact]
    public void Double_click_walk_expands_to_next_neighbour_in_full_graph()
    {
        // Первый двойной клик по B показывает A, B, C (соседей B).
        var aroundB = GraphNavigation.NeighborhoodNames(Chain, "Установка B");
        Assert.Equal(new[] { "Резервуар A", "Резервуар C", "Установка B" }, aroundB.OrderBy(x => x));

        // Второй двойной клик по C должен раскрыть D, хотя D небыл виден после первого шага.
        // Если считать соседей по уже урезанному графу (A,B,C), D потерялся бы — это и был «тупик».
        var aroundC = GraphNavigation.NeighborhoodNames(Chain, "Резервуар C");
        Assert.Contains("Установка D", aroundC);
        Assert.Equal(new[] { "Резервуар C", "Установка B", "Установка D" }, aroundC.OrderBy(x => x));

        // Шаг назад и дальше: из D снова виден C и его окружение.
        var aroundD = GraphNavigation.NeighborhoodNames(Chain, "Установка D");
        Assert.Contains("Резервуар C", aroundD);
        Assert.Equal(2, aroundD.Count);
        // Несвязанный компонент X→Y в фокус не попадает.
        Assert.DoesNotContain("Резервуар X", aroundD);
        Assert.DoesNotContain("Установка Y", aroundC);
    }

    [Fact]
    public void Only_chain_uses_full_graph_not_current_hidden_slice()
    {
        var chain = GraphNavigation.ChainNames(Chain, "Установка B");
        Assert.Equal(new[] { "Резервуар A", "Резервуар C", "Установка B", "Установка D" }, chain.OrderBy(x => x));
        Assert.DoesNotContain("Резервуар X", chain);
    }

    [Fact]
    public void Product_filter_limits_the_walk_to_filtered_operations()
    {
        var ops = new[]
        {
            Op("A", "B", "Бензин"),
            Op("B", "C", "Дизель"),
            Op("C", "D", "Бензин")
        };
        var benzene = GraphNavigation.NeighborhoodNames(ops, "B", productFilter: "Бензин");
        Assert.Contains("A", benzene);
        Assert.DoesNotContain("C", benzene); // связь B→C — дизельная и отфильтрована
        var all = GraphNavigation.NeighborhoodNames(ops, "C");
        Assert.Contains("B", all);
        Assert.Contains("D", all);
    }

    [Fact]
    public void Unknown_object_returns_itself()
    {
        var result = GraphNavigation.NeighborhoodNames(Chain, "Нет такого объекта");
        Assert.Equal(new[] { "Нет такого объекта" }, result);
    }
}
