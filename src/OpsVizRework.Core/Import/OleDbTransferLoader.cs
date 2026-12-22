using System.Data.OleDb;
using OpsVizRework.Core.Models;

namespace OpsVizRework.Core.Import;

/// <summary>
/// Второй путь к базе — OLE DB с провайдером SQLOLEDB (он есть на рабочих
/// машинах вместе с Excel/ADODB). Нужен, когда SqlClient не может подключиться:
/// старый сертификат, старый TLS, политика безопасности, отсутствие SNI.
/// SQL — тот же проверенный SELECT из <see cref="TransferQuery.Sql"/>.
/// </summary>
public static class OleDbTransferLoader
{
    public const int CommandTimeoutSec = 200;

    /// <summary>
    /// Число позиционных параметров OLE DB для проверенного SELECT. В запросе три «?»:
    /// @startTime, затем @endTime дважды (для StartTime &lt;= @endTime и для
    /// EndTime &lt;= @endTime). В OpsViz2 в OLE DB-путь передавались только два
    /// параметра на три placeholder'а, поэтому запасной путь не мог выполниться;
    /// здесь endTime передаётся дважды в том же порядке.
    /// </summary>
    public const int OleDbParameterCount = 3;

    public static void TestConnection(string connectionString)
    {
        using var connection = new OleDbConnection(SqlTransferLoader.BuildOleDbConnectionString(connectionString));
        connection.Open();
    }

    /// <summary>Версия сервера через SQLOLEDB (для диагностики).</summary>
    public static string QueryServerVersion(string connectionString)
    {
        using var connection = new OleDbConnection(SqlTransferLoader.BuildOleDbConnectionString(connectionString));
        connection.Open();
        using var command = new OleDbCommand("SELECT @@VERSION", connection) { CommandTimeout = 30 };
        return Convert.ToString(command.ExecuteScalar()) ?? "";
    }

    /// <summary>SQL для OLE DB: именованные параметры @startTime/@endTime заменяются на позиционные «?».</summary>
    public static string BuildOleDbSql() => TransferQuery.Sql.Replace("@startTime", "?").Replace("@endTime", "?");

    public static List<Operation> Load(DateRange range, string connectionString, CancellationToken cancellationToken = default)
    {
        using var connection = new OleDbConnection(SqlTransferLoader.BuildOleDbConnectionString(connectionString));
        connection.Open();

        var sql = BuildOleDbSql();
        using var command = new OleDbCommand(sql, connection) { CommandTimeout = CommandTimeoutSec };
        command.Parameters.Add(new OleDbParameter("startTime", OleDbType.DBTimeStamp) { Value = range.From });
        command.Parameters.Add(new OleDbParameter("endTime", OleDbType.DBTimeStamp) { Value = range.To });
        // @endTime встречается в SQL дважды (StartTime <= @endTime и EndTime <= @endTime):
        // для позиционных «?» SQLOLEDB нужен третий параметр в том же порядке.
        command.Parameters.Add(new OleDbParameter("endTimeFilter", OleDbType.DBTimeStamp) { Value = range.To });

        using var reader = command.ExecuteReader();
        return TransferQuery.MapAll(reader, cancellationToken);
    }
}
