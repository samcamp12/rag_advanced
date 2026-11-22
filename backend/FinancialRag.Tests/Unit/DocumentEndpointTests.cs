using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FinancialRag.Application.Documents;
using FinancialRag.Application.Health;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FinancialRag.Tests.Unit;

public class DocumentEndpointTests
{
    private sealed class FakeService(UploadOutcome outcome) : IDocumentService
    {
        public UploadDocumentRequest? Last { get; private set; }

        public Task<UploadOutcome> UploadAsync(UploadDocumentRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(outcome);
        }

        public Guid? ReplacedDocumentId { get; private set; }
        public Task<UploadOutcome> ReplaceAsync(Guid documentId, UploadDocumentRequest request, CancellationToken ct)
        {
            ReplacedDocumentId = documentId;
            Last = request;
            return Task.FromResult(outcome);
        }

        public Task<PagedResult<DocumentSummary>> ListAsync(DocumentListQuery query, CancellationToken ct) =>
            Task.FromResult(new PagedResult<DocumentSummary>([], query.Page, query.PageSize, 0));

        public Task<DocumentDetail?> GetAsync(Guid organizationId, Guid documentId, CancellationToken ct) => Task.FromResult<DocumentDetail?>(null);
        public DeleteDocumentOutcome DeleteResult { get; set; } = DeleteDocumentOutcome.NotFound;
        public (Guid OrganizationId, Guid DocumentId)? LastDelete { get; private set; }

        public Task<DeleteDocumentOutcome> DeleteAsync(Guid organizationId, Guid documentId, CancellationToken ct)
        {
            LastDelete = (organizationId, documentId);
            return Task.FromResult(DeleteResult);
        }

        public Task<StoredFile?> OpenFileAsync(Guid organizationId, Guid documentId, Guid? versionId, CancellationToken ct) => Task.FromResult<StoredFile?>(null);
        public Task<PagedResult<ChunkView>?> ListChunksAsync(Guid organizationId, Guid documentId, Guid? versionId, int page, int pageSize, CancellationToken ct) => Task.FromResult<PagedResult<ChunkView>?>(null);
        public Task<JobView?> GetJobAsync(Guid organizationId, Guid jobId, CancellationToken ct) => Task.FromResult<JobView?>(null);
        public Task<JobView?> RetryJobAsync(Guid organizationId, Guid jobId, CancellationToken ct) => Task.FromResult<JobView?>(null);

        public ConfirmOutcome ConfirmResult { get; set; } = new ConfirmOutcome.NotFound();
        public ConfirmMetadataRequest? LastConfirm { get; private set; }

        public Task<ConfirmOutcome> ConfirmMetadataAsync(Guid organizationId, Guid documentId, ConfirmMetadataRequest request, CancellationToken ct)
        {
            LastConfirm = request;
            return Task.FromResult(ConfirmResult);
        }
    }

