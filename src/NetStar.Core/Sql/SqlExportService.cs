using System.Globalization;
using System.Text;
using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Core.Sql;

/// <summary>
/// Streams <see cref="SqlQueryResult"/> rows to CSV or JSON files with full cancellation support.
/// </summary>
public static class SqlExportService
{
    public static async Task ExportCsvAsync(
        SqlQueryResult result,
        string outputPath,
        char delimiter = ',',
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        EnsureParentDirectory(outputPath);
        await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var line = FormatCsvRow(result.Columns.Select(c => (object?)c.Name), delimiter);
        await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);

        foreach (var row in result.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(FormatCsvRow(row, delimiter).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string FormatCsvRow(IEnumerable<object?> values, char delimiter = ',')
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var val in values)
        {
            if (!first)
            {
                sb.Append(delimiter);
            }

            first = false;
            var str = FormatValue(val);
            if (str.Contains(delimiter) || str.Contains('"') || str.Contains('\n') || str.Contains('\r'))
            {
                sb.Append('"').Append(str.Replace("\"", "\"\"")).Append('"');
            }
            else
            {
                sb.Append(str);
            }
        }

        return sb.ToString();
    }

    public static async Task ExportJsonAsync(
        SqlQueryResult result,
        string outputPath,
        bool indented = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        EnsureParentDirectory(outputPath);
        await using var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using var jsonWriter = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented });

        jsonWriter.WriteStartArray();
        foreach (var row in result.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            jsonWriter.WriteStartObject();
            for (var c = 0; c < result.Columns.Count && c < row.Length; c++)
            {
                jsonWriter.WritePropertyName(result.Columns[c].Name);
                WriteJsonValue(jsonWriter, row[c]);
            }

            jsonWriter.WriteEndObject();
        }

        jsonWriter.WriteEndArray();
        await jsonWriter.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                writer.WriteNullValue();
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case double d when double.IsFinite(d):
                writer.WriteNumberValue(d);
                break;
            case float f when float.IsFinite(f):
                writer.WriteNumberValue(f);
                break;
            case decimal dec:
                writer.WriteNumberValue(dec);
                break;
            case byte[] bytes:
                writer.WriteBase64StringValue(bytes);
                break;
            default:
                writer.WriteStringValue(FormatValue(value));
                break;
        }
    }

    private static string FormatValue(object? value) => value switch
    {
        null or DBNull => string.Empty,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => value.ToString() ?? string.Empty
    };

    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
