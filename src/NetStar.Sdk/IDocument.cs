namespace NetStar.Sdk;

public interface IDocument
{
    string Id { get; }
    string FilePath { get; }
    string LanguageId { get; }
    int Version { get; }

    string GetText();
}

public readonly record struct HighlightSpan(int Start, int Length, string Classification);
