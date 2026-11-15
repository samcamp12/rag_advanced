namespace FinancialRag.Domain.Entities;

public class Company
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Ticker { get; set; }
    public string? Cik { get; set; }
}
