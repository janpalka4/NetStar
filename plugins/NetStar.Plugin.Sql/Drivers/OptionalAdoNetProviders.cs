using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using NetStar.Plugin.Sql.Dialects;
using NetStar.Plugin.Sql.ExecutionPlan;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Drivers;

/// <summary>
/// Dynamically loads ADO.NET database drivers (<c>Npgsql</c>, <c>Microsoft.Data.SqlClient</c>,
/// <c>MySqlConnector</c>, <c>Oracle.ManagedDataAccess.Core</c>, or optional <c>Net.IBM.Data.Db2</c>)
/// without introducing compile-time NuGet dependencies into the base distribution.
/// </summary>
public sealed class OptionalAdoNetDatabaseProvider(
    SqlDialectId dialect,
    string displayName,
    string assemblyName,
    string connectionTypeName,
    string packageHint,
    bool supportsLocalFile = false) : IDatabaseProvider
{
    public SqlDialectId Dialect { get; } = dialect;
    public string DisplayName { get; } = displayName;
    public bool SupportsLocalFile { get; } = supportsLocalFile;
    public string? DriverHint { get; } = $"Install optional driver package '{packageHint}' to enable live {displayName} connections.";

    public bool IsDriverAvailable => ResolveConnectionType() is not null;

    public async Task<IDatabaseConnection> OpenAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        var type = ResolveConnectionType()
            ?? throw new InvalidOperationException(
                $"{DisplayName} driver ('{assemblyName}') is not installed. {DriverHint}");

        var dbConn = (DbConnection)(Activator.CreateInstance(type)
            ?? throw new InvalidOperationException($"Failed to create '{connectionTypeName}' instance."));
        dbConn.ConnectionString = profile.ConnectionString ?? string.Empty;
        await dbConn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new AdoNetDatabaseConnection(profile, dbConn);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        if (!IsDriverAvailable)
        {
            return new ConnectionTestResult(false, DriverHint!, TimeSpan.Zero);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            await using var conn = await OpenAsync(profile, cancellationToken).ConfigureAwait(false);
            return new ConnectionTestResult(true, $"Connected to {DisplayName}.", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, ex.Message, sw.Elapsed);
        }
    }

    private Type? ResolveConnectionType()
    {
        try
        {
            var ownAlc = AssemblyLoadContext.GetLoadContext(typeof(OptionalAdoNetDatabaseProvider).Assembly);
            var asm = ownAlc?.Assemblies
                .FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));

            if (asm is null && ownAlc is not null)
            {
                try
                {
                    asm = ownAlc.LoadFromAssemblyName(new AssemblyName(assemblyName));
                }
                catch
                {
                    // Fall through to default context check below.
                }
            }

            asm ??= AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));
            asm ??= Assembly.Load(assemblyName);
            return asm.GetType(connectionTypeName, throwOnError: false);
        }
        catch
        {
            return null;
        }
    }
}

internal sealed class AdoNetDatabaseConnection(DatabaseConnectionProfile profile, DbConnection connection) : IDatabaseConnection
{
    private DbTransaction? _transaction;

    public DatabaseConnectionProfile Profile { get; } = profile;
    public bool IsInTransaction => _transaction is not null;

    public async Task<SqlQueryResult> ExecuteQueryAsync(
        string sql,
        SqlExecutionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = options?.CommandTimeoutSeconds ?? 30;
        cmd.Transaction = _transaction;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = new List<SqlColumnMeta>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(new SqlColumnMeta(reader.GetName(i), reader.GetDataTypeName(i)));
        }

        var rows = new List<object?[]>();
        var maxRows = options?.MaxRows ?? int.MaxValue;
        var offset = options?.Offset ?? 0;
        var hasMore = false;
        var idx = 0;

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (idx < offset)
            {
                idx++;
                continue;
            }

