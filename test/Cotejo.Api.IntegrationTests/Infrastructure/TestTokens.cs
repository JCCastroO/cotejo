using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Mints access tokens for tests with a locally generated RSA key, so no Keycloak is needed. The Api is pointed
/// at the matching public key by <see cref="CotejoApiFactory"/>. Nothing here is a real credential.
/// </summary>
public static class TestTokens
{
    public const string Issuer = "https://keycloak.test/realms/cotejo";

    public const string Audience = "cotejo-api";

    public const string DefaultSubject = "7c1d5a52-0c9e-4f0e-9d2b-3a6f1e8b4c10";

    public const string DefaultTenantId = "00000000-5eed-0000-0000-000000000001";

    public const string DefaultClientId = "cotejo-dev";

    public const string BackOfficeClientId = "cotejo-backoffice-dev";

    /// <summary>The key the Api trusts in tests.</summary>
    public static RsaSecurityKey SigningKey { get; } = NewKey("test-signing-key");

    /// <summary>A different key: tokens signed with it have a bad signature.</summary>
    public static RsaSecurityKey OtherKey { get; } = NewKey("other-signing-key");

    /// <summary>Mints a token; every argument defaults to a valid token (5 minutes of lifetime).</summary>
    public static string Create(
        string issuer = Issuer,
        string audience = Audience,
        string subject = DefaultSubject,
        string? tenantId = DefaultTenantId,
        IEnumerable<string>? roles = null,
        DateTime? notBefore = null,
        DateTime? expires = null,
        SecurityKey? key = null,
        string? principalType = "user",
        IReadOnlyDictionary<string, object?>? claimOverrides = null)
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = subject,
            ["roles"] = (roles ?? ["viewer"]).ToArray(),
            ["azp"] = DefaultClientId,
        };

        // A null tenant id leaves the claim out, as a platform token has none (ADR-0014 section 1).
        if (tenantId is not null)
        {
            claims["tenant_id"] = tenantId;
        }

        if (principalType is not null)
        {
            claims["principal_type"] = principalType;
        }

        // A null override removes the claim; any other value (string, array, number) replaces it as given.
        foreach (var (name, value) in claimOverrides ?? new Dictionary<string, object?>())
        {
            if (value is null)
            {
                claims.Remove(name);
            }
            else
            {
                claims[name] = value;
            }
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = notBefore ?? now,
            NotBefore = notBefore ?? now.AddSeconds(-1),
            Expires = expires ?? now.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256),
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>
    /// Mints the token of a back-office client (ADR-0014 section 1): <c>principal_type = platform</c>, no
    /// <c>tenant_id</c> and <c>roles = [platform-admin]</c>. Arguments override as in <see cref="Create"/>.
    /// </summary>
    public static string CreatePlatform(
        IEnumerable<string>? roles = null,
        IReadOnlyDictionary<string, object?>? claimOverrides = null,
        string? principalType = "platform")
    {
        var overrides = new Dictionary<string, object?> { ["azp"] = BackOfficeClientId };
        foreach (var (name, value) in claimOverrides ?? new Dictionary<string, object?>())
        {
            overrides[name] = value;
        }

        return Create(tenantId: null, roles: roles ?? ["platform-admin"], principalType: principalType, claimOverrides: overrides);
    }

    private static RsaSecurityKey NewKey(string keyId) => new(RSA.Create(2048)) { KeyId = keyId };
}
