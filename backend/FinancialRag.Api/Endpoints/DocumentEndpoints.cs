using FinancialRag.Application.Documents;
using FinancialRag.Application.Ingestion;
using FinancialRag.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace FinancialRag.Api.Endpoints;

public static class DocumentEndpoints
{
    // Single development organization until M6 (authentication and tenancy).
    private static Guid OrganizationId => AppDbContext.DevelopmentOrganizationId;

    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var documents = app.MapGroup("/api/documents").WithTags("Documents");

        // No cookie auth exists yet, so antiforgery protects nothing here; revisit with M6 authentication.
        documents.MapPost("/", UploadAsync).DisableAntiforgery().WithName("UploadDocument");
        documents.MapPost("/{id:guid}/versions", ReplaceAsync).DisableAntiforgery().WithName("ReplaceDocument");
        documents.MapGet("/", ListAsync).WithName("ListDocuments");
        documents.MapGet("/{id:guid}", GetAsync).WithName("GetDocument");
        documents.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteDocument");
        documents.MapGet("/{id:guid}/file", GetFileAsync).WithName("GetDocumentFile");
        documents.MapGet("/{id:guid}/chunks", GetChunksAsync).WithName("GetDocumentChunks");
        documents.MapPost("/{id:guid}/confirm-metadata", ConfirmAsync).WithName("ConfirmDocumentMetadata");

        var jobs = app.MapGroup("/api/ingestion-jobs").WithTags("Ingestion");
        jobs.MapGet("/{id:guid}", GetJobAsync).WithName("GetIngestionJob");
        jobs.MapPost("/{id:guid}/retry", RetryJobAsync).WithName("RetryIngestionJob");

