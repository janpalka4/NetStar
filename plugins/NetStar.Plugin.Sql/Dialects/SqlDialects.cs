using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Dialects;

public interface ISqlDialect
{
    SqlDialectId Id { get; }
    string DisplayName { get; }
    char IdentifierQuoteOpen { get; }
    char IdentifierQuoteClose { get; }
    bool SupportsDollarQuotedStrings { get; }
    bool SupportsBacktickIdentifiers { get; }
    bool SupportsBracketIdentifiers { get; }
    bool SupportsLocalFile { get; }
    string[] LocalFileExtensions { get; }
    IReadOnlySet<string> Keywords { get; }
    IReadOnlyList<string> DataTypes { get; }
    IReadOnlyList<string> Functions { get; }

    string QuoteIdentifier(string name);
    string FormatPagedSelect(string tableOrQuery, int limit, int offset);
    string GetExplainPrefix(bool analyze);
}

public abstract class SqlDialectBase : ISqlDialect
{
    protected static readonly string[] CommonKeywords =
    [
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE",
        "CREATE", "ALTER", "DROP", "TABLE", "VIEW", "INDEX", "UNIQUE", "PRIMARY", "KEY",
        "FOREIGN", "REFERENCES", "CONSTRAINT", "CHECK", "DEFAULT", "NULL", "NOT", "AND",
        "OR", "IN", "IS", "LIKE", "BETWEEN", "EXISTS", "CASE", "WHEN", "THEN", "ELSE",
        "END", "AS", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER",
        "CROSS", "UNION", "ALL", "INTERSECT", "EXCEPT", "DISTINCT", "GROUP", "BY", "HAVING",
        "ORDER", "ASC", "DESC", "LIMIT", "OFFSET", "WITH", "RECURSIVE", "BEGIN", "COMMIT",
        "ROLLBACK", "TRANSACTION", "TRUNCATE", "EXPLAIN", "ANALYZE", "TRUE", "FALSE",
        "CAST", "COALESCE", "COUNT", "SUM", "AVG", "MIN", "MAX", "SCHEMA", "DATABASE",
        "PROCEDURE", "FUNCTION", "TRIGGER", "RETURNS", "RETURN", "DECLARE", "IF", "ELSIF",
        "WHILE", "FOR", "LOOP", "CALL", "EXECUTE", "EXEC", "GRANT", "REVOKE"
    ];

    protected static readonly string[] CommonFunctions =
    [
        "COUNT(*)", "SUM(expr)", "AVG(expr)", "MIN(expr)", "MAX(expr)",
        "COALESCE(a, b)", "NULLIF(a, b)", "CAST(expr AS type)", "LOWER(str)",
        "UPPER(str)", "LENGTH(str)", "SUBSTRING(str, start, len)", "TRIM(str)",
        "ROUND(num, digits)", "ABS(num)", "ROW_NUMBER() OVER ()", "RANK() OVER ()"
    ];

    public abstract SqlDialectId Id { get; }
    public abstract string DisplayName { get; }
    public virtual char IdentifierQuoteOpen => '"';
    public virtual char IdentifierQuoteClose => '"';
    public virtual bool SupportsDollarQuotedStrings => false;
    public virtual bool SupportsBacktickIdentifiers => false;
    public virtual bool SupportsBracketIdentifiers => false;
    public virtual bool SupportsLocalFile => false;
    public virtual string[] LocalFileExtensions => [];
    public abstract IReadOnlySet<string> Keywords { get; }
    public abstract IReadOnlyList<string> DataTypes { get; }
    public virtual IReadOnlyList<string> Functions => CommonFunctions;

    public virtual string QuoteIdentifier(string name)
    {
        var escaped = name.Replace(IdentifierQuoteClose.ToString(), $"{IdentifierQuoteClose}{IdentifierQuoteClose}");
        return $"{IdentifierQuoteOpen}{escaped}{IdentifierQuoteClose}";
    }

    public virtual string FormatPagedSelect(string tableOrQuery, int limit, int offset) =>
        $"SELECT * FROM {tableOrQuery} LIMIT {limit} OFFSET {offset}";

    public virtual string GetExplainPrefix(bool analyze) =>
        analyze ? "EXPLAIN ANALYZE " : "EXPLAIN ";
}

