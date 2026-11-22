using FinancialRag.Api.Endpoints;
using FinancialRag.Application.Configuration;
using FinancialRag.Application.Health;
using FinancialRag.Infrastructure;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));
builder.Services.AddInfrastructure(builder.Configuration);

const string FrontendCorsPolicy = "frontend";
var allowedOrigins = builder.Configuration.GetSection(CorsOptions.SectionName).Get<CorsOptions>()?.AllowedOrigins ?? [];
builder.Services.AddCors(o => o.AddPolicy(FrontendCorsPolicy, p =>
    p.WithOrigins(allowedOrigins).WithMethods("GET", "POST", "DELETE").AllowAnyHeader()));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors(FrontendCorsPolicy);

app.MapDocumentEndpoints();
app.MapRagEndpoints();

// Liveness: needs no database or credentials.
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "FinancialRag.Api" }))
    .WithName("Health");

// Readiness: database reachable, pgvector installed, migrations applied. OpenAI key is informational.
app.MapGet("/api/health/ready", async (
    IDatabaseDiagnostics diagnostics,
    IOptions<OpenAiOptions> openAi,
    CancellationToken ct) =>
{
    var report = ReadinessEvaluator.Evaluate(await diagnostics.CheckAsync(ct), openAi.Value.IsConfigured);
    return report.Ready ? Results.Ok(report) : Results.Json(report, statusCode: StatusCodes.Status503ServiceUnavailable);
}).WithName("Readiness");

app.Run();

public partial class Program;
