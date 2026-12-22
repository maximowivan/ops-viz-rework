using System.Data;
using System.Data.OleDb;
using Microsoft.Data.SqlClient;

namespace OpsVizRework.Core.Import;

public sealed record AuditEntry(
    string TransferId,
    DateTime? ActionTime,
    string ActionType,
    string UserName,
    string ObjectId,
    string Changeset);

/// <summary>
/// История изменений операций: oms.Audit в iomsdb — как кнопка «Аудит» в Excel.
/// SqlClient, при неудаче — OLE DB (SQLOLEDB), как и выгрузка операций.
/// UID передаются параметрами (не подставляются в текст), порциями по
/// <see cref="ChunkSize"/>; для каждого — TRY_CONVERT(uniqueidentifier, ...),
/// чтобы некорректный UID не ронял весь запрос. Только SELECT.
/// </summary>
public static class AuditLoader
{
    /// <summary>Размер порции UID в одном запросе (как в OpsViz2).</summary>
    public const int ChunkSize = 300;

    /// <summary>Проверенный SQL аудита из OpsViz2; {0} — список TRY_CONVERT-параметров.</summary>
    public const string AuditSqlTemplate = """
        SELECT [TransferId], [ActionTime], [ActionType], [UserName], [ObjectId],
               CAST([Changeset] AS varchar(max)) AS [Changeset]
        FROM [iomsdb].[oms].[Audit]
        WHERE [TransferId] IN ({0})
        ORDER BY [ActionTime]
        """;

    /// <summary>
    /// SQL одного запроса аудита для порции из <paramref name="parameterCount"/> UID:
    /// SqlClient — @id0..@idN с TRY_CONVERT(uniqueidentifier, @idN);
    /// OLE DB — позиционные «?» с TRY_CONVERT(uniqueidentifier, ?). Только SELECT.
    /// </summary>
    public static string BuildAuditSql(int parameterCount, bool oleDb = false)
    {
        if (parameterCount <= 0) throw new ArgumentOutOfRangeException(nameof(parameterCount));
        var converted = string.Join(", ", Enumerable.Range(0, parameterCount)
            .Select(i => oleDb ? "TRY_CONVERT(uniqueidentifier, ?)" : $"TRY_CONVERT(uniqueidentifier, @id{i})"));
        return string.Format(AuditSqlTemplate, converted);
    }

    /// <summary>Очистка UID: trim, без пустых, без дублей (без учёта регистра), порядок сохраняется.</summary>
    public static List<string> NormalizeUids(IEnumerable<string?> uids)
    {
        var clean = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in uids ?? Array.Empty<string?>())
        {
            var uid = (raw ?? "").Trim();
            if (uid.Length == 0) continue;
            if (seen.Add(uid)) clean.Add(uid);
        }
        return clean;
    }

    public static List<AuditEntry> Load(IReadOnlyCollection<string> uids, string connectionString,
        CancellationToken cancellationToken = default)
    {
        var clean = NormalizeUids(uids ?? Array.Empty<string>());
        var result = new List<AuditEntry>();
        if (clean.Count == 0) return result;

        var normalized = SqlTransferLoader.NormalizeConnectionString(connectionString);
        var attempts = new List<string>();
        try
        {
            return LoadViaSqlClient(clean, normalized, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            attempts.Add("1) SqlClient: " + Flatten(ex));
        }

        try
        {
            return LoadViaOleDb(clean, normalized, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            attempts.Add("2) OLE DB (SQLOLEDB): " + Flatten(ex));
        }

        throw new DatabaseLoadException(attempts);
    }

    private static string Flatten(Exception ex) => ex.GetBaseException().Message.Replace(Environment.NewLine, " ").Trim();

    private static List<AuditEntry> LoadViaSqlClient(List<string> uids, string connectionString, CancellationToken ct)
    {
        var result = new List<AuditEntry>();
        using var connection = new SqlConnection(connectionString);
        connection.Open();

        foreach (var chunk in uids.Chunk(ChunkSize))
        {
            ct.ThrowIfCancellationRequested();
            var parameters = chunk.Select((uid, i) => new SqlParameter("@id" + i, SqlDbType.NVarChar, 100) { Value = uid }).ToList();
            var sql = BuildAuditSql(parameters.Count);

            using var command = new SqlCommand(sql, connection) { CommandTimeout = SqlTransferLoader.CommandTimeoutSec };
            command.Parameters.AddRange(parameters.ToArray());
            ReadEntries(command, result);
        }
        return result;
    }

    private static List<AuditEntry> LoadViaOleDb(List<string> uids, string connectionString, CancellationToken ct)
    {
        var result = new List<AuditEntry>();
        using var connection = new OleDbConnection(SqlTransferLoader.BuildOleDbConnectionString(connectionString));
        connection.Open();

        foreach (var chunk in uids.Chunk(ChunkSize))
        {
            ct.ThrowIfCancellationRequested();
            var parameters = chunk.Select((uid, i) => new OleDbParameter("id" + i, OleDbType.VarWChar) { Value = uid }).ToList();
            var sql = BuildAuditSql(parameters.Count, oleDb: true);

            using var command = new OleDbCommand(sql, connection) { CommandTimeout = SqlTransferLoader.CommandTimeoutSec };
            foreach (var parameter in parameters) command.Parameters.Add(parameter);
            ReadEntries(command, result);
        }
        return result;
    }

    private static void ReadEntries(IDbCommand command, List<AuditEntry> target)
    {
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            target.Add(new AuditEntry(
                Text(reader["TransferId"]),
                Date(reader["ActionTime"]),
                Text(reader["ActionType"]),
                Text(reader["UserName"]),
                Text(reader["ObjectId"]),
                Text(reader["Changeset"])));
        }
    }

    private static string Text(object value) => value is null or DBNull ? "" : Convert.ToString(value) ?? "";

    private static DateTime? Date(object value)
    {
        if (value is null or DBNull) return null;
        try
        {
            return Convert.ToDateTime(value);
        }
        catch
        {
            return null;
        }
    }
}