public sealed class PostgreSqlDialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.PostgreSql;
    public override string DisplayName => "PostgreSQL (PL/pgSQL)";
    public override bool SupportsDollarQuotedStrings => true;

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "ILIKE", "SIMILAR", "RETURNING", "CONFLICT", "DO", "NOTHING", "SERIAL",
            "BIGSERIAL", "JSONB", "JSON", "ARRAY", "UUID", "TIMESTAMPTZ", "INTERVAL",
            "EXTENSION", "MATERIALIZED", "CONCURRENTLY", "LATERAL", "FILTER", "LANGUAGE",
            "PLPGSQL", "PERFORM", "RAISE", "NOTICE", "EXCEPTION", "STRICT", "VOLATILE",
            "STABLE", "IMMUTABLE", "UNNEST", "JSONB_BUILD_OBJECT", "JSONB_AGG"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "INTEGER", "BIGINT", "SMALLINT", "SERIAL", "BIGSERIAL", "NUMERIC(18,2)",
        "DOUBLE PRECISION", "BOOLEAN", "TEXT", "VARCHAR(255)", "CHAR(1)",
        "UUID", "DATE", "TIMESTAMP", "TIMESTAMPTZ", "JSON", "JSONB", "BYTEA", "TEXT[]"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "NOW()", "GEN_RANDOM_UUID()", "JSONB_EXTRACT_PATH_TEXT(doc, key)",
        "ARRAY_AGG(expr)", "STRING_AGG(expr, sep)", "TO_CHAR(val, fmt)", "DATE_TRUNC(field, ts)"
    ];

    public override string GetExplainPrefix(bool analyze) =>
        analyze ? "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " : "EXPLAIN (FORMAT JSON) ";
}

public sealed class TSqlDialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.TSql;
    public override string DisplayName => "T-SQL (SQL Server / Azure SQL)";
    public override char IdentifierQuoteOpen => '[';
    public override char IdentifierQuoteClose => ']';
    public override bool SupportsBracketIdentifiers => true;
    public override bool SupportsLocalFile => true;
    public override string[] LocalFileExtensions => [".mdf"];

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "TOP", "IDENTITY", "NVARCHAR", "NCHAR", "UNIQUEIDENTIFIER", "BIT", "DATETIME2",
            "TRY", "CATCH", "THROW", "RAISERROR", "GO", "OUTPUT", "MERGE", "MATCHED",
            "NOLOCK", "ROWLOCK", "CROSS", "APPLY", "OUTER", "FETCH", "NEXT", "ROWS", "ONLY",
            "PROC", "NOCOUNT", "TRAN", "PRINT", "ISNULL", "IIF", "GETDATE", "GETUTCDATE",
            "NEWID", "CONVERT", "SCOPE_IDENTITY", "CTE", "PIVOT", "UNPIVOT", "WITH"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "INT", "BIGINT", "SMALLINT", "TINYINT", "BIT", "DECIMAL(18,2)", "FLOAT",
        "NVARCHAR(255)", "NVARCHAR(MAX)", "VARCHAR(255)", "CHAR(1)",
        "UNIQUEIDENTIFIER", "DATE", "DATETIME2", "DATETIMEOFFSET", "VARBINARY(MAX)", "XML"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "GETDATE()", "GETUTCDATE()", "NEWID()", "ISNULL(a, b)", "IIF(cond, t, f)",
        "DATEADD(part, n, d)", "DATEDIFF(part, d1, d2)", "FORMAT(val, fmt)", "STRING_AGG(expr, sep)"
    ];

    public override string FormatPagedSelect(string tableOrQuery, int limit, int offset) =>
        offset <= 0
            ? $"SELECT TOP ({limit}) * FROM {tableOrQuery}"
            : $"SELECT * FROM {tableOrQuery} ORDER BY 1 OFFSET {offset} ROWS FETCH NEXT {limit} ROWS ONLY";

    public override string GetExplainPrefix(bool analyze) =>
        analyze ? "SET STATISTICS IO ON; SET STATISTICS TIME ON; " : "SET SHOWPLAN_XML ON; ";
}

