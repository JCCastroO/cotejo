using Cotejo.Api.Http;
using Cotejo.Application;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Cache;
using Cotejo.Data;
using Cotejo.Transport;
using Microsoft.Extensions.Compliance.Redaction;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Aspire client integrations: each reads the connection string the AppHost injects and adds its
// own health check (exposed on /health), tracing and metrics.
builder.AddData();
builder.AddCache();
builder.AddTransport();

// Runs the outbox relay in the background only when Outbox:Relay:Enabled is true (ADR-0008 section 3).
builder.AddOutboxRelay();

builder.Services.AddApplication();

// ADR-0009: OpenAPI document "v1" (served at /openapi/v1.json, Development only).
builder.Services.AddOpenApi(options =>
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Cotejo";
        return Task.CompletedTask;
    }));

// ADR-0010 section 9: ProblemDetails (no trace id) and the global exception handler.
builder.Services.AddCotejoProblemDetails();

// ADR-0010 section 10 (O7): classified values that reach a log parameter are erased, in every environment.
builder.Services.AddRedaction(redaction =>
    redaction.SetRedactor<ErasingRedactor>(CotejoDataTaxonomy.Personal, CotejoDataTaxonomy.Financial));
builder.Logging.EnableRedaction();

var app = builder.Build();

// Middleware order matters:
// 1. UseExceptionHandler first, so it wraps everything below and turns any unhandled exception into a
//    500 ProblemDetails (the registered IExceptionHandler logs it once at Error).
// 2. UseStatusCodePages next, so empty 4xx/5xx responses (e.g. unknown route 404) get a ProblemDetails body.
// 3. Endpoints (health, OpenAPI, Swagger UI, routes) after both.
app.UseExceptionHandler();
app.UseStatusCodePages();

// Development only, and only when Database:MigrateOnStartup is true (ADR-0008 section 9). Runs before
// app.Run(), so before the outbox relay hosted service starts.
await app.ApplyCotejoMigrationsAsync();

app.MapDefaultEndpoints();

// Same rule as /health: documentation is mapped in Development only, never behind a config flag.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Cotejo v1");
        options.RoutePrefix = "swagger";
    });
}

app.MapGet("/",() => "Hello World!");

app.Run();
