using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace OpsVizRework.Services;

/// <summary>Системные диалоги выбора файлов (Avalonia StorageProvider).</summary>
public static class Dialogs
{
    private static readonly FilePickerFileType OperationsFileType = new("Выгрузка операций")
    {
        Patterns = new[] { "*.xlsx", "*.xlsm", "*.xls", "*.csv" }
    };

    public static async Task<string?> PickOperationsFileAsync(TopLevel? top)
    {
        if (top is null) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Открыть выгрузку операций",
            AllowMultiple = false,
            FileTypeFilter = new[] { OperationsFileType, FilePickerFileTypes.All }
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>Выбор папки (например, папки логов).</summary>
    public static async Task<string?> PickFolderAsync(TopLevel? top, string title, string? suggestedPath = null)
    {
        if (top is null) return null;
        IStorageFolder? start = null;
        if (!string.IsNullOrWhiteSpace(suggestedPath))
        {
            try { start = await top.StorageProvider.TryGetFolderFromPathAsync(suggestedPath); }
            catch { /* необязательная стартовая папка */ }
        }
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> PickSaveAsync(TopLevel? top, string title, string suggestedName, string extension, string typeName)
    {
        if (top is null) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = new[] { new FilePickerFileType(typeName) { Patterns = new[] { "*." + extension } } }
        });
        return file?.TryGetLocalPath();
    }

    public static Task<string?> PickCsvSaveAsync(TopLevel? top, string suggestedName) =>
        PickSaveAsync(top, "Сохранить CSV", suggestedName, "csv", "CSV");

    public static Task<string?> PickMarkdownSaveAsync(TopLevel? top, string suggestedName) =>
        PickSaveAsync(top, "Сохранить отчёт", suggestedName, "md", "Markdown");
}
