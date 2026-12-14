using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Cotejo.Api.OpenApi;

/// <summary>
/// Marks an operation as platform-only (ADR-0014 sections 1 and 9): the vendor extension <c>x-platform-only: true</c>, plus
/// the required <c>Idempotency-Key</c> header and the response headers of an onboarding.
/// </summary>
internal static class PlatformOperationTransformer
{
    public const string ExtensionName = "x-platform-only";

    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>Marks an operation platform-only (<c>x-platform-only</c>) without any onboarding header.</summary>
    public static Task MarkPlatformOnlyAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions[ExtensionName] = new JsonNodeExtension(JsonValue.Create(true));
        return Task.CompletedTask;
    }

    public static Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions[ExtensionName] = new JsonNodeExtension(JsonValue.Create(true));

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = IdempotencyKeyHeader,
            In = ParameterLocation.Header,
            Required = true,
            Description = "Identifies the onboarding: 1 to 64 printable ASCII characters. A retry with the same key and body returns the original 201 with 'Idempotent-Replayed: true' and no side effects; the same key with another body is 409 onboarding.idempotency_key_reused.",
            Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.String,
                MinLength = 1,
                MaxLength = 64,
                Pattern = "^[\\x20-\\x7E]{1,64}$",
            },
        });

        if (operation.Responses is not null && operation.Responses.TryGetValue("201", out var created) && created is OpenApiResponse response)
        {
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            response.Headers["Cache-Control"] = new OpenApiHeader
            {
                Description = "no-store.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            };
            response.Headers["Idempotent-Replayed"] = new OpenApiHeader
            {
                Description = "'true' when this is the recorded result of an earlier call with the same Idempotency-Key.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            };
        }

        return Task.CompletedTask;
    }
}
