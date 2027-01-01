using System.Text;

namespace OpsVizRework.Core.Logs;

/// <summary>Файл журнала в папке логов.</summary>
public sealed record LogFileInfo(string Name, string FullPath, long SizeBytes, DateTime Modified);

/// <summary>Строка журнала, совпавшая с поисковым запросом.</summary>
public sealed record LogMatch(string FileName, string FullPath, int LineNumber, string Line);

/// <summary>Итог поиска по файлам журналов.</summary>
public sealed record LogSearchResult(
    IReadOnlyList<LogMatch> Matches,
    bool Truncated,
    int FilesScanned,
    int FilesTotal,
    int SkippedFiles)
{
    /// <summary>Число файлов, в которых есть хотя бы одно совпадение.</summary>
    public int MatchedFiles => Matches.Select(m => m.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

/// <summary>
/// Чтение и поиск по текстовым файлам журналов (например, <c>C:\vpiems\Log</c>):
/// список файлов с ротацией <c>log</c>, <c>log.txt</c>, <c>log.txt.1</c>, …; просмотр содержимого
/// и поиск по нескольким словам (все должны встретиться в одной строке, без учёта регистра).
/// Кодировка определяется по BOM / строгому UTF-8, иначе Windows-1251.
/// </summary>
public static class LogFiles
{
    public const string DefaultDirectory = @"C:\vpiems\Log";
    public const int DefaultMaxMatches = 2000;
    public const int MaxLineDisplayLength = 600;

    private static readonly object EncodingSync = new();
    private static bool _encodingProviderRegistered;

    /// <summary>CodePages (Windows-1251) в .NET 8 требует регистрации провайдера.</summary>
    public static void EnsureEncodingProvider()
    {
        if (_encodingProviderRegistered) return;
        lock (EncodingSync)
        {
            if (_encodingProviderRegistered) return;
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { /* уже зарегистрирован */ }
            _encodingProviderRegistered = true;
        }
    }

    /// <summary>Список файлов папки: сначала самые свежие (по времени изменения), затем по имени.</summary>
    public static IReadOnlyList<LogFileInfo> List(string directory)
    {
        var dir = (directory ?? "").Trim().Trim('"');
        if (dir.Length == 0) throw new DirectoryNotFoundException("Папка логов не задана.");
        var di = new DirectoryInfo(dir);
        if (!di.Exists) throw new DirectoryNotFoundException("Папка не найдена: " + dir);
        return di.EnumerateFiles()
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new LogFileInfo(f.Name, f.FullName, f.Length, f.LastWriteTime))
            .ToList();
    }

    /// <summary>Прочитать файл целиком, не мешая процессу, который в него пишет.</summary>
    public static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream(fs.Length > int.MaxValue ? 0 : (int)Math.Max(0, fs.Length));
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Декодировать текст журнала: BOM → строгий UTF-8 → Windows-1251.</summary>
    public static string Decode(byte[] bytes, out string encodingName)
    {
        EnsureEncodingProvider();
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encodingName = "UTF-8 (BOM)";
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encodingName = "UTF-16 LE";
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encodingName = "UTF-16 BE";
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            encodingName = "UTF-8";
            return text;
        }
        catch (DecoderFallbackException)
        {
            try
            {
                encodingName = "Windows-1251";
                return Encoding.GetEncoding(1251).GetString(bytes);
            }
            catch
            {
                encodingName = "Latin-1";
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    /// <summary>Прочитать файл журнала как текст.</summary>
    public static string ReadAllText(string path, out string encodingName) =>
        Decode(ReadAllBytesShared(path), out encodingName);

    /// <summary>Разбить текст на строки (CRLF/LF/CR); завершающий перевод строки не даёт пустую строку.</summary>
    public static List<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return new List<string>();
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0 && normalized.EndsWith('\n')) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>
    /// Найти строки, содержащие все слова запроса (без учёта регистра), во всех файлах.
    /// Возвращает строки в порядке файлов (как в <paramref name="files"/>) и строк внутри файла.
    /// </summary>
    public static LogSearchResult Search(
        IReadOnlyList<LogFileInfo> files,
        string query,
        int maxMatches = DefaultMaxMatches,
        CancellationToken cancellationToken = default,
        Action<int, int>? progress = null)
    {
        var tokens = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (files is null || files.Count == 0 || tokens.Length == 0)
            return new LogSearchResult(Array.Empty<LogMatch>(), false, 0, files?.Count ?? 0, 0);
        if (maxMatches < 1) maxMatches = 1;

        var matches = new List<LogMatch>();
        var truncated = false;
        var scanned = 0;
        var skipped = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var text = ReadAllText(file.FullPath, out _);
                var lines = SplitLines(text);
                for (var i = 0; i < lines.Count; i++)
                {
                    if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var line = lines[i];
                    var ok = true;
                    foreach (var token in tokens)
                    {
                        if (line.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) { ok = false; break; }
                    }
                    if (!ok) continue;
                    if (matches.Count >= maxMatches) { truncated = true; break; }
                    var shown = line.Length > MaxLineDisplayLength ? line[..MaxLineDisplayLength] + "…" : line;
                    matches.Add(new LogMatch(file.Name, file.FullPath, i + 1, shown));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
            scanned++;
            progress?.Invoke(scanned, files.Count);
            if (truncated) break;
        }
        return new LogSearchResult(matches, truncated, scanned, files.Count, skipped);
    }
}
