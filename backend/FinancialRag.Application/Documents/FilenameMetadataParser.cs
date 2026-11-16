using System.Globalization;
using System.Text.RegularExpressions;

namespace FinancialRag.Application.Documents;

/// <summary>Values encoded in an EDGAR export name such as <c>20251112-10-Q-Circle Internet Group, Inc.-0001876042-25-000047.md</c>.</summary>
/// <param name="Form">Upper-case form code as written in the name (10-Q, 20-F, 6-K, 8-K...).</param>
/// <param name="CompanyName">The name EDGAR shows today, which can differ from the name printed in an older filing.</param>
/// <param name="AccessionNumber">Unique filing id. Its prefix identifies the filing agent, not necessarily the company.</param>
public sealed record FilenameMetadata(DateOnly FilingDate, string Form, string CompanyName, string AccessionNumber);

public static partial class FilenameMetadataParser
{
    [GeneratedRegex(@"^(?<date>\d{8})-(?<form>\d{1,2}-[A-Za-z])-(?<name>.+)-(?<accession>\d{10}-\d{2}-\d{6})$")]
    private static partial Regex Pattern();

    public static FilenameMetadata? Parse(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename)) return null;

        var match = Pattern().Match(Path.GetFileNameWithoutExtension(filename.Trim()));
        if (!match.Success) return null;
        if (!DateOnly.TryParseExact(match.Groups["date"].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;

        var name = match.Groups["name"].Value.Trim();
        return name.Length == 0
            ? null
            : new FilenameMetadata(date, match.Groups["form"].Value.ToUpperInvariant(), name, match.Groups["accession"].Value);
    }
}
