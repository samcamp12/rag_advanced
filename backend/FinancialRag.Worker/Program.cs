using FinancialRag.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddIngestionWorker();

var host = builder.Build();
host.Run();