public sealed class PlSqlDialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.PlSql;
    public override string DisplayName => "PL/SQL (Oracle)";

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "PACKAGE", "BODY", "NUMBER", "VARCHAR2", "NVARCHAR2", "CLOB", "BLOB",
            "ROWNUM", "ROWID", "SYSDATE", "SYSTIMESTAMP", "DUAL", "SEQUENCE", "NEXTVAL",
            "CURRVAL", "NVL", "NVL2", "DECODE", "CONNECT", "PRIOR", "START", "BULK",
            "COLLECT", "FORALL", "CURSOR", "OPEN", "FETCH", "CLOSE", "PRAGMA",
            "AUTONOMOUS_TRANSACTION", "EXCEPTION", "OTHERS", "NO_DATA_FOUND", "DBMS_OUTPUT",
            "PUT_LINE", "REPLACE", "IS", "PLS_INTEGER", "BINARY_INTEGER", "RECORD", "TYPE"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "NUMBER(10)", "NUMBER(18,2)", "VARCHAR2(255)", "NVARCHAR2(255)", "CHAR(1)",
        "CLOB", "BLOB", "DATE", "TIMESTAMP", "TIMESTAMP WITH TIME ZONE", "RAW(16)"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "NVL(a, b)", "NVL2(x, a, b)", "DECODE(expr, search, res, def)", "SYSDATE",
        "SYSTIMESTAMP", "TO_DATE(str, fmt)", "TO_CHAR(val, fmt)", "LISTAGG(expr, sep)"
    ];

    public override string FormatPagedSelect(string tableOrQuery, int limit, int offset) =>
        offset <= 0
            ? $"SELECT * FROM {tableOrQuery} WHERE ROWNUM <= {limit}"
            : $"SELECT * FROM {tableOrQuery} OFFSET {offset} ROWS FETCH NEXT {limit} ROWS ONLY";

    public override string GetExplainPrefix(bool analyze) => "EXPLAIN PLAN FOR ";
}

public sealed class MySqlDialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.MySql;
    public override string DisplayName => "MySQL / MariaDB";
    public override char IdentifierQuoteOpen => '`';
    public override char IdentifierQuoteClose => '`';
    public override bool SupportsBacktickIdentifiers => true;

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "AUTO_INCREMENT", "ENGINE", "INNODB", "CHARSET", "COLLATE", "UTF8MB4",
            "TINYINT", "MEDIUMINT", "DATETIME", "ENUM", "LONGTEXT", "LONGBLOB",
            "REPLACE", "IGNORE", "DUPLICATE", "IFNULL", "GROUP_CONCAT", "CONCAT",
            "SHOW", "DESCRIBE", "USE", "DELIMITER", "BEGIN", "LEAVE", "ITERATE",
            "SIGNAL", "SQLSTATE", "UNSIGNED", "ZEROFILL", "FULLTEXT", "JSON"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "INT", "BIGINT", "SMALLINT", "TINYINT(1)", "DECIMAL(18,2)", "DOUBLE",
        "VARCHAR(255)", "CHAR(1)", "TEXT", "LONGTEXT", "DATE", "DATETIME",
        "TIMESTAMP", "JSON", "BLOB", "LONGBLOB"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "NOW()", "IFNULL(a, b)", "IF(cond, t, f)", "CONCAT(a, b)",
        "GROUP_CONCAT(expr SEPARATOR ',')", "DATE_FORMAT(d, fmt)", "JSON_EXTRACT(doc, path)"
    ];

    public override string GetExplainPrefix(bool analyze) =>
        analyze ? "EXPLAIN ANALYZE " : "EXPLAIN FORMAT=JSON ";
}

public sealed class SqliteDialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.Sqlite;
    public override string DisplayName => "SQLite";
    public override bool SupportsLocalFile => true;
    public override string[] LocalFileExtensions => [".db", ".sqlite", ".sqlite3"];

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "PRAGMA", "AUTOINCREMENT", "WITHOUT", "ROWID", "STRICT", "VACUUM", "ATTACH",
            "DETACH", "REINDEX", "GLOB", "REGEXP", "REPLACE", "CONFLICT", "ABORT", "FAIL",
            "IGNORE", "IFNULL", "TYPEOF", "STRFTIME", "DATETIME", "JULIANDAY", "GROUP_CONCAT",
            "QUERY", "PLAN", "SQLITE_MASTER", "SQLITE_SCHEMA", "INSTEAD", "TEMP", "TEMPORARY"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "INTEGER", "REAL", "TEXT", "BLOB", "NUMERIC"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "IFNULL(a, b)", "TYPEOF(expr)", "DATETIME('now')", "STRFTIME('%Y-%m-%d', ts)",
        "GROUP_CONCAT(expr, ',')", "JSON_EXTRACT(doc, '$.path')", "LAST_INSERT_ROWID()"
    ];

    public override string GetExplainPrefix(bool analyze) => "EXPLAIN QUERY PLAN ";
}

