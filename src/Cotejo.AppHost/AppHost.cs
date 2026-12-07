using Microsoft.Extensions.Hosting;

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

// Keycloak (ADR-0011): the image tag is pinned to the default of Aspire.Hosting.Keycloak
// 17.0.1-preview.1.26602.2 (see the ADR-0005 implementation notes). There is no data volume, so
// state is thrown away on every restart and the realm file is the only source of truth. The admin
// password is a secret parameter read from user-secrets (Parameters:keycloak-admin-password).
var keycloakAdminPassword = builder.AddParameter("keycloak-admin-password", secret: true);
var keycloak = builder.AddKeycloak("keycloak", adminPassword: keycloakAdminPassword)
    .WithImageTag("26.8");

// ADR-0011 section 6: the realm file is a Development-only artifact (fixed dev passwords and secrets),
// so it is mounted and imported only when the AppHost runs in Development.
if (builder.Environment.IsDevelopment())
{
    keycloak.WithRealmImport("./Keycloak/cotejo-realm.json");
}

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
    .WaitFor(messaging)
    .WithReference(keycloak)
    .WaitFor(keycloak)
    .WithEnvironment(
        "Authentication__Authority",
        ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/cotejo"));

builder.Build().Run();