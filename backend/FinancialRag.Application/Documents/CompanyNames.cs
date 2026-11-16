using System.Text;

namespace FinancialRag.Application.Documents;

public static class CompanyNames
{
    private static readonly HashSet<string> LegalSuffixes = new(StringComparer.Ordinal)
    {
        "inc", "incorporated", "corp", "corporation", "co", "company", "ltd", "limited", "llc", "lp", "plc",
        "nv", "sa", "ag", "se",
    };

    /// <summary>
    /// Lower-cases, drops punctuation and trailing legal suffixes so "IREN Ltd", "IREN Limited" and
    /// "Nebius Group N.V." compare equal to "IREN" and "Nebius Group".
    /// </summary>
    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";

        var builder = new StringBuilder(name.Length);
        foreach (var c in name.ToLowerInvariant())
        {
            if (c == '.') continue;
            builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        var tokens = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (tokens.Count > 1 && LegalSuffixes.Contains(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
        if (tokens.Count > 1 && tokens[0] == "the") tokens.RemoveAt(0);
        return string.Join(' ', tokens);
    }

    public static bool AreSame(string? a, string? b)
    {
        var left = Normalize(a);
        return left.Length > 0 && left == Normalize(b);
    }
}
