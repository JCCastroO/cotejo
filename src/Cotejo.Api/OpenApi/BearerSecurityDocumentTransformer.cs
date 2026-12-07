using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Cotejo.Api.OpenApi;

/// <summary>
/// Adds the JWT bearer security scheme to the OpenAPI document and requires it on every operation, so Swagger UI
/// offers "Authorize" (ADR-0009, ADR-0011). Minimal scheme added by the API credentials task; issue #122 may extend it.
/// </summary>
internal sealed class BearerSecurityDocumentTransformer : IOpenApiDocumentTransformer
{
    public const string SchemeName = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "A Keycloak access token for the cotejo realm.",
        };

        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SchemeName, document)] = [],
        });

        return Task.CompletedTask;
    }
}
