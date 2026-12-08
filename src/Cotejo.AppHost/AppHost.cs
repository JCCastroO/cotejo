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
// The provisioner client secret (ADR-0011 section 5, ADR-0013 section 4) is also a secret parameter
// (Parameters:cotejo-provisioner-secret). Keycloak reads it into the imported realm through the ${...}
// placeholder of the realm file, and the Api reads it as Identity:ProvisionerClientSecret. Never a literal.
var provisionerSecret = builder.AddParameter("cotejo-provisioner-secret", secret: true);
// The onboarding client (ADR-0014 section 6) is a separate client that holds user management only. Its
// secret is the secret parameter cotejo-onboarding-secret (Parameters:cotejo-onboarding-secret), injected
// into the realm file the same way. Never a literal.
var onboardingSecret = builder.AddParameter("cotejo-onboarding-secret", secret: true);
var keycloak = builder.AddKeycloak("keycloak", adminPassword: keycloakAdminPassword)
    .WithImageTag("26.8")
    .WithEnvironment("COTEJO_PROVISIONER_SECRET", provisionerSecret)
    .WithEnvironment("COTEJO_ONBOARDING_SECRET", onboardingSecret);

// ADR-0011 section 6: the realm file is a Development-only artifact (fixed dev passwords and secrets),
// so it is mounted and imported only when the AppHost runs in Development.
if (builder.Environment.IsDevelopment())
{
    keycloak.WithRealmImport("./Keycloak/cotejo-realm.json");

    // ADR-0014 section 7: the realm file points Keycloak's SMTP at host "mailpit", port 1025 (the resource
    // name is the container's network alias). Mailpit catches the invite e-mails; its web UI is on 8025.
    // Image tag pinned (ADR-0005 note, task #141); no volume, so the inbox is discarded on restart.
    builder.AddContainer("mailpit", "docker.io/axllent/mailpit", "v1.34.1")
        .WithEndpoint(targetPort: 1025, name: "smtp")
        .WithHttpEndpoint(targetPort: 8025, name: "http");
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
        ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/cotejo"))
    // ADR-0013 section 4: Cotejo.Identity calls the Keycloak Admin API as the cotejo-provisioner client.
    .WithEnvironment("Identity__BaseAddress", keycloak.GetEndpoint("http"))
    .WithEnvironment("Identity__ProvisionerClientSecret", provisionerSecret)
    // ADR-0014 section 6: the onboarding adapter calls the Admin API as the cotejo-onboarding client (users only).
    .WithEnvironment("Identity__OnboardingClientSecret", onboardingSecret);

builder.Build().Run();