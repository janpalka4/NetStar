using System.Globalization;
using System.Text;
using NetStar.Sdk;

namespace NetStar.Core.Sql;

/// <summary>
/// Compares two database schemas or two table datasets and generates optional migration / sync SQL scripts.
/// </summary>
public static class SqlDiffEngine
{
    public static DbSchemaDiffResult CompareSchemas(
        IReadOnlyList<DbTableDefinition> sourceTables,
        IReadOnlyList<DbTableDefinition> targetTables,
        SqlDialectId targetDialect = SqlDialectId.PostgreSql)
    {
        var sourceMap = sourceTables.ToDictionary(t => t.Ref.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = targetTables.ToDictionary(t => t.Ref.Name, StringComparer.OrdinalIgnoreCase);
        var items = new List<DbSchemaDiffItem>();
        var ddl = new StringBuilder();

        foreach (var (name, srcTable) in sourceMap)
        {
            if (!targetMap.TryGetValue(name, out var tgtTable))
            {
                items.Add(new DbSchemaDiffItem(SqlDiffKind.Added, "TABLE", name, "Table exists in source but is missing in target."));
                ddl.AppendLine(BuildCreateTableDdl(srcTable, targetDialect));
                ddl.AppendLine();
                continue;
            }

            CompareColumns(name, srcTable, tgtTable, targetDialect, items, ddl);
            CompareIndexes(name, srcTable, tgtTable, items);
            CompareForeignKeys(name, srcTable, tgtTable, items);
        }

        foreach (var name in targetMap.Keys)
        {
            if (!sourceMap.ContainsKey(name))
            {
                items.Add(new DbSchemaDiffItem(SqlDiffKind.Removed, "TABLE", name, "Table exists in target but not in source."));
                ddl.AppendLine($"DROP TABLE {QuoteIdentifier(name, targetDialect)};");
            }
        }

        return new DbSchemaDiffResult(items, ddl.Length > 0 ? ddl.ToString().TrimEnd() : null);
    }

    public static DbDataDiffResult CompareData(
        SqlQueryResult source,
        SqlQueryResult target,
        IReadOnlyList<string> keyColumns,
        string tableName = "target_table",
        SqlDialectId dialect = SqlDialectId.PostgreSql)
    {
        var allColumns = source.Columns.Select(c => c.Name)
            .Union(target.Columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var srcIndex = BuildRowMap(source, keyColumns);
        var tgtIndex = BuildRowMap(target, keyColumns);
        var diffRows = new List<DbDataDiffRow>();
        var script = new StringBuilder();

        foreach (var (key, srcRow) in srcIndex)
        {
            if (!tgtIndex.TryGetValue(key, out var tgtRow))
            {
                diffRows.Add(new DbDataDiffRow(SqlDiffKind.Added, key, srcRow, new Dictionary<string, object?>(), allColumns));
                var cols = string.Join(", ", srcRow.Keys.Select(k => QuoteIdentifier(k, dialect)));
                var vals = string.Join(", ", srcRow.Values.Select(FormatSqlLiteral));
                script.AppendLine($"INSERT INTO {QuoteIdentifier(tableName, dialect)} ({cols}) VALUES ({vals});");
                continue;
            }

            var changed = new List<string>();
            foreach (var col in allColumns)
            {
                srcRow.TryGetValue(col, out var sv);
                tgtRow.TryGetValue(col, out var tv);
                if (!ValuesEqual(sv, tv))
                {
                    changed.Add(col);
                }
            }

            if (changed.Count > 0)
            {
                diffRows.Add(new DbDataDiffRow(SqlDiffKind.Modified, key, srcRow, tgtRow, changed));
                var sets = string.Join(", ", changed.Select(c => $"{QuoteIdentifier(c, dialect)} = {FormatSqlLiteral(srcRow.GetValueOrDefault(c))}"));
                var where = string.Join(" AND ", keyColumns.Select(k => $"{QuoteIdentifier(k, dialect)} = {FormatSqlLiteral(srcRow.GetValueOrDefault(k))}"));
                script.AppendLine($"UPDATE {QuoteIdentifier(tableName, dialect)} SET {sets} WHERE {where};");
            }
        }

        foreach (var (key, tgtRow) in tgtIndex)
        {
            if (!srcIndex.ContainsKey(key))
            {
                diffRows.Add(new DbDataDiffRow(SqlDiffKind.Removed, key, new Dictionary<string, object?>(), tgtRow, allColumns));
                var where = string.Join(" AND ", keyColumns.Select(k => $"{QuoteIdentifier(k, dialect)} = {FormatSqlLiteral(tgtRow.GetValueOrDefault(k))}"));
                script.AppendLine($"DELETE FROM {QuoteIdentifier(tableName, dialect)} WHERE {where};");
            }
        }

        return new DbDataDiffResult(allColumns, diffRows, script.Length > 0 ? script.ToString().TrimEnd() : null);
    }

    private static void CompareColumns(
        string tableName,
        DbTableDefinition source,
        DbTableDefinition target,
        SqlDialectId dialect,
        List<DbSchemaDiffItem> items,
        StringBuilder ddl)
    {
        var srcCols = source.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var tgtCols = target.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (colName, sc) in srcCols)
        {
            if (!tgtCols.TryGetValue(colName, out var tc))
            {
                items.Add(new DbSchemaDiffItem(SqlDiffKind.Added, "COLUMN", $"{tableName}.{colName}", $"Added column ({sc.DataType}).", sc.DataType, null));
                var nullability = sc.IsNullable ? "NULL" : "NOT NULL";
                ddl.AppendLine($"ALTER TABLE {QuoteIdentifier(tableName, dialect)} ADD COLUMN {QuoteIdentifier(colName, dialect)} {sc.DataType} {nullability};");
            }
            else if (!string.Equals(sc.DataType, tc.DataType, StringComparison.OrdinalIgnoreCase) || sc.IsNullable != tc.IsNullable || sc.IsPrimaryKey != tc.IsPrimaryKey)
            {
                var srcDesc = $"{sc.DataType} {(sc.IsNullable ? "NULL" : "NOT NULL")}{(sc.IsPrimaryKey ? " PK" : "")}";
                var tgtDesc = $"{tc.DataType} {(tc.IsNullable ? "NULL" : "NOT NULL")}{(tc.IsPrimaryKey ? " PK" : "")}";
                items.Add(new DbSchemaDiffItem(SqlDiffKind.Modified, "COLUMN", $"{tableName}.{colName}", $"Column definition differs.", srcDesc, tgtDesc));
                ddl.AppendLine($"-- ALTER TABLE {QuoteIdentifier(tableName, dialect)} MODIFY {QuoteIdentifier(colName, dialect)} {srcDesc};");
            }
        }

        foreach (var colName in tgtCols.Keys)
        {
            if (!srcCols.ContainsKey(colName))
            {
                items.Add(new DbSchemaDiffItem(SqlDiffKind.Removed, "COLUMN", $"{tableName}.{colName}", "Column missing in source."));
                ddl.AppendLine($"ALTER TABLE {QuoteIdentifier(tableName, dialect)} DROP COLUMN {QuoteIdentifier(colName, dialect)};");
            }
        }
    }

    private static void CompareIndexes(string tableName, DbTableDefinition source, DbTableDefinition target, List<DbSchemaDiffItem> items)
    {
        var srcIdx = source.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var tgtIdx = target.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var name in srcIdx.Keys.Where(k => !tgtIdx.ContainsKey(k)))
        {
            items.Add(new DbSchemaDiffItem(SqlDiffKind.Added, "INDEX", $"{tableName}.{name}", "Index exists in source only."));
        }

        foreach (var name in tgtIdx.Keys.Where(k => !srcIdx.ContainsKey(k)))
        {
            items.Add(new DbSchemaDiffItem(SqlDiffKind.Removed, "INDEX", $"{tableName}.{name}", "Index exists in target only."));
        }
    }

