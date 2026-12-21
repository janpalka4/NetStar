using System.Net;
using System.Text;
using NetStar.Sdk;

namespace NetStar.Core.Sql;

public sealed record SqlErThemePalette(
    string Background,
    string Card,
    string Header,
    string Foreground,
    string MutedForeground,
    string Border,
    string TableAccent,
    string RelationLine);

/// <summary>
/// Exports a <see cref="DbSchemaNode"/> ER diagram into standalone SVG or interactive self-contained HTML
/// using the active IDE theme palette and current table positions.
/// </summary>
public static class SqlErDiagramExporter
{
    private const double TableWidth = 220;
    private const double HeaderHeight = 30;
    private const double RowHeight = 20;
    private const double Padding = 40;

    public static string GenerateSvg(
        DbSchemaNode schema,
        IReadOnlyDictionary<string, (double X, double Y)>? positions,
        SqlErThemePalette palette)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(palette);

        var layout = ResolveLayout(schema, positions);
        var maxX = layout.Count == 0 ? 600 : layout.Values.Max(b => b.X + TableWidth) + Padding;
        var maxY = layout.Count == 0 ? 400 : layout.Values.Max(b => b.Y + b.Height) + Padding;

        var sb = new StringBuilder();
        sb.AppendLine($"""<svg xmlns="http://www.w3.org/2000/svg" width="{maxX:F0}" height="{maxY:F0}" viewBox="0 0 {maxX:F0} {maxY:F0}" font-family="Inter, Segoe UI, system-ui, sans-serif">""");
        sb.AppendLine($"""  <rect width="100%" height="100%" fill="{Escape(palette.Background)}" />""");

        // Foreign key relationship lines
        foreach (var src in layout.Values)
        {
            foreach (var fk in src.Table.ForeignKeys)
            {
                if (!layout.TryGetValue(fk.TargetTable, out var tgt))
                {
                    continue;
                }

                var x1 = src.X + TableWidth * 0.5;
                var y1 = src.Y + src.Height * 0.5;
                var x2 = tgt.X + TableWidth * 0.5;
                var y2 = tgt.Y + tgt.Height * 0.5;
                var label = Escape($"{fk.SourceColumn} → {fk.TargetColumn}");
                sb.AppendLine($"""  <line x1="{x1:F1}" y1="{y1:F1}" x2="{x2:F1}" y2="{y2:F1}" stroke="{Escape(palette.RelationLine)}" stroke-width="1.5" stroke-opacity="0.8"><title>{label}</title></line>""");
            }
        }

