using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using NetStar.Plugin.Sql.ExecutionPlan;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Drivers;

/// <summary>
/// Built-in, zero-dependency SQLite provider backed directly by native <c>sqlite3</c> (<c>libsqlite3.so.0</c>).
/// Supports local database files and <c>:memory:</c>, transactions, CRUD mutations, schema introspection,
/// and <c>EXPLAIN QUERY PLAN</c>.
/// </summary>
public sealed class SqliteDatabaseProvider : IDatabaseProvider
{
    public SqlDialectId Dialect => SqlDialectId.Sqlite;
    public string DisplayName => "SQLite";
    public bool SupportsLocalFile => true;
    public bool IsDriverAvailable { get; }
    public string? DriverHint => IsDriverAvailable ? null : "Requires system libsqlite3 (or Microsoft.Data.Sqlite).";

    public SqliteDatabaseProvider()
    {
        IsDriverAvailable = ProbeNativeSqlite();
    }

    public Task<IDatabaseConnection> OpenAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var conn = new SqliteNativeConnection(profile);
        return Task.FromResult<IDatabaseConnection>(conn);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await using var conn = await OpenAsync(profile, cancellationToken).ConfigureAwait(false);
            var res = await conn.ExecuteQueryAsync("SELECT sqlite_version() AS version;", cancellationToken: cancellationToken).ConfigureAwait(false);
            var ver = res.Rows.Count > 0 && res.Rows[0].Length > 0 ? Convert.ToString(res.Rows[0][0]) : "unknown";
            return new ConnectionTestResult(true, $"Connected to SQLite {ver}.", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, ex.Message, sw.Elapsed);
        }
    }

    private static bool ProbeNativeSqlite()
    {
        try
        {
            _ = SqliteNative.sqlite3_libversion();
            return true;
        }
        catch
        {
            return false;
        }
    }
}

internal static partial class SqliteNative
{
    private const string LibraryName = "sqlite3";

    public const int SQLITE_OK = 0;
    public const int SQLITE_ROW = 100;
    public const int SQLITE_DONE = 101;

    public const int SQLITE_INTEGER = 1;
    public const int SQLITE_FLOAT = 2;
    public const int SQLITE_TEXT = 3;
    public const int SQLITE_BLOB = 4;
    public const int SQLITE_NULL = 5;

    public const int SQLITE_OPEN_READONLY = 0x00000001;
    public const int SQLITE_OPEN_READWRITE = 0x00000002;
    public const int SQLITE_OPEN_CREATE = 0x00000004;