            if (rows.Count >= maxRows)
            {
                hasMore = true;
                break;
            }

            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
            idx++;
        }

        return new SqlQueryResult(columns, rows, reader.RecordsAffected, sw.Elapsed, hasMore);
    }

    public async Task<int> ExecuteNonQueryAsync(string sql, CancellationToken cancellationToken = default)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = _transaction;
        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        _transaction ??= await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is not null)
        {
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is not null)
        {
            await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }
    }

    public async Task<IReadOnlyList<DbDatabaseNode>> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        var tableSql = Profile.Dialect switch
        {
            SqlDialectId.PostgreSql => "SELECT table_schema, table_name, table_type FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY table_schema, table_name",
            SqlDialectId.MySql => "SELECT table_schema, table_name, table_type FROM information_schema.tables WHERE table_schema = DATABASE() ORDER BY table_name",
            SqlDialectId.TSql => "SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES ORDER BY TABLE_SCHEMA, TABLE_NAME",
            SqlDialectId.PlSql => "SELECT OWNER, TABLE_NAME, 'BASE TABLE' FROM ALL_TABLES ORDER BY OWNER, TABLE_NAME",
            SqlDialectId.Db2 => "SELECT TABSCHEMA, TABNAME, TYPE FROM SYSCAT.TABLES WHERE TYPE IN ('T','V') ORDER BY TABSCHEMA, TABNAME",
            _ => "SELECT 'main', name, type FROM sqlite_master"
        };

        var colSql = Profile.Dialect switch
        {
            SqlDialectId.PostgreSql => "SELECT table_schema, table_name, column_name, data_type, is_nullable FROM information_schema.columns WHERE table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY table_schema, table_name, ordinal_position",
            SqlDialectId.MySql => "SELECT table_schema, table_name, column_name, data_type, is_nullable FROM information_schema.columns WHERE table_schema = DATABASE() ORDER BY table_name, ordinal_position",
            SqlDialectId.TSql => "SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION",
            SqlDialectId.PlSql => "SELECT OWNER, TABLE_NAME, COLUMN_NAME, DATA_TYPE, NULLABLE FROM ALL_TAB_COLUMNS ORDER BY OWNER, TABLE_NAME, COLUMN_ID",
            SqlDialectId.Db2 => "SELECT TABSCHEMA, TABNAME, COLNAME, TYPENAME, NULLS FROM SYSCAT.COLUMNS ORDER BY TABSCHEMA, TABNAME, COLNO",
            _ => null
        };

        var dbName = string.IsNullOrWhiteSpace(Profile.DefaultDatabase) ? connection.Database : Profile.DefaultDatabase;
        var resolvedDbName = string.IsNullOrWhiteSpace(dbName) ? Profile.Name : dbName;

        // Preload columns indexed by (schema, table) so semantic completion knows every column immediately.
        var columnsByTable = new Dictionary<(string Schema, string Table), List<DbColumnDefinition>>();
        if (colSql is not null)
        {
            try
            {
                var colResult = await ExecuteQueryAsync(colSql, new SqlExecutionOptions { MaxRows = 15000 }, cancellationToken).ConfigureAwait(false);
                foreach (var row in colResult.Rows)
                {
                    var s = (Convert.ToString(row[0]) ?? "default").Trim();
                    var t = (Convert.ToString(row[1]) ?? string.Empty).Trim();
                    var cName = (Convert.ToString(row[2]) ?? string.Empty).Trim();
                    var cType = (Convert.ToString(row[3]) ?? "TEXT").Trim();
                    var nullStr = (Convert.ToString(row[4]) ?? "YES").Trim();
                    var isNull = nullStr is "YES" or "Y" or "1";
                    var key = (s.ToUpperInvariant(), t.ToUpperInvariant());
                    if (!columnsByTable.TryGetValue(key, out var list))
                    {
                        list = [];
                        columnsByTable[key] = list;
                    }

                    list.Add(new DbColumnDefinition(cName, cType, isNull));
                }
            }
            catch
            {
                // Continue with table names even if column introspection fails on restricted accounts.
            }
        }

        var result = await ExecuteQueryAsync(tableSql, new SqlExecutionOptions { MaxRows = 5000 }, cancellationToken).ConfigureAwait(false);
        var schemas = new List<DbSchemaNode>();
        foreach (var group in result.Rows.GroupBy(r => (Convert.ToString(r[0]) ?? "default").Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var gTables = new List<DbTableDefinition>();
            var gViews = new List<DbViewNode>();
            foreach (var row in group)
            {
                var name = (Convert.ToString(row[1]) ?? string.Empty).Trim();
                var type = Convert.ToString(row[2]) ?? "TABLE";
                if (type.Contains("VIEW", StringComparison.OrdinalIgnoreCase) || type == "V")
                {
                    gViews.Add(new DbViewNode(name));
                }
                else
                {
                    var cols = columnsByTable.TryGetValue((group.Key.ToUpperInvariant(), name.ToUpperInvariant()), out var loadedCols)
                        ? loadedCols
                        : [];
                    gTables.Add(new DbTableDefinition(new DbObjectRef(resolvedDbName, group.Key, name), cols, [], []));
                }
            }

            schemas.Add(new DbSchemaNode(group.Key, gTables, gViews, []));
        }

        return [new DbDatabaseNode(resolvedDbName, schemas)];
    }

    public async Task<DbTableDefinition> GetTableDefinitionAsync(DbObjectRef table, CancellationToken cancellationToken = default)
    {
        var dialect = SqlDialectRegistry.Get(Profile.Dialect);
        var cols = new List<DbColumnDefinition>();
        var sql = Profile.Dialect switch
        {
            SqlDialectId.PlSql => $"SELECT COLUMN_NAME, DATA_TYPE, NULLABLE FROM ALL_TAB_COLUMNS WHERE TABLE_NAME = '{table.Name.Replace("'", "''")}'",
            SqlDialectId.Db2 => $"SELECT COLNAME, TYPENAME, NULLS FROM SYSCAT.COLUMNS WHERE TABNAME = '{table.Name.Replace("'", "''")}'",
            _ => $"SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = '{table.Name.Replace("'", "''")}'"
        };

        var result = await ExecuteQueryAsync(sql, new SqlExecutionOptions { MaxRows = 1000 }, cancellationToken).ConfigureAwait(false);
        foreach (var row in result.Rows)
        {
            var name = Convert.ToString(row[0]) ?? string.Empty;
            var type = Convert.ToString(row[1]) ?? "TEXT";
            var nullableStr = Convert.ToString(row[2]) ?? "YES";
            var isNullable = nullableStr is "YES" or "Y" or "1";
            cols.Add(new DbColumnDefinition(name, type, isNullable));
        }

        return new DbTableDefinition(table, cols, [], []);
    }

    public async Task<SqlExecutionPlanNode?> GetExecutionPlanAsync(string sql, bool analyze = false, CancellationToken cancellationToken = default)
    {
        if (Profile.Dialect == SqlDialectId.TSql)
        {
            await ExecuteNonQueryAsync("SET SHOWPLAN_XML ON;", cancellationToken).ConfigureAwait(false);
            try
            {
                var tsqlResult = await ExecuteQueryAsync(sql, null, cancellationToken).ConfigureAwait(false);
                var xml = string.Join(Environment.NewLine, tsqlResult.Rows.Select(r => string.Join(" ", r.Select(c => Convert.ToString(c)))));
                return ExecutionPlanParser.Parse(Profile.Dialect, xml)
                       ?? (string.IsNullOrWhiteSpace(xml) ? null : new SqlExecutionPlanNode(xml));
            }
            finally
            {
                try
                {
                    await ExecuteNonQueryAsync("SET SHOWPLAN_XML OFF;", cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        var dialect = SqlDialectRegistry.Get(Profile.Dialect);
        var prefix = dialect.GetExplainPrefix(analyze);
        var result = await ExecuteQueryAsync(prefix + sql, null, cancellationToken).ConfigureAwait(false);
        var raw = string.Join(Environment.NewLine, result.Rows.Select(r => string.Join(" ", r.Select(c => Convert.ToString(c)))));
        return ExecutionPlanParser.Parse(Profile.Dialect, raw)
               ?? (string.IsNullOrWhiteSpace(raw) ? null : new SqlExecutionPlanNode(raw));
    }

    public async Task ApplyRowChangesAsync(
        DbObjectRef table,
        IReadOnlyList<SqlRowMutation> mutations,
        CancellationToken cancellationToken = default)
    {
        var dialect = SqlDialectRegistry.Get(Profile.Dialect);
        var fullName = string.IsNullOrWhiteSpace(table.Schema)
            ? dialect.QuoteIdentifier(table.Name)
            : $"{dialect.QuoteIdentifier(table.Schema)}.{dialect.QuoteIdentifier(table.Name)}";

        foreach (var m in mutations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (m.Kind)
            {
                case SqlRowMutationKind.Insert when m.ColumnValues is not null:
                {
                    var cols = string.Join(", ", m.ColumnValues.Keys.Select(dialect.QuoteIdentifier));
                    var vals = string.Join(", ", m.ColumnValues.Values.Select(FormatLiteral));
                    await ExecuteNonQueryAsync($"INSERT INTO {fullName} ({cols}) VALUES ({vals});", cancellationToken).ConfigureAwait(false);
                    break;
                }
                case SqlRowMutationKind.Update when m.ColumnValues is not null && m.KeyValues is not null:
                {
                    var sets = string.Join(", ", m.ColumnValues.Select(kv => $"{dialect.QuoteIdentifier(kv.Key)} = {FormatLiteral(kv.Value)}"));
                    var where = string.Join(" AND ", m.KeyValues.Select(kv => $"{dialect.QuoteIdentifier(kv.Key)} = {FormatLiteral(kv.Value)}"));
                    await ExecuteNonQueryAsync($"UPDATE {fullName} SET {sets} WHERE {where};", cancellationToken).ConfigureAwait(false);
                    break;
                }
                case SqlRowMutationKind.Delete when m.KeyValues is not null:
                {
                    var where = string.Join(" AND ", m.KeyValues.Select(kv => $"{dialect.QuoteIdentifier(kv.Key)} = {FormatLiteral(kv.Value)}"));
                    await ExecuteNonQueryAsync($"DELETE FROM {fullName} WHERE {where};", cancellationToken).ConfigureAwait(false);
                    break;
                }
            }
        }
    }

    private static string FormatLiteral(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "TRUE" : "FALSE",
        int or long or double or float or decimal => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "NULL",
        _ => $"'{(value.ToString() ?? string.Empty).Replace("'", "''")}'"
    };

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
    }
}
