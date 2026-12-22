namespace OpsVizRework.Core.Analysis;

public enum FindingSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Critical = 3
}

public enum Side
{
    Source,
    Receiver
}

/// <summary>Один диагностический факт/вывод с пояснением и рекомендуемым действием.</summary>
public sealed record Finding(
    string Code,
    FindingSeverity Severity,
    string Title,
    string Detail,
    string? Recommendation = null,
    Side? Side = null);

public static class SideExtensions
{
    public static string Ru(this Side side) => side == Side.Source ? "источник" : "приёмник";
    public static string RuGenitive(this Side side) => side == Side.Source ? "источника" : "приёмника";
    public static Side Opposite(this Side side) => side == Side.Source ? Side.Receiver : Side.Source;
}