    static SqliteNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SqliteNative).Assembly, (name, assembly, path) =>
        {
            if (name != LibraryName)
            {
                return nint.Zero;
            }

            string[] candidates = OperatingSystem.IsWindows()
                ? ["sqlite3.dll", "e_sqlite3.dll"]
                : OperatingSystem.IsMacOS()
                    ? ["libsqlite3.dylib", "/usr/lib/libsqlite3.dylib"]
                    : ["libsqlite3.so.0", "libsqlite3.so", "/usr/lib/libsqlite3.so.0"];

            foreach (var candidate in candidates)
            {
                if (NativeLibrary.TryLoad(candidate, out var handle))
                {
                    return handle;
                }
            }

            return nint.Zero;
        });
    }

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_libversion();

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sqlite3_open_v2(string filename, out nint db, int flags, string? zVfs);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_close_v2(nint db);

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_errmsg(nint db);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_changes(nint db);

    [LibraryImport(LibraryName)]
    public static unsafe partial int sqlite3_prepare_v2(nint db, byte* sql, int nByte, out nint stmt, out byte* tail);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_step(nint stmt);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_finalize(nint stmt);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_column_count(nint stmt);

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_column_name(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_column_decltype(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_column_type(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial long sqlite3_column_int64(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial double sqlite3_column_double(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_column_text(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial nint sqlite3_column_blob(nint stmt, int col);

    [LibraryImport(LibraryName)]
    public static partial int sqlite3_column_bytes(nint stmt, int col);

    public static string GetError(nint db)
    {
        var ptr = sqlite3_errmsg(db);
        return ptr == nint.Zero ? "Unknown SQLite error." : Marshal.PtrToStringUTF8(ptr) ?? "Unknown SQLite error.";
    }
}

internal sealed class SqliteNativeConnection : IDatabaseConnection
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private nint _db;
    private bool _inTransaction;
    private bool _disposed;

    public DatabaseConnectionProfile Profile { get; }
    public bool IsInTransaction => _inTransaction;

    public SqliteNativeConnection(DatabaseConnectionProfile profile)
    {
        Profile = profile;
        var target = ResolveDataSource(profile);
        var flags = profile.ReadOnly
            ? SqliteNative.SQLITE_OPEN_READONLY
            : SqliteNative.SQLITE_OPEN_READWRITE | SqliteNative.SQLITE_OPEN_CREATE;

        var rc = SqliteNative.sqlite3_open_v2(target, out _db, flags, null);
        if (rc != SqliteNative.SQLITE_OK)
        {
            var err = _db != nint.Zero ? SqliteNative.GetError(_db) : $"SQLite open failed (code {rc}).";
            if (_db != nint.Zero)
            {
                SqliteNative.sqlite3_close_v2(_db);
                _db = nint.Zero;
            }

            throw new InvalidOperationException(err);
        }

        // Enable foreign keys by default.
        ExecuteNonQueryInternal("PRAGMA foreign_keys = ON;");
    }

    public async Task<SqlQueryResult> ExecuteQueryAsync(
        string sql,
        SqlExecutionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteQueryInternal(sql, options, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> ExecuteNonQueryAsync(string sql, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ExecuteNonQueryInternal(sql);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteNonQueryAsync("BEGIN TRANSACTION;", cancellationToken).ConfigureAwait(false);
        _inTransaction = true;
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteNonQueryAsync("COMMIT;", cancellationToken).ConfigureAwait(false);
        _inTransaction = false;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        await ExecuteNonQueryAsync("ROLLBACK;", cancellationToken).ConfigureAwait(false);
        _inTransaction = false;
    }

    public async Task<IReadOnlyList<DbDatabaseNode>> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tables = new List<DbTableDefinition>();
            var views = new List<DbViewNode>();

            var objects = ExecuteQueryInternal("SELECT type, name, sql FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type, name;", null, cancellationToken);
            foreach (var row in objects.Rows)
            {
                var type = Convert.ToString(row[0]) ?? string.Empty;
                var name = Convert.ToString(row[1]) ?? string.Empty;
                var ddl = Convert.ToString(row[2]);

                if (string.Equals(type, "table", StringComparison.OrdinalIgnoreCase))
                {
                    tables.Add(ReadTableDefinitionInternal(name));
                }
                else if (string.Equals(type, "view", StringComparison.OrdinalIgnoreCase))
                {
                    views.Add(new DbViewNode(name, ddl));
                }
            }

            var schema = new DbSchemaNode("main", tables, views, []);
            return [new DbDatabaseNode("main", [schema])];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DbTableDefinition> GetTableDefinitionAsync(DbObjectRef table, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ReadTableDefinitionInternal(table.Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SqlExecutionPlanNode?> GetExecutionPlanAsync(string sql, bool analyze = false, CancellationToken cancellationToken = default)
    {
        var result = await ExecuteQueryAsync($"EXPLAIN QUERY PLAN {sql}", null, cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder();
        foreach (var row in result.Rows)
        {
            if (row.Length >= 4)
            {
                sb.AppendLine(Convert.ToString(row[3]));
            }
        }

        return ExecutionPlanParser.ParseSqlitePlan(sb.ToString());
    }

    public async Task ApplyRowChangesAsync(
        DbObjectRef table,
        IReadOnlyList<SqlRowMutation> mutations,
        CancellationToken cancellationToken = default)
    {
        if (mutations.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var startedOwnTx = false;
        try
        {
            if (!_inTransaction)
            {
                ExecuteNonQueryInternal("BEGIN TRANSACTION;");
                startedOwnTx = true;
            }

            var quotedTable = QuoteId(table.Name);
            foreach (var m in mutations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (m.Kind)
                {
                    case SqlRowMutationKind.Insert when m.ColumnValues is not null:
                    {
                        var cols = string.Join(", ", m.ColumnValues.Keys.Select(QuoteId));
                        var vals = string.Join(", ", m.ColumnValues.Values.Select(FormatLiteral));
                        ExecuteNonQueryInternal($"INSERT INTO {quotedTable} ({cols}) VALUES ({vals});");
                        break;
                    }
                    case SqlRowMutationKind.Update when m.ColumnValues is not null && m.KeyValues is not null:
                    {
                        var sets = string.Join(", ", m.ColumnValues.Select(kv => $"{QuoteId(kv.Key)} = {FormatLiteral(kv.Value)}"));
                        var where = string.Join(" AND ", m.KeyValues.Select(kv => $"{QuoteId(kv.Key)} = {FormatLiteral(kv.Value)}"));
                        ExecuteNonQueryInternal($"UPDATE {quotedTable} SET {sets} WHERE {where};");
                        break;
                    }
                    case SqlRowMutationKind.Delete when m.KeyValues is not null:
                    {
                        var where = string.Join(" AND ", m.KeyValues.Select(kv => $"{QuoteId(kv.Key)} = {FormatLiteral(kv.Value)}"));
                        ExecuteNonQueryInternal($"DELETE FROM {quotedTable} WHERE {where};");
                        break;
                    }
                }
            }

            if (startedOwnTx)
            {
                ExecuteNonQueryInternal("COMMIT;");
            }
        }
        catch
        {
            if (startedOwnTx)
            {
                try { ExecuteNonQueryInternal("ROLLBACK;"); } catch { }
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private DbTableDefinition ReadTableDefinitionInternal(string tableName)
    {
        var columns = new List<DbColumnDefinition>();
        var colResult = ExecuteQueryInternal($"PRAGMA table_info({QuoteId(tableName)});", null, CancellationToken.None);
        foreach (var row in colResult.Rows)
        {
            var colName = Convert.ToString(row[1]) ?? string.Empty;
            var type = Convert.ToString(row[2]) ?? "TEXT";
            var notNull = Convert.ToInt64(row[3] ?? 0L) != 0;
            var def = row[4] is null ? null : Convert.ToString(row[4]);
            var pk = Convert.ToInt64(row[5] ?? 0L) != 0;
            columns.Add(new DbColumnDefinition(colName, type, !notNull, pk, pk && string.Equals(type, "INTEGER", StringComparison.OrdinalIgnoreCase), def));
        }

        var fks = new List<DbForeignKeyDefinition>();
        var fkResult = ExecuteQueryInternal($"PRAGMA foreign_key_list({QuoteId(tableName)});", null, CancellationToken.None);
        foreach (var row in fkResult.Rows)
        {
            var id = Convert.ToString(row[0]) ?? "0";
            var targetTable = Convert.ToString(row[2]) ?? string.Empty;
            var fromCol = Convert.ToString(row[3]) ?? string.Empty;
            var toCol = Convert.ToString(row[4]) ?? string.Empty;
            var onUpdate = Convert.ToString(row[5]);
            var onDelete = Convert.ToString(row[6]);
            fks.Add(new DbForeignKeyDefinition($"fk_{tableName}_{id}", fromCol, "main", targetTable, toCol, onDelete, onUpdate));
        }

        var indexes = new List<DbIndexDefinition>();
        var idxList = ExecuteQueryInternal($"PRAGMA index_list({QuoteId(tableName)});", null, CancellationToken.None);
        foreach (var row in idxList.Rows)
        {
            var idxName = Convert.ToString(row[1]) ?? string.Empty;
            var unique = Convert.ToInt64(row[2] ?? 0L) != 0;
            var origin = Convert.ToString(row[3]);
            var idxCols = new List<string>();
            var info = ExecuteQueryInternal($"PRAGMA index_info({QuoteId(idxName)});", null, CancellationToken.None);
            foreach (var ir in info.Rows)
            {
                if (ir[2] is not null)
                {
                    idxCols.Add(Convert.ToString(ir[2])!);
                }
            }

            indexes.Add(new DbIndexDefinition(idxName, idxCols, unique, origin == "pk"));
        }

        return new DbTableDefinition(new DbObjectRef("main", "main", tableName), columns, fks, indexes);
    }

    private unsafe SqlQueryResult ExecuteQueryInternal(string sql, SqlExecutionOptions? options, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sw = Stopwatch.StartNew();
        var maxRows = options?.MaxRows ?? int.MaxValue;
        var offset = options?.Offset ?? 0;

        var columns = new List<SqlColumnMeta>();
        var rows = new List<object?[]>();
        var hasMore = false;
        var totalAffected = 0;

        var utf8 = Encoding.UTF8.GetBytes(sql + '\0');
        fixed (byte* startPtr = utf8)
        {
            var ptr = startPtr;
            var endPtr = startPtr + utf8.Length - 1;

            while (ptr < endPtr)
            {
                ct.ThrowIfCancellationRequested();
                // Skip leading whitespace before calling sqlite3_prepare_v2
                while (ptr < endPtr && *ptr is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                {
                    ptr++;
                }

                if (ptr >= endPtr)
                {
                    break;
                }

                var remainingBytes = (int)(endPtr - ptr);
                var rc = SqliteNative.sqlite3_prepare_v2(_db, ptr, remainingBytes, out var stmt, out var tail);
                if (rc != SqliteNative.SQLITE_OK)
                {
                    throw new InvalidOperationException(SqliteNative.GetError(_db));
                }

                try
                {
                    if (stmt != nint.Zero)
                    {
                        var colCount = SqliteNative.sqlite3_column_count(stmt);
                        if (colCount > 0)
                        {
                            columns.Clear();
                            rows.Clear();
                            hasMore = false;

                            for (var c = 0; c < colCount; c++)
                            {
                                var name = Marshal.PtrToStringUTF8(SqliteNative.sqlite3_column_name(stmt, c)) ?? $"col{c}";
                                var type = Marshal.PtrToStringUTF8(SqliteNative.sqlite3_column_decltype(stmt, c)) ?? string.Empty;
                                columns.Add(new SqlColumnMeta(name, type));
                            }

                            var rowIdx = 0;
                            while (true)
                            {
                                ct.ThrowIfCancellationRequested();
                                var stepRc = SqliteNative.sqlite3_step(stmt);
                                if (stepRc == SqliteNative.SQLITE_ROW)
                                {
                                    if (rowIdx < offset)
                                    {
                                        rowIdx++;
                                        continue;
                                    }

                                    if (rows.Count >= maxRows)
                                    {
                                        hasMore = true;
                                        break;
                                    }

                                    var values = new object?[colCount];
                                    for (var c = 0; c < colCount; c++)
                                    {
                                        values[c] = ReadColumnValue(stmt, c);
                                    }

                                    rows.Add(values);
                                    rowIdx++;
                                }
                                else if (stepRc == SqliteNative.SQLITE_DONE)
                                {
                                    break;
                                }
                                else
                                {
                                    throw new InvalidOperationException(SqliteNative.GetError(_db));
                                }
                            }
                        }
                        else
                        {
                            var stepRc = SqliteNative.sqlite3_step(stmt);
                            if (stepRc != SqliteNative.SQLITE_DONE && stepRc != SqliteNative.SQLITE_ROW)
                            {
                                throw new InvalidOperationException(SqliteNative.GetError(_db));
                            }

                            totalAffected += SqliteNative.sqlite3_changes(_db);
                        }
                    }
                }
                finally
                {
                    if (stmt != nint.Zero)
                    {
                        SqliteNative.sqlite3_finalize(stmt);
                    }
                }

                if (tail == null || tail <= ptr)
                {
                    break;
                }

                ptr = tail;
            }
        }

        return new SqlQueryResult(columns, rows, totalAffected, sw.Elapsed, hasMore);
    }

    private int ExecuteNonQueryInternal(string sql)
    {
        var result = ExecuteQueryInternal(sql, null, CancellationToken.None);
        return result.AffectedRows;
    }

    private static object? ReadColumnValue(nint stmt, int col) => SqliteNative.sqlite3_column_type(stmt, col) switch
    {
        SqliteNative.SQLITE_INTEGER => SqliteNative.sqlite3_column_int64(stmt, col),
        SqliteNative.SQLITE_FLOAT => SqliteNative.sqlite3_column_double(stmt, col),
        SqliteNative.SQLITE_TEXT => Marshal.PtrToStringUTF8(SqliteNative.sqlite3_column_text(stmt, col)),
        SqliteNative.SQLITE_BLOB => ReadBlob(stmt, col),
        _ => null
    };

    private static byte[] ReadBlob(nint stmt, int col)
    {
        var ptr = SqliteNative.sqlite3_column_blob(stmt, col);
        var len = SqliteNative.sqlite3_column_bytes(stmt, col);
        if (ptr == nint.Zero || len <= 0)
        {
            return [];
        }

        var buffer = new byte[len];
        Marshal.Copy(ptr, buffer, 0, len);
        return buffer;
    }

    private static string ResolveDataSource(DatabaseConnectionProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.FilePath))
        {
            return profile.FilePath;
        }

        if (!string.IsNullOrWhiteSpace(profile.ConnectionString))
        {
            var cs = profile.ConnectionString;
            foreach (var part in cs.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0)
                {
                    var key = part[..eq].Trim();
                    if (key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Filename", StringComparison.OrdinalIgnoreCase))
                    {
                        return part[(eq + 1)..].Trim();
                    }
                }
            }

            return cs;
        }

        return ":memory:";
    }

    private static string QuoteId(string name) => $"\"{name.Replace("\"", "\"\"")}\"";

    private static string FormatLiteral(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "1" : "0",
        int or long or double or float or decimal => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL",
        byte[] bytes => $"X'{Convert.ToHexString(bytes)}'",
        _ => $"'{(value.ToString() ?? string.Empty).Replace("'", "''")}'"
    };

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_db != nint.Zero)
            {
                SqliteNative.sqlite3_close_v2(_db);
                _db = nint.Zero;
            }

            _gate.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
