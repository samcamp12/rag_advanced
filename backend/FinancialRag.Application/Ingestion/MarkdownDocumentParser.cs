using FinancialRag.Domain.Abstractions;

namespace FinancialRag.Application.Ingestion;

/// <summary>
/// Line-based Markdown parser. Headings build a section path; pipe tables stay whole;
/// '#' lines inside fenced code are not headings. Markdown has no pages, so Page is always null.
/// </summary>
public sealed class MarkdownDocumentParser : IDocumentParser
{
    public string ParserVersion => "markdown-1";

    public async Task<ParsedDocument> ParseAsync(string filePath, CancellationToken cancellationToken)
    {
        var text = await File.ReadAllTextAsync(filePath, cancellationToken);
        return Parse(text);
    }

    public static ParsedDocument Parse(string markdown)
    {
        var blocks = new List<ParsedBlock>();
        var headings = new List<(int Level, string Title)>();
        var current = new List<string>();
        var currentKind = ParsedBlockKind.Text;
        char? fence = null;

        string? SectionPath() => headings.Count == 0 ? null : string.Join(" > ", headings.Select(h => h.Title));

        void Flush()
        {
            if (current.Count > 0)
            {
                var text = string.Join('\n', current).Trim();
                if (text.Length > 0) blocks.Add(new ParsedBlock(currentKind, text, null, SectionPath()));
            }
            current.Clear();
            currentKind = ParsedBlockKind.Text;
        }

        foreach (var rawLine in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.TrimEnd();
            var trimmed = line.TrimStart();

            if (fence is not null)
            {
                current.Add(line);
                if (trimmed.StartsWith(new string(fence.Value, 3), StringComparison.Ordinal)) { fence = null; Flush(); }
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                fence = trimmed[0];
                current.Add(line);
                continue;
            }

            if (trimmed.Length == 0) { Flush(); continue; }

            if (TryParseHeading(trimmed, out var level, out var title))
            {
                Flush();
                headings.RemoveAll(h => h.Level >= level);
                headings.Add((level, title));
                blocks.Add(new ParsedBlock(ParsedBlockKind.Heading, title, null, SectionPath()));
                continue;
            }

            var isTableLine = trimmed.StartsWith('|');
            if (current.Count > 0 && isTableLine != (currentKind == ParsedBlockKind.Table)) Flush();
            if (current.Count == 0) currentKind = isTableLine ? ParsedBlockKind.Table : ParsedBlockKind.Text;
            current.Add(line);
        }

        Flush();
        return new ParsedDocument(0, blocks);
    }

    private static bool TryParseHeading(string line, out int level, out string title)
    {
        level = 0;
        title = "";
        while (level < line.Length && line[level] == '#') level++;
        if (level is < 1 or > 6 || level >= line.Length || line[level] != ' ') return false;
        title = line[level..].Trim().TrimEnd('#').Trim();
        return title.Length > 0;
    }
}