        // Table boxes
        foreach (var box in layout.Values)
        {
            var x = box.X;
            var y = box.Y;
            var h = box.Height;
            sb.AppendLine($"""  <g class="er-table" data-table="{Escape(box.Table.Ref.Name)}">""");
            sb.AppendLine($"""    <rect x="{x:F1}" y="{y:F1}" width="{TableWidth:F0}" height="{h:F1}" rx="6" ry="6" fill="{Escape(palette.Card)}" stroke="{Escape(palette.Border)}" stroke-width="1" />""");
            sb.AppendLine($"""    <rect x="{x:F1}" y="{y:F1}" width="{TableWidth:F0}" height="{HeaderHeight:F0}" rx="6" ry="6" fill="{Escape(palette.Header)}" />""");
            sb.AppendLine($"""    <line x1="{x:F1}" y1="{y + HeaderHeight:F1}" x2="{x + TableWidth:F1}" y2="{y + HeaderHeight:F1}" stroke="{Escape(palette.Border)}" stroke-width="1" />""");
            sb.AppendLine($"""    <text x="{x + 10:F1}" y="{y + 19:F1}" fill="{Escape(palette.TableAccent)}" font-size="12" font-weight="600">{Escape(box.Table.Ref.Name)}</text>""");

            var ry = y + HeaderHeight + 14;
            foreach (var col in box.Table.Columns)
            {
                var prefix = col.IsPrimaryKey ? "PK " : string.Empty;
                var weight = col.IsPrimaryKey ? "600" : "400";
                sb.AppendLine($"""    <text x="{x + 10:F1}" y="{ry:F1}" fill="{Escape(palette.Foreground)}" font-size="11" font-weight="{weight}">{Escape(prefix + col.Name)}</text>""");
                sb.AppendLine($"""    <text x="{x + TableWidth - 10:F1}" y="{ry:F1}" text-anchor="end" fill="{Escape(palette.MutedForeground)}" font-size="10">{Escape(col.DataType)}</text>""");
                ry += RowHeight;
            }

            sb.AppendLine("  </g>");
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    public static string GenerateHtml(
        DbSchemaNode schema,
        IReadOnlyDictionary<string, (double X, double Y)>? positions,
        SqlErThemePalette palette,
        string? title = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(palette);

        var pageTitle = Escape(title ?? $"ER Diagram — {schema.Name}");
        var svg = GenerateSvg(schema, positions, palette);
        var fkCount = schema.Tables.Sum(t => t.ForeignKeys.Count);

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>{{pageTitle}}</title>
              <style>
                * { box-sizing: border-box; margin: 0; padding: 0; }
                body { background: {{Escape(palette.Background)}}; color: {{Escape(palette.Foreground)}}; font-family: Inter, Segoe UI, system-ui, sans-serif; height: 100vh; display: flex; flex-direction: column; overflow: hidden; }
                header { display: flex; align-items: center; justify-content: space-between; padding: 10px 16px; background: {{Escape(palette.Card)}}; border-bottom: 1px solid {{Escape(palette.Border)}}; }
                header h1 { font-size: 14px; font-weight: 600; }
                .meta { font-size: 12px; color: {{Escape(palette.MutedForeground)}}; }
                .controls { display: flex; gap: 6px; }
                button { background: {{Escape(palette.Header)}}; color: {{Escape(palette.Foreground)}}; border: 1px solid {{Escape(palette.Border)}}; border-radius: 6px; padding: 4px 10px; font-size: 12px; cursor: pointer; }
                button:hover { opacity: 0.85; }
                main { flex: 1; overflow: auto; display: flex; align-items: flex-start; justify-content: flex-start; cursor: grab; }
                #stage { transform-origin: 0 0; }
              </style>
            </head>
            <body>
              <header>
                <div>
                  <h1>{{pageTitle}}</h1>
                  <div class="meta">{{schema.Tables.Count}} tables · {{fkCount}} relationships · Generated by NetStar IDE</div>
                </div>
                <div class="controls">
                  <button onclick="zoom(0.85)">−</button>
                  <button onclick="resetZoom()">100%</button>
                  <button onclick="zoom(1.18)">+</button>
                </div>
              </header>
              <main id="viewport">
                <div id="stage">
                  {{svg}}
                </div>
              </main>
              <script>
                let scale = 1;
                const stage = document.getElementById('stage');
                const viewport = document.getElementById('viewport');
                function apply() { stage.style.transform = `scale(${scale})`; }
                function zoom(f) { scale = Math.min(3, Math.max(0.25, scale * f)); apply(); }
                function resetZoom() { scale = 1; apply(); }
                viewport.addEventListener('wheel', e => {
                  if (e.ctrlKey) { e.preventDefault(); zoom(e.deltaY < 0 ? 1.12 : 0.89); }
                }, { passive: false });
              </script>
            </body>
            </html>
            """;
    }

    private static Dictionary<string, LayoutBox> ResolveLayout(
        DbSchemaNode schema,
        IReadOnlyDictionary<string, (double X, double Y)>? positions)
    {
        var result = new Dictionary<string, LayoutBox>(StringComparer.OrdinalIgnoreCase);
        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(schema.Tables.Count)));

        for (var i = 0; i < schema.Tables.Count; i++)
        {
            var table = schema.Tables[i];
            var (x, y) = positions is not null && positions.TryGetValue(table.Ref.Name, out var custom)
                ? (Math.Max(Padding, custom.X + Padding), Math.Max(Padding, custom.Y + Padding))
                : ((i % cols) * 280.0 + Padding, (i / cols) * 240.0 + Padding);

            result[table.Ref.Name] = new LayoutBox(table, x, y);
        }

        return result;
    }

    private static string Escape(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private sealed record LayoutBox(DbTableDefinition Table, double X, double Y)
    {
        public double Height => HeaderHeight + Math.Max(1, Table.Columns.Count) * RowHeight + 8;
    }
}
