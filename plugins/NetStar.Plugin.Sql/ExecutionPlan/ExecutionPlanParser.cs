using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.ExecutionPlan;

/// <summary>
/// Converts dialect-specific EXPLAIN outputs (PostgreSQL JSON, MySQL JSON, T-SQL SHOWPLAN XML,
/// SQLite EXPLAIN QUERY PLAN, Oracle DBMS_XPLAN, and Db2 EXPLAIN) into a unified <see cref="SqlExecutionPlanNode"/> tree.
/// </summary>
public static partial class ExecutionPlanParser
{
    public static SqlExecutionPlanNode? Parse(SqlDialectId dialect, string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return null;
        }

        return dialect switch
        {
            SqlDialectId.PostgreSql => ParsePostgresJson(rawOutput),
            SqlDialectId.MySql => ParseMySqlJson(rawOutput),
            SqlDialectId.TSql => ParseTSqlShowPlanXml(rawOutput),
            SqlDialectId.Sqlite => ParseSqlitePlan(rawOutput),
            SqlDialectId.PlSql => ParseTextLines(rawOutput, "PL/SQL Execution Plan"),
            SqlDialectId.Db2 => ParseTextLines(rawOutput, "Db2 Execution Plan"),
            _ => ParseTextLines(rawOutput, "Execution Plan")
        };
    }

    public static SqlExecutionPlanNode? ParsePostgresJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
        {
            root = root[0];
        }

        if (root.TryGetProperty("Plan", out var plan))
        {
            return ReadPostgresNode(plan);
        }

        return ReadPostgresNode(root);
    }

    private static SqlExecutionPlanNode ReadPostgresNode(JsonElement el)
    {
        var op = el.TryGetProperty("Node Type", out var nt) ? nt.GetString() ?? "Operation" : "Operation";
        var obj = el.TryGetProperty("Relation Name", out var rn) ? rn.GetString() : null;
        var idx = el.TryGetProperty("Index Name", out var ix) ? ix.GetString() : null;
        var cost = el.TryGetProperty("Total Cost", out var tc) && tc.TryGetDouble(out var dCost) ? dCost : (double?)null;
        var estRows = el.TryGetProperty("Plan Rows", out var pr) && pr.TryGetInt64(out var lPr) ? lPr : (long?)null;
        var actRows = el.TryGetProperty("Actual Rows", out var ar) && ar.TryGetInt64(out var lAr) ? lAr : (long?)null;
        var dur = el.TryGetProperty("Actual Total Time", out var tt) && tt.TryGetDouble(out var dTt) ? dTt : (double?)null;

        var warnings = new List<string>();
        if (op.Contains("Seq Scan", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"Full table scan (Seq Scan) on '{obj ?? "table"}'. Consider adding an index.");
        }

        if (estRows is > 0 && actRows is > 0 && Math.Max(estRows.Value, actRows.Value) / (double)Math.Min(estRows.Value, actRows.Value) >= 10)
        {
            warnings.Add($"Row estimate mismatch: estimated {estRows}, actual {actRows}.");
        }

        var children = new List<SqlExecutionPlanNode>();
        if (el.TryGetProperty("Plans", out var plans) && plans.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in plans.EnumerateArray())
            {
                children.Add(ReadPostgresNode(child));
            }
        }

        return new SqlExecutionPlanNode(op, obj, idx, cost, estRows, actRows, dur, warnings, children);
    }

    public static SqlExecutionPlanNode? ParseMySqlJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("query_block", out var qb))
        {
            return null;
        }

        return ReadMySqlNode(qb, "Query Block");
    }

    private static SqlExecutionPlanNode ReadMySqlNode(JsonElement el, string fallbackOp)
    {
        var warnings = new List<string>();
        var children = new List<SqlExecutionPlanNode>();
        string? obj = null;
        string? idx = null;
        double? cost = null;
        long? rows = null;
        var op = fallbackOp;

        if (el.TryGetProperty("table", out var tbl))
        {
            obj = tbl.TryGetProperty("table_name", out var tn) ? tn.GetString() : null;
            var access = tbl.TryGetProperty("access_type", out var at) ? at.GetString() : null;
            idx = tbl.TryGetProperty("key", out var k) ? k.GetString() : null;
            rows = tbl.TryGetProperty("rows_examined_per_scan", out var re) && re.TryGetInt64(out var lr) ? lr : null;
            op = access is not null ? $"Table Access ({access})" : "Table Access";
            if (string.Equals(access, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Full table scan (ALL) on '{obj ?? "table"}'.");
            }
        }

        if (el.TryGetProperty("cost_info", out var ci) && ci.TryGetProperty("query_cost", out var qc))
        {
            if (double.TryParse(qc.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var parsedCost))
            {
                cost = parsedCost;
            }
        }

        if (el.TryGetProperty("nested_loop", out var nl) && nl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in nl.EnumerateArray())
            {
                children.Add(ReadMySqlNode(item, "Nested Loop Step"));
            }
        }

        return new SqlExecutionPlanNode(op, obj, idx, cost, rows, null, null, warnings, children);
    }

    public static SqlExecutionPlanNode? ParseTSqlShowPlanXml(string xml)
    {
        var doc = XDocument.Parse(xml);
        var relOps = doc.Descendants().Where(x => x.Name.LocalName == "RelOp").ToList();
        var root = relOps.FirstOrDefault();
        return root is null ? null : ReadTSqlRelOp(root);
    }

    private static SqlExecutionPlanNode ReadTSqlRelOp(XElement el)
    {
        var op = el.Attribute("PhysicalOp")?.Value ?? el.Attribute("LogicalOp")?.Value ?? "RelOp";
        var costAttr = el.Attribute("EstimatedTotalSubtreeCost")?.Value;
        var rowsAttr = el.Attribute("EstimateRows")?.Value;
        double? cost = double.TryParse(costAttr, System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : null;
        long? rows = double.TryParse(rowsAttr, System.Globalization.CultureInfo.InvariantCulture, out var r) ? (long)Math.Round(r) : null;

        var objEl = el.Descendants().FirstOrDefault(x => x.Name.LocalName == "Object");
        var obj = objEl?.Attribute("Table")?.Value;
        var idx = objEl?.Attribute("Index")?.Value;

        var warnings = new List<string>();
        if (op.Contains("Table Scan", StringComparison.OrdinalIgnoreCase) || op.Contains("Clustered Index Scan", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"Full scan ({op}) detected on '{obj ?? "table"}'.");
        }

        var children = el.Elements()
            .SelectMany(x => x.Elements())
            .Where(x => x.Name.LocalName == "RelOp")
            .Select(ReadTSqlRelOp)
            .ToList();

        return new SqlExecutionPlanNode(op, obj, idx, cost, rows, null, null, warnings, children);
    }

    public static SqlExecutionPlanNode? ParseSqlitePlan(string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        var children = new List<SqlExecutionPlanNode>();
        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            var warnings = new List<string>();
            if (trimmed.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.Contains("INDEX", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Full table scan (SCAN) detected. Consider adding an index.");
            }

            string? obj = null;
            string? idx = null;
            var tblMatch = SqliteTableRegex().Match(trimmed);
            if (tblMatch.Success)
            {
                obj = tblMatch.Groups["tbl"].Value;
            }

            var idxMatch = SqliteIndexRegex().Match(trimmed);
            if (idxMatch.Success)
            {
                idx = idxMatch.Groups["idx"].Value;
            }

            children.Add(new SqlExecutionPlanNode(trimmed, obj, idx, Warnings: warnings));
        }

        return children.Count == 1
            ? children[0]
            : new SqlExecutionPlanNode("SQLite Query Plan", Children: children);
    }

    private static SqlExecutionPlanNode ParseTextLines(string rawOutput, string rootLabel)
    {
        var lines = rawOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var children = lines.Select(line =>
        {
            var warnings = new List<string>();
            if (line.Contains("TABLE ACCESS FULL", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("TBSCAN", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Full table scan detected.");
            }

            return new SqlExecutionPlanNode(line, Warnings: warnings);
        }).ToList();

        return new SqlExecutionPlanNode(rootLabel, Children: children);
    }

    [GeneratedRegex(@"(?:SCAN|SEARCH)\s+(?:TABLE\s+)?(?<tbl>[A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SqliteTableRegex();

    [GeneratedRegex(@"INDEX\s+(?<idx>[A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SqliteIndexRegex();
}
