using Cotejo.Api.Http;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Cotejo.Api.Authentication;

/// <summary>
/// The token contract of ADR-0011 section 2: one trusted issuer, audience <c>cotejo-api</c>, asymmetric
/// signatures, <c>exp</c>/<c>nbf</c> validated with 30 s of skew, flat <c>roles</c> claim, no error details to
/// the client. Settings come from the validated <see cref="AuthenticationSettings"/>.
/// </summary>
internal sealed class ConfigureJwtBearerOptions(IOptions<AuthenticationSettings> settings) : IConfigureNamedOptions<JwtBearerOptions>
{
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public const string RoleClaimType = "roles";

    private static readonly string[] AsymmetricAlgorithms =
    [
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512,
    ];

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(options);
        var values = settings.Value;

        options.Authority = values.Authority;
        options.Audience = values.Audience;
        options.RequireHttpsMetadata = values.RequireHttpsMetadata;
        options.IncludeErrorDetails = false;
        options.SaveToken = false;

        // Keep claim names as issued (sub, roles), not remapped to the legacy WS-Federation URIs.
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = values.Authority,
            ValidateAudience = true,
            ValidAudience = values.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = AsymmetricAlgorithms,
            ClockSkew = ClockSkew,
            RoleClaimType = RoleClaimType,
        };

        options.Events = new JwtBearerEvents
        {
            // No token or an invalid one: 401 with a ProblemDetails body, never the framework's error header.
            OnChallenge = async context =>
            {
                context.HandleResponse();
                await AuthProblemWriter.WriteUnauthenticatedAsync(context.HttpContext);
            },
            OnForbidden = context => AuthProblemWriter.WriteForbiddenAsync(context.HttpContext),
        };
    }

    public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);
}