        return app;
    }

    private static async Task<IResult> UploadAsync(
        HttpRequest request,
        IDocumentService service,
        IOptions<IngestionOptions> options,
        CancellationToken ct)
    {
        if (!request.HasFormContentType)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Send multipart/form-data with a 'file' part."] });

        var form = await request.ReadFormAsync(ct);
        var file = form.Files["file"];
        if (file is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["A 'file' part is required."] });
        if (file.Length > options.Value.MaxUploadBytes)
            return Results.Problem(
                $"The file exceeds the maximum size of {options.Value.MaxUploadBytes} bytes.",
                statusCode: StatusCodes.Status413PayloadTooLarge);

        var errors = new Dictionary<string, string[]>();
        int? fiscalYear = null;
        if (!string.IsNullOrWhiteSpace(form["fiscalYear"]))
        {
            if (int.TryParse(form["fiscalYear"], out var year)) fiscalYear = year;
            else errors["fiscalYear"] = ["fiscalYear must be a whole number."];
        }

        DateOnly? periodEnd = null;
        if (!string.IsNullOrWhiteSpace(form["periodEnd"]))
        {
            if (DateOnly.TryParse(form["periodEnd"], System.Globalization.CultureInfo.InvariantCulture, out var date)) periodEnd = date;
            else errors["periodEnd"] = ["periodEnd must be a date (yyyy-MM-dd)."];
        }

        DateOnly? filingDate = null;
        if (!string.IsNullOrWhiteSpace(form["filingDate"]))
        {
            if (DateOnly.TryParse(form["filingDate"], System.Globalization.CultureInfo.InvariantCulture, out var filed)) filingDate = filed;
            else errors["filingDate"] = ["filingDate must be a date (yyyy-MM-dd)."];
        }

        if (errors.Count > 0) return Results.ValidationProblem(errors);

        using var buffer = new MemoryStream((int)file.Length);
        await using (var stream = file.OpenReadStream()) await stream.CopyToAsync(buffer, ct);

        var metadata = new UploadMetadata(
            form["ticker"], form["companyName"], form["title"], form["filingType"], fiscalYear, periodEnd, form["sourceUrl"], filingDate);
        var outcome = await service.UploadAsync(
            new UploadDocumentRequest(OrganizationId, file.FileName, buffer.ToArray(), metadata), ct);

        return outcome switch
        {
            UploadOutcome.Accepted a => Results.Accepted(
                $"/api/ingestion-jobs/{a.JobId}", new { a.DocumentId, a.VersionId, a.JobId, a.Issues }),
            UploadOutcome.NeedsReview r => Results.Accepted(
                $"/api/documents/{r.DocumentId}", new { r.DocumentId, r.VersionId, JobId = (Guid?)null, NeedsReview = true, r.Issues }),
            UploadOutcome.Duplicate d => Results.Ok(new { d.DocumentId, d.VersionId, d.JobId, Duplicate = true }),
            UploadOutcome.Invalid i => Results.ValidationProblem(i.Errors.ToDictionary(e => e.Key, e => e.Value)),
            _ => Results.Problem(),
        };
    }

    private static async Task<IResult> ReplaceAsync(Guid id, HttpRequest request, IDocumentService service,
        IOptions<IngestionOptions> options, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Send multipart/form-data with a 'file' part."] });
        var form = await request.ReadFormAsync(ct);
        var file = form.Files["file"];
        if (file is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["A 'file' part is required."] });
        if (file.Length > options.Value.MaxUploadBytes)
            return Results.Problem("The replacement file exceeds the maximum upload size.", statusCode: 413);
        using var buffer = new MemoryStream((int)file.Length);
        await using (var stream = file.OpenReadStream()) await stream.CopyToAsync(buffer, ct);
        var outcome = await service.ReplaceAsync(id, new UploadDocumentRequest(OrganizationId, file.FileName,
            buffer.ToArray(), new UploadMetadata(null, null, null, null, null, null, null)), ct);
        return outcome switch
        {
            UploadOutcome.Accepted a => Results.Accepted($"/api/ingestion-jobs/{a.JobId}", new { a.DocumentId, a.VersionId, a.JobId, a.Issues }),
            UploadOutcome.Duplicate d => Results.Ok(new { d.DocumentId, d.VersionId, d.JobId, Duplicate = true }),
            UploadOutcome.NotFound => Results.NotFound(),
            UploadOutcome.Conflict c => Results.Problem(c.Message, statusCode: 409),
            UploadOutcome.Invalid i => Results.ValidationProblem(i.Errors.ToDictionary(e => e.Key, e => e.Value)),
            _ => Results.Problem(),
        };
    }

    private static async Task<IResult> ConfirmAsync(
        Guid id, ConfirmMetadataRequest body, IDocumentService service, CancellationToken ct) =>
        await service.ConfirmMetadataAsync(OrganizationId, id, body, ct) switch
        {
            ConfirmOutcome.Confirmed c => Results.Accepted($"/api/ingestion-jobs/{c.JobId}", new { c.DocumentId, c.VersionId, c.JobId }),
            ConfirmOutcome.Invalid i => Results.ValidationProblem(i.Errors.ToDictionary(e => e.Key, e => e.Value)),
            ConfirmOutcome.NotInReview => Results.Problem("This document is not waiting for metadata review.", statusCode: StatusCodes.Status409Conflict),
            ConfirmOutcome.NotFound => Results.NotFound(),
            _ => Results.Problem(),
        };

    private static async Task<IResult> ListAsync(
        IDocumentService service,
        string? ticker, string? status, string? filingType, int? fiscalYear, int? page, int? pageSize,
        CancellationToken ct) =>
        Results.Ok(await service.ListAsync(
            new DocumentListQuery(OrganizationId, ticker, status, filingType, fiscalYear, page ?? 1, pageSize ?? 20), ct));

    private static async Task<IResult> GetAsync(Guid id, IDocumentService service, CancellationToken ct) =>
        await service.GetAsync(OrganizationId, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();

    private static async Task<IResult> DeleteAsync(Guid id, IDocumentService service, CancellationToken ct) =>
        await service.DeleteAsync(OrganizationId, id, ct) switch
        {
            DeleteDocumentOutcome.Deleted => Results.NoContent(),
            DeleteDocumentOutcome.NotFound => Results.NotFound(),
            DeleteDocumentOutcome.InProgress => Results.Problem(
                "Wait for indexing to finish before removing this document.", statusCode: StatusCodes.Status409Conflict),
            _ => Results.Problem(),
        };

    private static async Task<IResult> GetFileAsync(
        Guid id, Guid? versionId, HttpContext http, IDocumentService service, CancellationToken ct)
    {
        var file = await service.OpenFileAsync(OrganizationId, id, versionId, ct);
        if (file is null) return Results.NotFound();

        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(file.Content, $"{file.ContentType}; charset=utf-8", file.Filename, enableRangeProcessing: true);
    }

    private static async Task<IResult> GetChunksAsync(
        Guid id, Guid? versionId, int? page, int? pageSize, IDocumentService service, CancellationToken ct) =>
        await service.ListChunksAsync(OrganizationId, id, versionId, page ?? 1, pageSize ?? 50, ct) is { } chunks
            ? Results.Ok(chunks)
            : Results.NotFound();

    private static async Task<IResult> GetJobAsync(Guid id, IDocumentService service, CancellationToken ct) =>
        await service.GetJobAsync(OrganizationId, id, ct) is { } job ? Results.Ok(job) : Results.NotFound();

    private static async Task<IResult> RetryJobAsync(Guid id, IDocumentService service, CancellationToken ct) =>
        await service.RetryJobAsync(OrganizationId, id, ct) is { } job ? Results.Accepted($"/api/ingestion-jobs/{id}", job) : Results.NotFound();
}
