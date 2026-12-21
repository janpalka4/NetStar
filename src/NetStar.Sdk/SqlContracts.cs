namespace NetStar.Sdk;

public enum SqlDialectId
{
    PostgreSql,
    TSql,
    PlSql,
    MySql,
    Sqlite,
    Db2
}

public enum DatabaseConnectionMode
{
    Remote,
    LocalFile
}

public sealed record DatabaseConnectionProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Name { get; init; }
    public required SqlDialectId Dialect { get; init; }
    public DatabaseConnectionMode Mode { get; init; } = DatabaseConnectionMode.Remote;
    public string? ConnectionString { get; init; }
    public string? FilePath { get; init; }
    public string? DefaultDatabase { get; init; }
    public bool AutoCommit { get; init; } = true;
    public bool SafeModeEnabled { get; init; } = true;
    public bool ReadOnly { get; init; }
    public string? ColorTag { get; init; }
}

public sealed record ConnectionTestResult(bool Success, string Message, TimeSpan Duration);

public sealed record SqlExecutionOptions
{
    public int? MaxRows { get; init; } = 500;
    public int Offset { get; init; }
    public int CommandTimeoutSeconds { get; init; } = 30;
}

public sealed record SqlColumnMeta(string Name, string DataType, bool IsNullable = true, bool IsPrimaryKey = false);

public sealed record SqlQueryResult(
    IReadOnlyList<SqlColumnMeta> Columns,
    IReadOnlyList<object?[]> Rows,
    int AffectedRows,
    TimeSpan Duration,
    bool HasMoreRows = false,
    string? Message = null);

public sealed record DbObjectRef(string Database, string Schema, string Name, string Kind = "TABLE");

public sealed record DbColumnDefinition(
    string Name,
    string DataType,
    bool IsNullable = true,
    bool IsPrimaryKey = false,
    bool IsAutoIncrement = false,
    string? DefaultValue = null,
    string? Comment = null);

public sealed record DbForeignKeyDefinition(
    string Name,
    string SourceColumn,
    string TargetSchema,
    string TargetTable,
    string TargetColumn,
    string? OnDelete = null,
    string? OnUpdate = null);

public sealed record DbIndexDefinition(
    string Name,
    IReadOnlyList<string> Columns,
    bool IsUnique = false,
    bool IsPrimary = false);

public sealed record DbTableDefinition(
    DbObjectRef Ref,
    IReadOnlyList<DbColumnDefinition> Columns,
    IReadOnlyList<DbForeignKeyDefinition> ForeignKeys,
    IReadOnlyList<DbIndexDefinition> Indexes,
    IReadOnlyList<string>? CheckConstraints = null);

public sealed record DbViewNode(string Name, string? Definition = null);

public sealed record DbProcedureNode(string Name, string Kind = "PROCEDURE", string? Signature = null);

public sealed record DbSchemaNode(
    string Name,
    IReadOnlyList<DbTableDefinition> Tables,
    IReadOnlyList<DbViewNode> Views,
    IReadOnlyList<DbProcedureNode> Procedures);

public sealed record DbDatabaseNode(string Name, IReadOnlyList<DbSchemaNode> Schemas);

public enum SqlRowMutationKind
{
    Insert,
    Update,
    Delete
}

public sealed record SqlRowMutation(
    SqlRowMutationKind Kind,
    IReadOnlyDictionary<string, object?>? KeyValues,
    IReadOnlyDictionary<string, object?>? ColumnValues);

public sealed record SqlExecutionPlanNode(
    string Operation,
    string? ObjectName = null,
    string? IndexName = null,
    double? EstimatedCost = null,
    long? EstimatedRows = null,
    long? ActualRows = null,
    double? DurationMs = null,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<SqlExecutionPlanNode>? Children = null)
{
    public bool IsBottleneck =>
        (Warnings?.Count ?? 0) > 0 ||
        Operation.Contains("SCAN", StringComparison.OrdinalIgnoreCase) &&
        !Operation.Contains("INDEX", StringComparison.OrdinalIgnoreCase);
}

public enum SqlDiffKind
{
    Added,
    Removed,
    Modified
}

public sealed record DbSchemaDiffItem(
    SqlDiffKind Kind,
    string ObjectType,
    string ObjectName,
    string Description,
    string? SourceDetail = null,
    string? TargetDetail = null);

public sealed record DbSchemaDiffResult(
    IReadOnlyList<DbSchemaDiffItem> Items,
    string? GeneratedMigrationScript = null);

public sealed record DbDataDiffRow(
    SqlDiffKind Kind,
    string KeyDisplay,
    IReadOnlyDictionary<string, object?> SourceValues,
    IReadOnlyDictionary<string, object?> TargetValues,
    IReadOnlyList<string> ChangedColumns);

public sealed record DbDataDiffResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<DbDataDiffRow> Rows,
    string? GeneratedSyncScript = null);

public interface IDatabaseConnection : IAsyncDisposable
{
    DatabaseConnectionProfile Profile { get; }
    bool IsInTransaction { get; }

    Task<SqlQueryResult> ExecuteQueryAsync(
        string sql,
        SqlExecutionOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<int> ExecuteNonQueryAsync(string sql, CancellationToken cancellationToken = default);

    Task BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DbDatabaseNode>> GetCatalogAsync(CancellationToken cancellationToken = default);
    Task<DbTableDefinition> GetTableDefinitionAsync(DbObjectRef table, CancellationToken cancellationToken = default);
    Task<SqlExecutionPlanNode?> GetExecutionPlanAsync(string sql, bool analyze = false, CancellationToken cancellationToken = default);

    Task ApplyRowChangesAsync(
        DbObjectRef table,
        IReadOnlyList<SqlRowMutation> mutations,
        CancellationToken cancellationToken = default);
}

public interface IDatabaseProvider
{
    SqlDialectId Dialect { get; }
    string DisplayName { get; }
    bool SupportsLocalFile { get; }
    bool IsDriverAvailable { get; }
    string? DriverHint { get; }

    Task<IDatabaseConnection> OpenAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default);
    Task<ConnectionTestResult> TestConnectionAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default);
}

/// <summary>
/// Provides live access to the active database connection's cached schema catalog
/// so SQL language plugins can offer schema-aware autocompletion and semantic highlighting.
/// </summary>
public interface IDatabaseCatalogProvider
{
    event EventHandler? CatalogChanged;
    IReadOnlyList<DbDatabaseNode> GetActiveCatalog();
}
