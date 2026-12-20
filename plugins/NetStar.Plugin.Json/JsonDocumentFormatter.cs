using System.Text;
using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Plugin.Json;

/// <summary>
/// Formats JSON documents using <see cref="System.Text.Json"/>.
/// Returns <c>null</c> if the document is not valid JSON so user input is preserved.
/// </summary>
public sealed class JsonDocumentFormatter : IDocumentFormattingProvider
{
    public Task<string?> FormatDocumentAsync(
        IDocument document,
        FormattingOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = Format(document.GetText(), options);
        return Task.FromResult(formatted);
    }

    public static string? Format(string source, FormattingOptions options)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return source;
        }

        try
        {
            using var doc = JsonDocument.Parse(source, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            using var stream = new MemoryStream();
            var writerOptions = new JsonWriterOptions
            {
                Indented = true,
                IndentCharacter = options.InsertSpaces ? ' ' : '\t',
                IndentSize = options.InsertSpaces ? Math.Max(1, options.TabSize) : 1
            };

            using (var writer = new Utf8JsonWriter(stream, writerOptions))
            {
                doc.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
