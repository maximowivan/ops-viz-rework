using OpsVizRework.Core.Config;
using OpsVizRework.Core.Import;
using Xunit;

namespace OpsVizRework.Core.Tests;

/// <summary>Приоритет sql.txt: рядом с exe → папка данных → настройки → строка по умолчанию.</summary>
public class SqlFilePriorityTests : IDisposable
{
    private readonly string _root;
    private readonly string _programDir;
    private readonly string _dataDir;

    public SqlFilePriorityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "OpsVizRework-cs-" + Guid.NewGuid().ToString("N"));
        _programDir = Path.Combine(_root, "program");
        _dataDir = Path.Combine(_root, "data");
        Directory.CreateDirectory(_programDir);
        Directory.CreateDirectory(_dataDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* временная папка */ }
    }

    private static string Norm(string raw) => SqlTransferLoader.NormalizeConnectionString(raw);

    [Fact]
    public void Sql_next_to_exe_has_priority_over_data_folder_and_settings()
    {
        File.WriteAllText(Path.Combine(_programDir, "sql.txt"), "Data Source=PROG;Initial Catalog=db;Integrated Security=SSPI");
        File.WriteAllText(Path.Combine(_dataDir, "sql.txt"), "Data Source=DATA;Initial Catalog=db;Integrated Security=SSPI");
        var settings = new AppSettings { ConnectionString = "Data Source=SETTINGS;Initial Catalog=db;Integrated Security=SSPI" };

        var cs = settings.ResolveConnectionString(_programDir, _dataDir, out var source);

        Assert.Equal(Norm("Data Source=PROG;Initial Catalog=db;Integrated Security=SSPI"), cs);
        Assert.StartsWith("sql.txt рядом с exe", source);
        Assert.Contains(_programDir, source);
    }

    [Fact]
    public void Data_folder_sql_is_used_when_program_folder_has_none()
    {
        File.WriteAllText(Path.Combine(_dataDir, "sql.txt"), "Data Source=DATA;Initial Catalog=db;Integrated Security=SSPI");
        var settings = new AppSettings { ConnectionString = "Data Source=SETTINGS;Initial Catalog=db;Integrated Security=SSPI" };

        var cs = settings.ResolveConnectionString(_programDir, _dataDir, out var source);

        Assert.Equal(Norm("Data Source=DATA;Initial Catalog=db;Integrated Security=SSPI"), cs);
        Assert.StartsWith("sql.txt в папке данных", source);
    }

    [Fact]
    public void Settings_are_used_when_there_is_no_sql_file()
    {
        var settings = new AppSettings { ConnectionString = "Data Source=SETTINGS;Initial Catalog=db;Integrated Security=SSPI" };

        var cs = settings.ResolveConnectionString(_programDir, _dataDir, out var source);

        Assert.Equal(Norm("Data Source=SETTINGS;Initial Catalog=db;Integrated Security=SSPI"), cs);
        Assert.Equal("строка из настроек приложения", source);
    }

    [Fact]
    public void Default_is_used_when_neither_sql_nor_settings_are_set()
    {
        var cs = new AppSettings().ResolveConnectionString(_programDir, _dataDir, out var source);

        Assert.Equal(Norm(SqlTransferLoader.DefaultConnectionString), cs);
        Assert.Equal("строка по умолчанию", source);
    }

    [Fact]
    public void Empty_sql_file_is_ignored_and_next_source_is_used()
    {
        File.WriteAllText(Path.Combine(_programDir, "sql.txt"), "   \r\n");
        File.WriteAllText(Path.Combine(_dataDir, "sql.txt"), "Data Source=DATA;Initial Catalog=db;Integrated Security=SSPI");
        var settings = new AppSettings { ConnectionString = "Data Source=SETTINGS;Initial Catalog=db;Integrated Security=SSPI" };

        var cs = settings.ResolveConnectionString(_programDir, _dataDir, out var source);

        Assert.Equal(Norm("Data Source=DATA;Initial Catalog=db;Integrated Security=SSPI"), cs);
        Assert.StartsWith("sql.txt в папке данных", source);
    }
}
