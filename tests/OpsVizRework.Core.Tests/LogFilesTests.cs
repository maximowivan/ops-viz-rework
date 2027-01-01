using System.Text;
using OpsVizRework.Core.Logs;
using Xunit;

namespace OpsVizRework.Core.Tests;

/// <summary>Чтение и поиск по файлам журналов (вкладка «Логи») без UI.</summary>
public class LogFilesTests : IDisposable
{
    private readonly string _dir;

    public LogFilesTests()
    {
        LogFiles.EnsureEncodingProvider();
        _dir = Path.Combine(Path.GetTempPath(), "OpsVizRework-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* временная папка */ }
    }

    private string Write(string name, string text, Encoding encoding, DateTime modified)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, encoding.GetBytes(text));
        File.SetLastWriteTime(path, modified);
        return path;
    }

    [Fact]
    public void List_sorts_newest_first_and_returns_file_metadata()
    {
        var t0 = new DateTime(2027, 1, 2, 0, 0, 0);
        Write("log.txt.10", "old", new UTF8Encoding(false), t0);
        Write("log", "newest", new UTF8Encoding(false), t0.AddHours(2));
        Write("log.txt.2", "middle", new UTF8Encoding(false), t0.AddHours(1));

        var files = LogFiles.List(_dir);

        Assert.Equal(new[] { "log", "log.txt.2", "log.txt.10" }, files.Select(f => f.Name).ToArray());
        Assert.All(files, f => Assert.True(f.SizeBytes > 0));
        Assert.Equal(t0.AddHours(2), files[0].Modified);
        Assert.Equal(Path.Combine(_dir, "log"), files[0].FullPath);
    }

    [Fact]
    public void List_throws_for_missing_directory()
    {
        Assert.Throws<DirectoryNotFoundException>(() => LogFiles.List(Path.Combine(_dir, "нет-такой-папки")));
        Assert.Throws<DirectoryNotFoundException>(() => LogFiles.List(""));
    }

    [Fact]
    public void Decode_detects_utf8_and_windows1251()
    {
        var utf8 = new UTF8Encoding(false).GetBytes("Операция {ABC-123} прошла");
        Assert.Equal("Операция {ABC-123} прошла", LogFiles.Decode(utf8, out var enc1));
        Assert.Equal("UTF-8", enc1);

        var bom = Encoding.UTF8.GetPreamble().Concat(utf8).ToArray();
        Assert.Equal("Операция {ABC-123} прошла", LogFiles.Decode(bom, out var enc2));
        Assert.Contains("BOM", enc2);

        var cp1251 = Encoding.GetEncoding(1251).GetBytes("Ошибка архива: тег не найден");
        Assert.Equal("Ошибка архива: тег не найден", LogFiles.Decode(cp1251, out var enc3));
        Assert.Equal("Windows-1251", enc3);
    }

    [Fact]
    public void SplitLines_handles_crlf_lf_and_trailing_newline()
    {
        Assert.Empty(LogFiles.SplitLines(""));
        Assert.Equal(new[] { "a", "b" }, LogFiles.SplitLines("a\r\nb\r\n"));
        Assert.Equal(new[] { "a", "b", "c" }, LogFiles.SplitLines("a\r\nb\nc"));
        Assert.Equal(new[] { "a", "b" }, LogFiles.SplitLines("a\rb"));
    }

    [Fact]
    public void Search_finds_lines_by_uid_across_rotated_files_with_line_numbers()
    {
        var t0 = new DateTime(2027, 1, 2, 0, 0, 0);
        Write("log", "2027-01-02 02:00:01 INFO start\n2027-01-02 02:00:02 INFO UID {11111111-AAAA} создана операция\n", new UTF8Encoding(false), t0.AddHours(2));
        Write("log.txt.1", "2027-01-02 01:00:01 INFO UID {11111111-AAAA} закрыта\n2027-01-02 01:00:02 WARN другое\n", Encoding.GetEncoding(1251), t0.AddHours(1));
        Write("log.txt.2", "совсем другое\n", new UTF8Encoding(false), t0);

        var files = LogFiles.List(_dir);
        var result = LogFiles.Search(files, "11111111-aaaa", maxMatches: 100);

        Assert.False(result.Truncated);
        Assert.Equal(3, result.FilesScanned);
        Assert.Equal(2, result.Matches.Count);
        Assert.Equal(2, result.MatchedFiles);
        Assert.Equal("log", result.Matches[0].FileName);
        Assert.Equal(2, result.Matches[0].LineNumber);
        Assert.Contains("создана операция", result.Matches[0].Line);
        Assert.Equal("log.txt.1", result.Matches[1].FileName);
        Assert.Equal(1, result.Matches[1].LineNumber);
    }

    [Fact]
    public void Search_requires_all_tokens_in_same_line_and_ignores_case()
    {
        var t0 = new DateTime(2027, 1, 2, 0, 0, 0);
        Write("log", "UID ABC тег 252:M_R65:O\nUID ABC другой тег\nтег 252:M_R65:O без uid\n", new UTF8Encoding(false), t0);

        var result = LogFiles.Search(LogFiles.List(_dir), "uid abc  252:m_r65:o");

        var match = Assert.Single(result.Matches);
        Assert.Equal(1, match.LineNumber);
        Assert.Contains("252:M_R65:O", match.Line);
    }

    [Fact]
    public void Search_reports_truncation_and_respects_result_limit()
    {
        var sb = new StringBuilder();
        for (var i = 1; i <= 20; i++) sb.AppendLine("UID COMBO-42 строка " + i);
        Write("log", sb.ToString(), new UTF8Encoding(false), new DateTime(2027, 1, 2, 1, 0, 0));

        var result = LogFiles.Search(LogFiles.List(_dir), "COMBO-42", maxMatches: 5);

        Assert.True(result.Truncated);
        Assert.Equal(5, result.Matches.Count);
        Assert.Equal(1, result.Matches[0].LineNumber);
        Assert.Equal(5, result.Matches[^1].LineNumber);
    }

    [Fact]
    public void Search_returns_empty_for_blank_query_or_empty_file_list()
    {
        Write("log", "UID X", new UTF8Encoding(false), DateTime.Now);
        var files = LogFiles.List(_dir);
        Assert.Empty(LogFiles.Search(files, "   ").Matches);
        Assert.Empty(LogFiles.Search(Array.Empty<LogFileInfo>(), "UID").Matches);
    }

    [Fact]
    public void ReadAllText_reads_file_that_is_open_for_writing_by_another_handle()
    {
        var path = Path.Combine(_dir, "log");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Encoding.UTF8.GetBytes("UID OPEN-1\n");
        writer.Write(bytes, 0, bytes.Length);
        writer.Flush();

        var text = LogFiles.ReadAllText(path, out _);
        Assert.Contains("OPEN-1", text);
    }
}
