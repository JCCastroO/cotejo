namespace Cotejo.Application.Tenancy;

/// <summary>A rotated API credential: the new secret is available only now and the old one is already invalid (ADR-0013 section 2).</summary>
/// <param name="ClientId">The client id, unchanged by the rotation.</param>
/// <param name="Secret">The new client secret, masked by <c>ToString</c>.</param>
/// <param name="RotatedAt">When the secret was rotated (UTC).</param>
public sealed record RotatedCredential(string ClientId, ClientSecret Secret, DateTimeOffset RotatedAt);
