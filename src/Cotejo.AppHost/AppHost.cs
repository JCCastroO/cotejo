var builder = DistributedApplication.CreateBuilder(args);

// Resource names are the connection-string names consumed by the Api and later client integrations.
// Passwords are Aspire-generated parameters (stored in user-secrets), never committed.
// Admin UIs (pgAdmin, Redis Insight, RabbitMQ management) are pre-wired to their resource and
// use the default container lifetime with no volumes, so they are dev-only conveniences.
var postgres = builder.AddPostgres("postgres")
    .WithPgAdmin();
var database = postgres.AddDatabase("cotejo");

var cache = builder.AddRedis("cache")
    .WithRedisInsight();

var messaging = builder.AddRabbitMQ("messaging")
    .WithManagementPlugin();

// AddProject<T> is obsolete in Aspire 17 in favour of AddDotnetProject(name, path); the task
// mandates the typed Projects.Cotejo_Api resource, so the warning is suppressed here only.
#pragma warning disable CS0618
builder.AddProject<Projects.Cotejo_Api>("api")
#pragma warning restore CS0618
    .WithReference(database)
    .WaitFor(database)
    .WithReference(cache)
    .WaitFor(cache)
    .WithReference(messaging)
    .WaitFor(messaging);

builder.Build().Run();