using Cotejo.Application;
using Cotejo.Cache;
using Cotejo.Data;
using Cotejo.Transport;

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

var app = builder.Build();

// Development only, and only when Database:MigrateOnStartup is true (ADR-0008 section 9). Runs before
// app.Run(), so before the outbox relay hosted service starts.
await app.ApplyCotejoMigrationsAsync();

app.MapDefaultEndpoints();

app.MapGet("/", () => "Hello World!");

app.Run();