    private static WebApplicationFactory<Program> Factory(FakeService service) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Postgres", "Host=localhost;Database=unused");
            b.UseSetting("Ingestion:MaxUploadBytes", "1000");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Scoped<IDocumentService>(_ => service)));
        });

    private static MultipartFormDataContent Form(string filename, string content, params (string Key, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        form.Add(file, "file", filename);
        foreach (var (key, value) in fields) form.Add(new StringContent(value), key);
        return form;
    }

    [Fact]
    public async Task Upload_returns_202_with_ids_and_passes_file_and_metadata_through()
    {
        var accepted = new UploadOutcome.Accepted(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var service = new FakeService(accepted);
        using var factory = Factory(service);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents",
            Form("10-Q.md", "# Q2", ("ticker", "CRCL"), ("fiscalYear", "2025"), ("periodEnd", "2025-06-30"), ("filingType", "10-Q")));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal($"/api/ingestion-jobs/{accepted.JobId}", response.Headers.Location!.OriginalString);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(accepted.JobId, body.GetProperty("jobId").GetGuid());
        Assert.Equal("10-Q.md", service.Last!.Filename);
        Assert.Equal("# Q2", Encoding.UTF8.GetString(service.Last.Content));
        Assert.Equal(2025, service.Last.Metadata.FiscalYear);
        Assert.Equal(new DateOnly(2025, 6, 30), service.Last.Metadata.PeriodEnd);
    }

    [Fact]
    public async Task Upload_waiting_for_review_returns_202_with_issues_and_no_job()
    {
        var issue = new MetadataIssue("ticker", "ticker_mismatch", IssueSeverity.Blocking, "You entered CRCL but the cover lists IREN.");
        var review = new UploadOutcome.NeedsReview(Guid.NewGuid(), Guid.NewGuid(), [issue]);
        using var factory = Factory(new FakeService(review));
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents", Form("a.md", "# x", ("ticker", "CRCL"), ("filingDate", "2026-11-05")));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("needsReview").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("jobId").ValueKind);
        Assert.Equal("blocking", body.GetProperty("issues")[0].GetProperty("severity").GetString());
    }

    [Fact]
    public async Task Confirm_metadata_maps_each_outcome_to_a_status_code()
    {
        var service = new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty));
        using var factory = Factory(service);
        using var client = factory.CreateClient();
        var url = $"/api/documents/{Guid.NewGuid()}/confirm-metadata";
        var body = JsonContent.Create(new { ticker = "NBIS", filingDate = "2024-04-26" });

        service.ConfirmResult = new ConfirmOutcome.Confirmed(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(url, body)).StatusCode);
        Assert.Equal("NBIS", service.LastConfirm!.Ticker);
        Assert.Equal(new DateOnly(2024, 4, 26), service.LastConfirm.FilingDate);

        service.ConfirmResult = new ConfirmOutcome.NotInReview();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(url, JsonContent.Create(new { }))).StatusCode);

        service.ConfirmResult = new ConfirmOutcome.Invalid(new Dictionary<string, string[]> { ["ticker"] = ["required"] });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(url, JsonContent.Create(new { }))).StatusCode);

        service.ConfirmResult = new ConfirmOutcome.NotFound();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(url, JsonContent.Create(new { }))).StatusCode);
    }

    [Fact]
    public async Task Duplicate_upload_returns_200_with_existing_ids()
    {
        var duplicate = new UploadOutcome.Duplicate(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        using var factory = Factory(new FakeService(duplicate));
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents", Form("a.md", "# x", ("ticker", "BE")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("duplicate").GetBoolean());
        Assert.Equal(duplicate.DocumentId, body.GetProperty("documentId").GetGuid());
    }

    [Fact]
    public async Task Validation_errors_return_400_problem_details()
    {
        var invalid = new UploadOutcome.Invalid(new Dictionary<string, string[]> { ["ticker"] = ["required"] });
        using var factory = Factory(new FakeService(invalid));
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents", Form("a.md", "# x"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("required", body.GetProperty("errors").GetProperty("ticker")[0].GetString());
    }

    [Fact]
    public async Task Bad_numeric_and_date_fields_return_400_without_calling_the_service()
    {
        var service = new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty));
        using var factory = Factory(service);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents",
            Form("a.md", "# x", ("ticker", "BE"), ("fiscalYear", "abc"), ("periodEnd", "not-a-date")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(service.Last);
    }

    [Fact]
    public async Task Oversize_file_returns_413_before_the_service_is_called()
    {
        var service = new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty));
        using var factory = Factory(service);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/documents", Form("big.md", new string('a', 1001), ("ticker", "BE")));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Null(service.Last);
    }

    [Fact]
    public async Task Missing_file_part_returns_400()
    {
        using var factory = Factory(new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty)));
        using var client = factory.CreateClient();
        using var form = new MultipartFormDataContent { { new StringContent("BE"), "ticker" } };

        var response = await client.PostAsync("/api/documents", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_maps_outcomes_and_passes_the_current_organization_and_document()
    {
        var service = new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty));
        using var factory = Factory(service);
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        var url = $"/api/documents/{id}";

        service.DeleteResult = DeleteDocumentOutcome.Deleted;
        var response = await client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Equal((FinancialRag.Infrastructure.Persistence.AppDbContext.DevelopmentOrganizationId, id), service.LastDelete!.Value);

        service.DeleteResult = DeleteDocumentOutcome.InProgress;
        response = await client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Wait for indexing", await response.Content.ReadAsStringAsync());

        service.DeleteResult = DeleteDocumentOutcome.NotFound;
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Replacement_queues_a_new_version_with_the_document_id_and_original_bytes()
    {
        var accepted = new UploadOutcome.Accepted(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var service = new FakeService(accepted);
        using var factory = Factory(service); using var client = factory.CreateClient();
        var response = await client.PostAsync($"/api/documents/{accepted.DocumentId}/versions", Form("replacement.md", "# Changed budget"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(accepted.DocumentId, service.ReplacedDocumentId);
        Assert.Equal("# Changed budget", Encoding.UTF8.GetString(service.Last!.Content));
    }

    [Fact]
    public async Task Replacement_maps_not_found_and_conflict()
    {
        using var missing = Factory(new FakeService(new UploadOutcome.NotFound())); using var client = missing.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/documents/{Guid.NewGuid()}/versions", Form("a.md", "# x"))).StatusCode);
        using var busy = Factory(new FakeService(new UploadOutcome.Conflict("Indexing is active."))); using var busyClient = busy.CreateClient();
        Assert.Equal(HttpStatusCode.Conflict, (await busyClient.PostAsync($"/api/documents/{Guid.NewGuid()}/versions", Form("a.md", "# x"))).StatusCode);
    }

    [Fact]
    public async Task Unknown_document_returns_404()
    {
        using var factory = Factory(new FakeService(new UploadOutcome.Accepted(Guid.Empty, Guid.Empty, Guid.Empty)));
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/documents/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/documents/{Guid.NewGuid()}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/ingestion-jobs/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/ingestion-jobs/{Guid.NewGuid()}/retry", null)).StatusCode);
    }
}