public sealed class Db2Dialect : SqlDialectBase
{
    public override SqlDialectId Id => SqlDialectId.Db2;
    public override string DisplayName => "IBM Db2 (LUW / iSeries / z/OS)";

    public override IReadOnlySet<string> Keywords { get; } = new HashSet<string>(
        CommonKeywords.Concat([
            "FETCH", "FIRST", "ROWS", "ONLY", "OPTIMIZE", "UR", "CS", "RS", "RR",
            "SYSCAT", "SYSIBM", "SYSIBMADM", "SYSDUMMY1", "IDENTITY", "GENERATED",
            "ALWAYS", "CLOB", "DBCLOB", "GRAPHIC", "VARGRAPHIC", "DECFLOAT",
            "XML", "CURRENT", "TIMESTAMP", "SPECIAL", "REGISTER", "NICKNAME",
            "TABLESPACE", "LOCKSIZE", "CCSID", "FOR", "READ", "MERGE", "HOLD", "CURSOR"
        ]),
        StringComparer.OrdinalIgnoreCase);

    public override IReadOnlyList<string> DataTypes { get; } =
    [
        "INTEGER", "BIGINT", "SMALLINT", "DECIMAL(18,2)", "DECFLOAT", "DOUBLE",
        "VARCHAR(255)", "CHAR(1)", "CLOB", "BLOB", "DATE", "TIME", "TIMESTAMP", "XML"
    ];

    public override IReadOnlyList<string> Functions { get; } =
    [
        .. CommonFunctions,
        "CURRENT TIMESTAMP", "CURRENT DATE", "VALUE(a, b)", "DIGITS(num)",
        "CHAR(val)", "VARCHAR(val)", "LISTAGG(expr, sep)"
    ];

    public override string FormatPagedSelect(string tableOrQuery, int limit, int offset) =>
        offset <= 0
            ? $"SELECT * FROM {tableOrQuery} FETCH FIRST {limit} ROWS ONLY"
            : $"SELECT * FROM {tableOrQuery} OFFSET {offset} ROWS FETCH NEXT {limit} ROWS ONLY";

    public override string GetExplainPrefix(bool analyze) => "EXPLAIN PLAN FOR ";
}

public static class SqlDialectRegistry
{
    private static readonly Dictionary<SqlDialectId, ISqlDialect> Dialects = new()
    {
        [SqlDialectId.PostgreSql] = new PostgreSqlDialect(),
        [SqlDialectId.TSql] = new TSqlDialect(),
        [SqlDialectId.PlSql] = new PlSqlDialect(),
        [SqlDialectId.MySql] = new MySqlDialect(),
        [SqlDialectId.Sqlite] = new SqliteDialect(),
        [SqlDialectId.Db2] = new Db2Dialect()
    };

    public static IReadOnlyCollection<ISqlDialect> All => Dialects.Values;

    public static ISqlDialect Get(SqlDialectId id) =>
        Dialects.TryGetValue(id, out var d) ? d : Dialects[SqlDialectId.PostgreSql];

    public static SqlDialectId InferFromExtension(string? filePath) =>
        Path.GetExtension(filePath)?.ToLowerInvariant() switch
        {
            ".pgsql" or ".psql" => SqlDialectId.PostgreSql,
            ".tsql" => SqlDialectId.TSql,
            ".plsql" or ".pks" or ".pkb" => SqlDialectId.PlSql,
            ".mysql" => SqlDialectId.MySql,
            ".sqlite" or ".sqlite3" or ".db" => SqlDialectId.Sqlite,
            ".db2" => SqlDialectId.Db2,
            _ => SqlDialectId.PostgreSql
        };
}
