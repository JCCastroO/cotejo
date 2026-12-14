using System.Text.Json;
using Cotejo.Api.Http;
using Cotejo.Api.OpenApi;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Api.Platform;

/// <summary>
/// <c>POST /api/v1/platform/tenants</c> (ADR-0014 sections 4 to 8): back-office onboarding of a customer company. Added to the
/// platform route group, so only the <c>PlatformAdmin</c> policy reaches it. The endpoint only reads the header and the body
/// and maps the <see cref="Result{T}"/>; the handler owns validation, idempotency and the steps.
/// </summary>
internal static class OnboardTenantEndpoint
{
    public const string BodyInvalidCode = "onboarding.body_invalid";

    public const string UnknownParameterCode = "onboarding.parameter_not_allowed";

    public static RouteGroupBuilder MapOnboardTenant(this RouteGroupBuilder platform)
    {
        ArgumentNullException.ThrowIfNull(platform);

        platform.MapPost("/tenants", OnboardAsync)
            .WithName("OnboardTenant")
            .WithSummary("Onboards a customer company and invites its first tenant admin. Platform only.")
            .WithDescription(
                "Platform-only: needs a back-office (platform) token with the platform-admin role; a tenant token gets 403. "
                + "Requires the Idempotency-Key header (1 to 64 printable ASCII characters). Returns 201 with tenantId, "
                + "status and adminInvitation, with 'Cache-Control: no-store'; the body never holds a secret, the admin sets "
                + "the password from the invite e-mail. A replay of the same key returns the original 201 with "
                + "'Idempotent-Replayed: true' and no side effects. The body has exactly legalName, cnpj, adminEmail, "
                + "adminFirstName and adminLastName; any other member (a tenant id included) is 400. The cnpj is the "
                + "alphanumeric CNPJ (12 characters of digits or uppercase letters A-Z plus 2 numeric check digits); the "
                + "mask is accepted. Failures: 400 (key, body, lengths, e-mail, CNPJ format or check digits), 401, 403, "
                + "409 onboarding.idempotency_key_reused, onboarding.in_progress, onboarding.cnpj_taken (never echoes the "
                + "CNPJ or names the holder) or onboarding.admin_email_taken, 503 identity.unavailable (with Retry-After; "
                + "retry with the same key), 500.")
            .Accepts<OnboardTenantRequest>("application/json")
            .Produces<OnboardedTenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AddOpenApiOperationTransformer(PlatformOperationTransformer.TransformAsync);

        return platform;
    }

    private static async Task<IResult> OnboardAsync(HttpRequest request, ISender sender, CancellationToken cancellationToken)
    {
        if (request.Query.Count > 0)
        {
            return Result.Failure(Error.Validation(UnknownParameterCode, "Query parameters are not accepted.")).ToHttpResult();
        }

        // Read by hand so an unknown member (a tenant id, for example) or malformed JSON is a Result error like any other 400.
        OnboardTenantRequest? body = null;
        if (request.HasJsonContentType())
        {
            try
            {
                body = await request.ReadFromJsonAsync<OnboardTenantRequest>(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                body = null;
            }
        }

        if (body is null)
        {
            return Result.Failure(Error.Validation(
                BodyInvalidCode,
                "The request body is not valid: it accepts only legalName, cnpj, adminEmail, adminFirstName and adminLastName."))
                .ToHttpResult();
        }

        // A repeated header is invalid: pass no key so the handler answers onboarding.idempotency_key_invalid.
        var keys = request.Headers[PlatformOperationTransformer.IdempotencyKeyHeader];
        var key = keys.Count == 1 ? keys[0] : null;

        var result = await sender
            .Send(new OnboardTenantCommand(key, body.LegalName, body.Cnpj, body.AdminEmail, body.AdminFirstName, body.AdminLastName), cancellationToken)
            .ConfigureAwait(false);

        return result.IsSuccess
            ? new OnboardedHttpResult<OnboardedTenantResponse>(
                new OnboardedTenantResponse(result.Value.TenantId, "active", "sent"), result.Value.Replayed)
            : new ErrorHttpResult(result.Error);
    }
}
