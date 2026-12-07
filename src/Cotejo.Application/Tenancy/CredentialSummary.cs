using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy;

/// <summary>An API credential of a tenant as listed. Never carries a secret (ADR-0013 section 2).</summary>
/// <param name="ClientId">The client id (<c>cotejo-int-...</c>).</param>
/// <param name="Label">The tenant's label. Personal data (ADR-0013 section 6): never log it.</param>
/// <param name="CreatedAt">When the credential was created (UTC), or <see langword="null"/> when unknown.</param>
public sealed record CredentialSummary(string ClientId, [property: Personal] string Label, DateTimeOffset? CreatedAt);
