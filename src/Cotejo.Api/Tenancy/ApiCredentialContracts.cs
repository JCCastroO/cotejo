using System.ComponentModel;
using System.Text.Json.Serialization;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Api.Tenancy;

/// <summary>
/// Body of <c>POST /api/v1/api-credentials</c>. Unknown members (such as a <c>tenantId</c>) fail with 400: the tenant
/// comes only from the token (ADR-0012, ADR-0013 section 8).
/// </summary>
/// <param name="Label">The tenant's label: 1-64 characters from letters, digits, space, '.', '_' and '-'. Personal data.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateApiCredentialRequest(
    [property: Personal, Description("Label of the credential: 1 to 64 characters from letters, digits, space, '.', '_' and '-'.")]
    string? Label);

/// <summary>A newly created credential. The only response that ever carries the secret.</summary>
/// <param name="ClientId">The client id the integration uses to request tokens.</param>
/// <param name="ClientSecret">The secret.</param>
/// <param name="CreatedAt">When the credential was created (UTC).</param>
public sealed record CreatedApiCredentialResponse(
    [property: Description("The client id (cotejo-int-...) the integration uses to request tokens.")]
    string ClientId,
    [property: Description("The client secret. It is returned once, by this response only: Cotejo does not store it and no endpoint can read it again. Store it now.")]
    string ClientSecret,
    [property: Description("When the credential was created (UTC).")]
    DateTimeOffset CreatedAt);

/// <summary>A rotated credential. Carries the new secret, once.</summary>
/// <param name="ClientId">The client id, unchanged by the rotation.</param>
/// <param name="ClientSecret">The new secret.</param>
/// <param name="RotatedAt">When the secret was rotated (UTC).</param>
public sealed record RotatedApiCredentialResponse(
    [property: Description("The client id (cotejo-int-...), unchanged by the rotation.")]
    string ClientId,
    [property: Description("The new client secret. It is returned once, by this response only: Cotejo does not store it and no endpoint can read it again. The old secret stopped working at once; there is no overlap window.")]
    string ClientSecret,
    [property: Description("When the secret was rotated (UTC).")]
    DateTimeOffset RotatedAt);

/// <summary>A credential as listed. Never carries a secret.</summary>
/// <param name="ClientId">The client id.</param>
/// <param name="Label">The tenant's label. Personal data.</param>
/// <param name="CreatedAt">When the credential was created (UTC); absent when unknown.</param>
public sealed record ApiCredentialResponse(
    [property: Description("The client id (cotejo-int-...).")]
    string ClientId,
    [property: Personal, Description("The label the tenant gave the credential.")]
    string Label,
    [property: Description("When the credential was created (UTC); null when unknown.")]
    DateTimeOffset? CreatedAt);
