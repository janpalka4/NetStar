using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetStar.Sdk;

namespace NetStar.Core.Sql;

public sealed record SqlPlanThemePalette(
    string Background,
    string Card,
    string Secondary,
    string Foreground,
    string MutedForeground,
    string Border,
    string Accent,
    string Warning,
    string Bottleneck);

/// <summary>
/// Exports a <see cref="SqlExecutionPlanNode"/> tree into formatted JSON or a standalone interactive HTML report.
/// </summary>
public static class SqlExecutionPlanExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 1024
    };

    private static readonly SqlPlanThemePalette DefaultPalette = new(
        Background: "#09090B",
        Card: "#09090B",
        Secondary: "#27272A",
        Foreground: "#FAFAFA",
        MutedForeground: "#A1A1AA",
        Border: "#27272A",
        Accent: "#60A5FA",
        Warning: "#F59E0B",
        Bottleneck: "#EF4444");

    public static string GenerateJson(SqlExecutionPlanNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return JsonSerializer.Serialize(root, JsonOptions);
    }

    public static string GenerateHtml(SqlExecutionPlanNode root, SqlPlanThemePalette? palette = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        var p = palette ?? DefaultPalette;
        var (count, bottlenecks, maxCost) = AnalyzeStats(root);
        var normMax = Math.Max(0.0001, maxCost);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine("<title>SQL Execution Plan</title>");
        sb.AppendLine("<style>");
        sb.AppendLine($":root {{ --bg:{p.Background}; --card:{p.Card}; --sec:{p.Secondary}; --fg:{p.Foreground}; --muted:{p.MutedForeground}; --border:{p.Border}; --accent:{p.Accent}; --warn:{p.Warning}; --bad:{p.Bottleneck}; }}");
        sb.AppendLine("* { box-sizing: border-box; }");
        sb.AppendLine("body { margin: 0; font-family: Inter, 'Segoe UI', system-ui, sans-serif; background: var(--bg); color: var(--fg); padding: 20px; font-size: 13px; }");
        sb.AppendLine(".header { display: flex; flex-wrap: wrap; gap: 12px; align-items: baseline; padding-bottom: 12px; margin-bottom: 16px; border-bottom: 1px solid var(--border); }");
        sb.AppendLine(".header h1 { margin: 0; font-size: 16px; font-weight: 600; }");
        sb.AppendLine(".meta { color: var(--muted); font-size: 12px; }");
        sb.AppendLine(".warn-badge { color: var(--warn); font-weight: 600; }");
        sb.AppendLine(".node { margin: 3px 0; border: 1px solid var(--border); border-radius: 6px; background: var(--card); }");
        sb.AppendLine(".node.bottleneck { border-color: var(--warn); }");
        sb.AppendLine(".node > summary { list-style: none; cursor: pointer; display: grid; grid-template-columns: 1fr 90px 90px auto; gap: 10px; align-items: center; padding: 7px 10px; border-radius: 6px; }");
        sb.AppendLine(".node > summary::-webkit-details-marker { display: none; }");
        sb.AppendLine(".node > summary:hover { background: var(--sec); }");
        sb.AppendLine(".op { font-weight: 500; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }");
        sb.AppendLine(".node.bottleneck .op { color: var(--bad); font-weight: 600; }");
        sb.AppendLine(".bar-track { height: 6px; width: 76px; border-radius: 3px; background: var(--sec); overflow: hidden; }");
        sb.AppendLine(".bar-fill { height: 100%; border-radius: 3px; background: var(--accent); }");
        sb.AppendLine(".node.bottleneck .bar-fill { background: var(--bad); }");
        sb.AppendLine(".num { color: var(--muted); font-size: 12px; text-align: right; white-space: nowrap; }");
        sb.AppendLine(".details { padding: 8px 12px 10px 24px; border-top: 1px solid var(--border); background: var(--sec); display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 6px 16px; font-size: 12px; }");
        sb.AppendLine(".kv span { color: var(--muted); margin-right: 6px; }");
        sb.AppendLine(".warnings { grid-column: 1 / -1; color: var(--warn); margin-top: 4px; }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<div class=\"header\">");
        sb.AppendLine("<h1>SQL Execution Plan</h1>");
        sb.AppendLine($"<span class=\"meta\">{count} ops &middot; Cost {maxCost.ToString("F2", CultureInfo.InvariantCulture)}</span>");
        if (bottlenecks > 0)
        {
            sb.AppendLine($"<span class=\"warn-badge\">&#9888; {bottlenecks} bottleneck(s)</span>");
        }
        sb.AppendLine("</div>");
        RenderHtmlNode(sb, root, depth: 0, normMax);
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    private static void RenderHtmlNode(StringBuilder sb, SqlExecutionPlanNode node, int depth, double maxCost)
    {
        var costPct = node.EstimatedCost.HasValue ? Math.Clamp(node.EstimatedCost.Value / maxCost * 100.0, 0, 100) : 0;
        var margin = depth * 20;
        var cls = node.IsBottleneck ? "node bottleneck" : "node";
        var title = (node.IsBottleneck ? "&#9888; " : string.Empty) + Encode(node.Operation) +
                    (string.IsNullOrWhiteSpace(node.ObjectName) ? string.Empty : $" ({Encode(node.ObjectName)})");
        var costText = node.EstimatedCost.HasValue
            ? $"{costPct.ToString("F0", CultureInfo.InvariantCulture)}% ({node.EstimatedCost.Value.ToString("F2", CultureInfo.InvariantCulture)})"
            : "—";
        var rowsText = node.ActualRows.HasValue
            ? $"{node.ActualRows.Value:N0} rows"
            : node.EstimatedRows.HasValue
                ? $"~{node.EstimatedRows.Value:N0} rows"
                : string.Empty;

        sb.AppendLine($"<details class=\"{cls}\" style=\"margin-left:{margin}px\">");
        sb.AppendLine("<summary>");
        sb.AppendLine($"<span class=\"op\">{title}</span>");
        sb.AppendLine($"<span class=\"bar-track\"><span class=\"bar-fill\" style=\"display:block;width:{costPct.ToString("F1", CultureInfo.InvariantCulture)}%\"></span></span>");
        sb.AppendLine($"<span class=\"num\">{Encode(costText)}</span>");
        sb.AppendLine($"<span class=\"num\">{Encode(rowsText)}</span>");
        sb.AppendLine("</summary>");
        sb.AppendLine("<div class=\"details\">");
        AppendKv(sb, "Operation", node.Operation);
        if (!string.IsNullOrWhiteSpace(node.ObjectName)) AppendKv(sb, "Object", node.ObjectName);
        if (!string.IsNullOrWhiteSpace(node.IndexName)) AppendKv(sb, "Index", node.IndexName);
        if (node.EstimatedCost.HasValue)
            AppendKv(sb, "Est. Cost", $"{node.EstimatedCost.Value.ToString("F4", CultureInfo.InvariantCulture)} ({costPct.ToString("F1", CultureInfo.InvariantCulture)}%)");
        if (node.EstimatedRows.HasValue) AppendKv(sb, "Est. Rows", $"{node.EstimatedRows.Value:N0}");
        if (node.ActualRows.HasValue) AppendKv(sb, "Actual Rows", $"{node.ActualRows.Value:N0}");
        if (node.DurationMs.HasValue) AppendKv(sb, "Duration", $"{node.DurationMs.Value.ToString("F2", CultureInfo.InvariantCulture)} ms");
        AppendKv(sb, "Children", (node.Children?.Count ?? 0).ToString(CultureInfo.InvariantCulture));
        if (node.Warnings is { Count: > 0 })
        {
            sb.AppendLine("<div class=\"warnings\">");
            foreach (var warning in node.Warnings)
            {
                sb.AppendLine($"<div>&#9888; {Encode(warning)}</div>");
            }
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</div>");
        sb.AppendLine("</details>");

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                RenderHtmlNode(sb, child, depth + 1, maxCost);
            }
        }
    }

    private static void AppendKv(StringBuilder sb, string label, string value) =>
        sb.AppendLine($"<div class=\"kv\"><span>{Encode(label)}:</span>{Encode(value)}</div>");

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static (int Count, int Bottlenecks, double MaxCost) AnalyzeStats(SqlExecutionPlanNode node)
    {
        var count = 1;
        var bottlenecks = node.IsBottleneck ? 1 : 0;
        var maxCost = node.EstimatedCost ?? 0;

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                var (c, b, m) = AnalyzeStats(child);
                count += c;
                bottlenecks += b;
                if (m > maxCost) maxCost = m;
            }
        }

        return (count, bottlenecks, maxCost);
    }
}
