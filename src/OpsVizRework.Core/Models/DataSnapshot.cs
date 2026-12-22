namespace OpsVizRework.Core.Models;

public enum DataOrigin
{
    Empty,
    Database,
    File,
    Demo
}

/// <summary>Загруженный срез данных и его происхождение.</summary>
public sealed class DataSnapshot
{
    public IReadOnlyList<Operation> Operations { get; init; } = Array.Empty<Operation>();
    public DataOrigin Origin { get; init; } = DataOrigin.Empty;
    public string SourceTitle { get; init; } = "";
    public string? SourcePath { get; init; }
    public DateRange? LoadedRange { get; init; }
    public DateTime LoadedAt { get; init; } = DateTime.Now;

    public bool IsDemo => Origin == DataOrigin.Demo;
    public bool IsDatabase => Origin == DataOrigin.Database;
    public bool IsFile => Origin == DataOrigin.File;

    public static DataSnapshot Empty { get; } = new();
}

