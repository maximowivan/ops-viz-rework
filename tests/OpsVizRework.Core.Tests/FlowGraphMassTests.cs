using OpsVizRework.Core.Graph;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Tests;

/// <summary>Итоги узлов схемы считаются по ролям, а толщина связи — по максимуму сторон.</summary>
public class FlowGraphMassTests
{
    private static Operation Op(string src, string dst, double? s, double? d) => new()
    {
        SourceName = src,
        ReceiverName = dst,
        Start = new DateTime(2026, 12, 22, 9, 0, 0),
        End = new DateTime(2026, 12, 22, 10, 0, 0),
        SourceProduct = "Бензин",
        ReceiverProduct = "Бензин",
        SourceMeasuredMass = s,
        ReceiverMeasuredMass = d
    };

    [Fact]
    public void Node_totals_use_role_masses_while_edge_mass_is_max()
    {
        var graph = FlowGraph.Build(new[]
        {
            Op("A", "B", 100, 90),
            Op("B", "C", 80, 70)
        }, new GraphOptions());

        var a = graph.Nodes.Single(n => n.Name == "A");
        var b = graph.Nodes.Single(n => n.Name == "B");
        var c = graph.Nodes.Single(n => n.Name == "C");
        var ab = graph.Edges.Single(e => e.Src == a && e.Dst == b);

        Assert.Equal(100, ab.Mass);
        Assert.Equal(100, ab.SourceMass);
        Assert.Equal(90, ab.ReceiverMass);
        Assert.Equal(100, a.OutMass);
        Assert.Equal(90, b.InMass);   // принято по приёмнику, а не максимум 100
        Assert.Equal(80, b.OutMass);  // отпущено по источнику
        Assert.Equal(70, c.InMass);
    }

    [Fact]
    public void Zero_side_does_not_hide_edge_but_contributes_zero_to_its_node_total()
    {
        var graph = FlowGraph.Build(new[] { Op("A", "B", 45, 0) }, new GraphOptions());

        var a = graph.Nodes.Single(n => n.Name == "A");
        var b = graph.Nodes.Single(n => n.Name == "B");
        var edge = Assert.Single(graph.Edges);
        Assert.Equal(45, edge.Mass);
        Assert.Equal(45, a.OutMass);
        Assert.Equal(0, b.InMass);
    }

    [Fact]
    public void Grouped_edge_sums_role_masses()
    {
        var graph = FlowGraph.Build(new[]
        {
            Op("A", "B", 100, 90),
            Op("A", "B", 50, 40)
        }, new GraphOptions { GroupParallel = true });

        var edge = Assert.Single(graph.Edges);
        Assert.Equal(2, edge.Count);
        Assert.Equal(150, edge.Mass);
        Assert.Equal(150, edge.SourceMass);
        Assert.Equal(130, edge.ReceiverMass);
        Assert.Equal(130, graph.Nodes.Single(n => n.Name == "B").InMass);
    }

    [Fact]
    public void Negative_or_missing_masses_are_treated_as_zero_for_node_totals()
    {
        var graph = FlowGraph.Build(new[]
        {
            Op("A", "B", -5, 30),
            Op("B", "C", null, 10)
        }, new GraphOptions());

        Assert.Equal(0, graph.Nodes.Single(n => n.Name == "A").OutMass);
        var b = graph.Nodes.Single(n => n.Name == "B");
        Assert.Equal(30, b.InMass);
        Assert.Equal(0, b.OutMass);
    }
}
