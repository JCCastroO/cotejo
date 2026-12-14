using System.ComponentModel;
using System.Text.Json.Serialization;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Api.Platform;

/// <summary>
/// Body of <c>POST /api/v1/platform/tenants</c> (ADR-0014 section 4). Exactly these five members: any other member, a
/// tenant id included, fails with 400. Every member is Personal data (ADR-0010).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OnboardTenantRequest(
    [property: Personal, Description("The company legal name: 1 to 200 characters after trimming.")]
    string? LegalName,
    [property: Personal, Description("The company CNPJ, 14 characters: the 12-character root and order are digits or uppercase letters A-Z (alphanumeric CNPJ, Receita Federal IN 2.229/2024) and the last 2 characters are numeric check digits. The usual mask (NN.NNN.NNN/NNNN-NN) is accepted. Format and check digits are validated.")]
    string? Cnpj,
    [property: Personal, Description("The e-mail of the first tenant admin: at most 254 characters. It receives the invite.")]
    string? AdminEmail,
    [property: Personal, Description("The first name of the first tenant admin: 1 to 100 characters after trimming.")]
    string? AdminFirstName,
    [property: Personal, Description("The last name of the first tenant admin: 1 to 100 characters after trimming.")]
    string? AdminLastName);

/// <summary>The 201 body of an onboarding. Never carries a secret: the admin sets the password from the invite link.</summary>
/// <param name="TenantId">The new tenant. Appears in this body only, never in logs or errors.</param>
/// <param name="Status">Always <c>active</c>.</param>
/// <param name="AdminInvitation">Always <c>sent</c>.</param>
public sealed record OnboardedTenantResponse(
    [property: Description("The id of the new tenant; the tenant_id claim of its users.")]
    Guid TenantId,
    [property: Description("The tenant status: 'active'.")]
    string Status,
    [property: Description("The state of the admin invitation: 'sent'. The link lives for Onboarding:InviteLinkLifetime (72 hours by default).")]
    string AdminInvitation);
