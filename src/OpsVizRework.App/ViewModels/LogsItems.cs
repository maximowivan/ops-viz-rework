using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using OpsVizRework.Core.Logs;

namespace OpsVizRework.ViewModels;

/// <summary>Строка списка файлов на вкладке «Логи».</summary>
public sealed partial class LogFileItem : ObservableObject
{
    public LogFileItem(LogFileInfo info)
    {
        Info = info;
    }

    public LogFileInfo Info { get; }
    public string Name => Info.Name;
    public string ModifiedText => Info.Modified.ToString("dd.MM.yyyy HH:mm:ss");
    public string SizeText => LogFormatting.Size(Info.SizeBytes);
    public string ToolTip => $"{Info.Name}\n{Info.FullPath}\nИзменён: {ModifiedText} · {SizeText}";

    [ObservableProperty]
    private int _matchCount;

    partial void OnMatchCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(MatchBadgeText));
    }

    public bool HasMatches => MatchCount > 0;
    public string MatchBadgeText => MatchCount > 0 ? MatchCount.ToString() : "";
}

/// <summary>Строка просмотра файла журнала.</summary>
public sealed class LogLineItem
{
    public required int Number { get; init; }
    public required string NumberText { get; init; }
    public required string Text { get; init; }
    public required IBrush Background { get; init; }
}

/// <summary>Найденная строка журнала (результат поиска).</summary>
public sealed class LogResultItem
{
    public required string FileName { get; init; }
    public required string FullPath { get; init; }
    public required int LineNumber { get; init; }
    public required string Text { get; init; }
    public string Location => $"строка {LineNumber}";
    public string ToolTip => $"{FileName}:{LineNumber}\n{Text}";
}

public static class LogFormatting
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes + " Б";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " КБ";
        return (bytes / (1024.0 * 1024)).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " МБ";
    }
}