    private static void CompareForeignKeys(string tableName, DbTableDefinition source, DbTableDefinition target, List<DbSchemaDiffItem> items)
    {
        var srcFks = source.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var tgtFks = target.ForeignKeys.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var name in srcFks.Keys.Where(k => !tgtFks.ContainsKey(k)))
        {
            items.Add(new DbSchemaDiffItem(SqlDiffKind.Added, "FOREIGN KEY", $"{tableName}.{name}", "Foreign key exists in source only."));
        }

        foreach (var name in tgtFks.Keys.Where(k => !srcFks.ContainsKey(k)))
        {
            items.Add(new DbSchemaDiffItem(SqlDiffKind.Removed, "FOREIGN KEY", $"{tableName}.{name}", "Foreign key exists in target only."));
        }
    }

    private static string BuildCreateTableDdl(DbTableDefinition table, SqlDialectId dialect)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"CREATE TABLE {QuoteIdentifier(table.Ref.Name, dialect)} (");
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var col = table.Columns[i];
            var nullStr = col.IsNullable ? "" : " NOT NULL";
            var pkStr = col.IsPrimaryKey ? " PRIMARY KEY" : "";
            var defStr = string.IsNullOrWhiteSpace(col.DefaultValue) ? "" : $" DEFAULT {col.DefaultValue}";
            var comma = i < table.Columns.Count - 1 || table.ForeignKeys.Count > 0 ? "," : "";
            sb.AppendLine($"    {QuoteIdentifier(col.Name, dialect)} {col.DataType}{pkStr}{nullStr}{defStr}{comma}");
        }

        for (var i = 0; i < table.ForeignKeys.Count; i++)
        {
            var fk = table.ForeignKeys[i];
            var comma = i < table.ForeignKeys.Count - 1 ? "," : "";
            sb.AppendLine($"    FOREIGN KEY ({QuoteIdentifier(fk.SourceColumn, dialect)}) REFERENCES {QuoteIdentifier(fk.TargetTable, dialect)}({QuoteIdentifier(fk.TargetColumn, dialect)}){comma}");
        }

        sb.Append(");");
        return sb.ToString();
    }

    private static Dictionary<string, IReadOnlyDictionary<string, object?>> BuildRowMap(SqlQueryResult result, IReadOnlyList<string> keyColumns)
    {
        var map = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var row in result.Rows)
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < result.Columns.Count && c < row.Length; c++)
            {
                dict[result.Columns[c].Name] = row[c];
            }

            var key = string.Join("|", keyColumns.Select(k => Convert.ToString(dict.GetValueOrDefault(k), CultureInfo.InvariantCulture) ?? "<NULL>"));
            map[key] = dict;
        }

        return map;
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (a is null or DBNull && b is null or DBNull) return true;
        if (a is null or DBNull || b is null or DBNull) return false;
        return string.Equals(
            Convert.ToString(a, CultureInfo.InvariantCulture),
            Convert.ToString(b, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    public static string QuoteIdentifier(string name, SqlDialectId dialect) => dialect switch
    {
        SqlDialectId.MySql => $"`{name.Replace("`", "``")}`",
        SqlDialectId.TSql => $"[{name.Replace("]", "]]")}]",
        _ => $"\"{name.Replace("\"", "\"\"")}\""
    };

    private static string FormatSqlLiteral(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "1" : "0",
        int or long or double or float or decimal => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "NULL",
        _ => $"'{(value.ToString() ?? string.Empty).Replace("'", "''")}'"
    };
}
