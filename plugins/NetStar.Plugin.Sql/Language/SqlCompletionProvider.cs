using System.Text.RegularExpressions;
using NetStar.Plugin.Sql.Dialects;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

/// <summary>
/// Schema-aware SQL completion provider: suggests schemas, tables/views (after FROM/JOIN or schema.),
/// columns (after table./alias. or SELECT/WHERE), foreign-key ON joins, and dialect keywords/functions.
/// </summary>
public sealed partial class SqlCompletionProvider(Func<IReadOnlyList<DbDatabaseNode>> catalogAccessor) : ICompletionProvider
{
    public Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dialect = SqlDialectRegistry.Get(SqlDialectRegistry.InferFromExtension(document.FilePath));
        var text = document.GetText();
        var safePos = Math.Clamp(position, 0, text.Length);
        var before = text[..safePos];
        var catalog = catalogAccessor();

        var items = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string label, string? insertText = null, string? detail = null)
        {
            if (seen.Add(label))
            {
                items.Add(new CompletionItem(label, insertText ?? label, detail));
            }
        }

        var schemas = catalog.SelectMany(d => d.Schemas).ToList();
        var tables = schemas.SelectMany(s => s.Tables).ToList();
        var views = schemas.SelectMany(s => s.Views).ToList();
        var procs = schemas.SelectMany(s => s.Procedures).ToList();

        // Parse simple table aliases from the full query (e.g. "FROM dbo.users u" or "JOIN orders AS o")
        var aliases = new Dictionary<string, DbTableDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (Match am in AliasRegex().Matches(text))
        {
            var tblName = am.Groups["table"].Value;
            var alias = am.Groups["alias"].Value;
            if (dialect.Keywords.Contains(alias)) continue;
            var matchTbl = tables.FirstOrDefault(t => string.Equals(t.Ref.Name, tblName, StringComparison.OrdinalIgnoreCase));
            if (matchTbl is not null)
            {
                aliases[alias] = matchTbl;
            }
        }

        // Check for "prefix." member access (supports schema.table, table.column, and alias.column)
        var dotMatch = DotAccessRegex().Match(before);
        if (dotMatch.Success)
        {
            var prefix = dotMatch.Groups["prefix"].Value;

            // 1) Matched table or alias -> suggest columns
            var matchedTable = aliases.GetValueOrDefault(prefix)
                ?? tables.FirstOrDefault(t => string.Equals(t.Ref.Name, prefix, StringComparison.OrdinalIgnoreCase));
            if (matchedTable is not null && matchedTable.Columns.Count > 0)
            {
                foreach (var col in matchedTable.Columns)
                {
                    Add(col.Name, col.Name, $"{col.DataType}{(col.IsPrimaryKey ? " PK" : "")}");
                }

                return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
            }

            // 2) Matched schema name -> suggest tables & views inside that schema
            var matchedSchema = schemas.FirstOrDefault(s => string.Equals(s.Name, prefix, StringComparison.OrdinalIgnoreCase));
            if (matchedSchema is not null)
            {
                foreach (var t in matchedSchema.Tables) Add(t.Ref.Name, t.Ref.Name, $"Table ({matchedSchema.Name})");
                foreach (var v in matchedSchema.Views) Add(v.Name, v.Name, $"View ({matchedSchema.Name})");
                if (items.Count > 0)
                {
                    return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
                }
            }

            // 3) Built-in system catalog schemas (e.g. sys.tables, information_schema.columns, pg_catalog.pg_tables)
            var sysObjects = GetSystemCatalogObjects(dialect.Id, prefix);
            if (sysObjects.Count > 0)
            {
                foreach (var obj in sysObjects)
                {
                    Add(obj, obj, $"System View ({prefix})");
                }

                return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
            }
        }

        var lastKeywordMatch = LastKeywordRegex().Match(before);
        var lastKeyword = lastKeywordMatch.Success ? lastKeywordMatch.Groups[1].Value.ToUpperInvariant() : string.Empty;

        if (lastKeyword is "FROM" or "JOIN" or "INTO" or "UPDATE" or "TABLE")
        {
            foreach (var sysSchema in GetSystemSchemas(dialect.Id))
            {
                Add(sysSchema, sysSchema, "System Schema");
            }

            foreach (var s in schemas)
            {
                if (!string.Equals(s.Name, "main", StringComparison.OrdinalIgnoreCase))
                {
                    Add(s.Name, s.Name, "Schema");
                }
            }

            foreach (var t in tables) Add(t.Ref.Name, t.Ref.Name, $"Table ({t.Ref.Schema})");
            foreach (var v in views) Add(v.Name, v.Name, "View");
        }
        else if (lastKeyword is "ON")
        {
            foreach (var t in tables)
            {
                foreach (var fk in t.ForeignKeys)
                {
                    var expr = $"{t.Ref.Name}.{fk.SourceColumn} = {fk.TargetTable}.{fk.TargetColumn}";
                    Add(expr, expr, "Foreign Key Join");
                }
            }
        }
        else if (lastKeyword is "EXEC" or "EXECUTE" or "CALL")
        {
            foreach (var p in procs) Add(p.Name, p.Name, p.Kind);
        }
        else
        {
            // Always rank real schema tables/views/columns ahead of generic SQL functions/keywords.
            foreach (var t in tables)
            {
                Add(t.Ref.Name, t.Ref.Name, $"Table ({t.Ref.Schema})");
                foreach (var col in t.Columns)
                {
                    Add(col.Name, col.Name, $"{t.Ref.Name}.{col.Name} ({col.DataType})");
                }
            }

            foreach (var v in views) Add(v.Name, v.Name, "View");
        }

        foreach (var kw in dialect.Keywords.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            Add(kw, kw, "Keyword");
        }

        foreach (var fn in dialect.Functions)
        {
            Add(fn, fn, "Function");
        }

        return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
    }

    private static IReadOnlyList<string> GetSystemSchemas(SqlDialectId dialect) => dialect switch
    {
        SqlDialectId.TSql => ["sys", "INFORMATION_SCHEMA"],
        SqlDialectId.PostgreSql => ["pg_catalog", "information_schema"],
        SqlDialectId.MySql => ["information_schema", "performance_schema"],
        SqlDialectId.Db2 => ["SYSCAT", "SYSIBM"],
        _ => []
    };

    private static IReadOnlyList<string> GetSystemCatalogObjects(SqlDialectId dialect, string schemaPrefix)
    {
        if (string.Equals(schemaPrefix, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase))
        {
            return ["TABLES", "COLUMNS", "VIEWS", "ROUTINES", "PARAMETERS", "SCHEMATA", "KEY_COLUMN_USAGE", "TABLE_CONSTRAINTS"];
        }

        return (dialect, schemaPrefix.ToLowerInvariant()) switch
        {
            (SqlDialectId.TSql, "sys") =>
            [
                "tables", "columns", "views", "objects", "schemas", "databases", "indexes",
                "index_columns", "foreign_keys", "foreign_key_columns", "key_constraints",
                "procedures", "triggers", "types", "all_objects", "all_columns", "all_views",
                "dm_exec_requests", "dm_exec_sessions", "dm_exec_connections", "sql_modules"
            ],
            (SqlDialectId.PostgreSql, "pg_catalog") =>
            [
                "pg_tables", "pg_views", "pg_matviews", "pg_indexes", "pg_class",
                "pg_attribute", "pg_namespace", "pg_database", "pg_proc", "pg_constraint",
                "pg_trigger", "pg_type", "pg_stat_activity", "pg_settings"
            ],
            (SqlDialectId.Db2, "syscat") =>
            [
                "TABLES", "COLUMNS", "VIEWS", "INDEXES", "INDEXCOLUSE", "SCHEMATA",
                "ROUTINES", "REFERENCES", "TRIGGERS", "TABLESPACES"
            ],
            (SqlDialectId.Db2, "sysibm") => ["SYSDUMMY1", "SYSTABLES", "SYSCOLUMNS", "SYSINDEXES"],
            _ => []
        };
    }

    [GeneratedRegex(@"(?<prefix>[A-Za-z_][A-Za-z0-9_]*)\.[A-Za-z0-9_]*$")]
    private static partial Regex DotAccessRegex();

    [GeneratedRegex(@"\b([A-Za-z]+)\s+[A-Za-z0-9_]*$")]
    private static partial Regex LastKeywordRegex();

    [GeneratedRegex(@"\b(?:FROM|JOIN)\s+(?:[A-Za-z0-9_\[\]`""]+\.)?(?<table>[A-Za-z_][A-Za-z0-9_]*)(?:\s+AS)?\s+(?<alias>[A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AliasRegex();
}
