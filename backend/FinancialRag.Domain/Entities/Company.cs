namespace FinancialRag.Domain.Entities;

public class Company
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Ticker { get; set; }
    public string? Cik { get; set; }

    /// <summary>Fiscal year end, learned from annual reports; needed to label quarters of non-calendar companies.</summary>
    public int? FiscalYearEndMonth { get; set; }

    public int? FiscalYearEndDay { get; set; }
    public List<CompanyIdentifier> Identifiers { get; set; } = [];
}

public enum CompanyIdentifierKind
{
    Ticker,
    Name,
}

/// <summary>A former or alternate ticker/name of a company, optionally limited to a date range.</summary>
public class CompanyIdentifier
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public CompanyIdentifierKind Kind { get; set; }
    public required string Value { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }

    /// <summary>seed, confirmed (a user accepted a mismatch) or auto (an unambiguous name match).</summary>
    public required string Source { get; set; }
}
