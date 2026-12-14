# Cotejo

Conciliator of signatures and payments: it receives the three versions of the same money, recalculates each step from
the contract and returns the difference in reais, with a name and owner.

## Local development

- Run everything: `dotnet run --project src/Cotejo.AppHost` (needs a container runtime).
- [Local authentication](docs/authentication.md): start Keycloak, get a token for a seed tenant, call the Api, add a tenant.
- [Local observability](docs/observability.md): logs, traces and metrics in the Aspire dashboard.
- [API credentials](docs/api-credentials.md): self-service machine credentials of a tenant.
- [Modules](docs/modules.md) and the [ADRs](docs/adr) for the architecture decisions.
