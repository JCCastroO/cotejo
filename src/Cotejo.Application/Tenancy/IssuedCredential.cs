namespace Cotejo.Application.Tenancy;

/// <summary>A newly created API credential: the only moment its secret is available (ADR-0013 section 2).</summary>
/// <param name="ClientId">The client id (<c>cotejo-int-...</c>) the machine uses to request tokens.</param>
/// <param name="Secret">The client secret, masked by <c>ToString</c>.</param>
/// <param name="CreatedAt">When the credential was created (UTC).</param>
public sealed record IssuedCredential(string ClientId, ClientSecret Secret, DateTimeOffset CreatedAt);
