using Cotejo.Api.Http;
using Cotejo.Api.OpenApi;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Api.Platform;

/// <summary>
/// Platform tenant lifecycle (ADR-0014 sections 5, 7, 8 and 10), added to the platform route group so only the
/// <c>PlatformAdmin</c> policy reaches it: list, suspend, reactivate, abandon a pending onboarding and resend the admin
/// invite. Endpoints only parse the route and query and map the <see cref="Result"/>; the handlers own the rules and the audit.
/// Query strings other than <c>page</c> and <c>pageSize</c> on the list, and any query on the actions, are 400.
/// </summary>
internal static class TenantLifecycleEndpoints
{
    public const string UnknownParameterCode = "tenants.parameter_not_allowed";

    public static RouteGroupBuilder MapTenantLifecycle(this RouteGroupBuilder platform)
    {
        ArgumentNullException.ThrowIfNull(platform);

        platform.MapGet("/tenants", ListAsync)
            .WithName("ListTenants")
            .WithSummary("Lists tenants of every status, oldest first. Platform only.")
            .WithDescription(
                "Platform-only: needs a back-office (platform) token; a tenant token gets 403. Query: page (1-based, default 1) "
                + $"and pageSize (1 to {TenantErrors.MaxPageSize}, default {TenantErrors.DefaultPageSize}). Each item shows the status "
                + "(pending, active or suspended). The legal name and the CNPJ are returned to the platform caller and never logged. "
                + "Failures: 400 (paging or unknown query), 401, 403, 500, 503.")
            .Produces<TenantPageResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .AddOpenApiOperationTransformer(PlatformOperationTransformer.MarkPlatformOnlyAsync);

        MapAction(
            platform,
            "/tenants/{id}/suspend",
            "SuspendTenant",
            "Suspends an active tenant. Platform only.",
            "204 on success. Its tokens are rejected (403 auth.tenant_inactive) within the active-tenant cache TTL: at most 30 s "
            + "on each instance (ADR-0014 section 11). Failures: 400 (id or query), 401, 403, 404 tenants.not_found, 409 "
            + "tenancy.tenant_invalid_transition (not active), 500.",
            id => new SuspendTenantCommand(id));

        MapAction(
            platform,
            "/tenants/{id}/reactivate",
            "ReactivateTenant",
            "Reactivates a suspended tenant. Platform only.",
            "204 on success. Failures: 400 (id or query), 401, 403, 404 tenants.not_found, 409 tenancy.tenant_invalid_transition "
            + "(not suspended; a pending tenant is activated only by onboarding), 500.",
            id => new ReactivateTenantCommand(id));

        MapAction(
            platform,
            "/tenants/{id}/abandon-onboarding",
            "AbandonTenantOnboarding",
            "Abandons a pending onboarding. Platform only.",
            "Deletes the Keycloak admin user that onboarding created, marks the request Rejected (a retry of the original "
            + "Idempotency-Key replays 409 onboarding.abandoned) and deletes the pending tenant, which frees its CNPJ. 204 on "
            + "success. Active tenants cannot be deleted. Failures: 400, 401, 403, 404 tenants.not_found, 409 tenants.not_pending "
            + "or tenants.onboarding_in_progress, 500, 503 identity.unavailable (retry).",
            id => new AbandonOnboardingCommand(id));

        MapAction(
            platform,
            "/tenants/{id}/resend-invite",
            "ResendTenantAdminInvite",
            "Sends the tenant admin a new invite link. Platform only.",
            "Sends a new set-password and verify-e-mail link (72 hours by default) when the onboarding is pending or the admin has "
            + "not verified the e-mail yet. 204 on success. Failures: 400, 401, 403, 404 tenants.not_found, 409 "
            + "tenants.invite_not_available, tenants.admin_already_verified or tenants.onboarding_in_progress, 500, 503 "
            + "identity.unavailable.",
            id => new ResendAdminInviteCommand(id));

        return platform;
    }

    private static void MapAction(
        RouteGroupBuilder platform,
        string pattern,
        string name,
        string summary,
        string description,
        Func<Guid, IRequest<Result>> command) =>
        platform.MapPost(pattern, async (string id, HttpRequest request, ISender sender, CancellationToken cancellationToken) =>
            {
                if (request.Query.Count > 0)
                {
                    return QueryNotAllowed();
                }

                if (!Guid.TryParse(id, out var tenantId))
                {
                    return Result.Failure(TenantErrors.IdInvalid).ToHttpResult();
                }

                return (await sender.Send(command(tenantId), cancellationToken).ConfigureAwait(false)).ToHttpResult();
            })
            .WithName(name)
            .WithSummary(summary)
            .WithDescription("Platform-only: needs a back-office (platform) token; a tenant token gets 403. " + description)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AddOpenApiOperationTransformer(PlatformOperationTransformer.MarkPlatformOnlyAsync);

    private static async Task<IResult> ListAsync(HttpRequest request, ISender sender, CancellationToken cancellationToken)
    {
        int? page = null;
        int? pageSize = null;
        foreach (var (name, values) in request.Query)
        {
            var parsed = values.Count == 1 && int.TryParse(values[0], out var number) ? number : (int?)null;
            switch (name)
            {
                case "page" when parsed is not null:
                    page = parsed;
                    break;
                case "pageSize" when parsed is not null:
                    pageSize = parsed;
                    break;
                case "page" or "pageSize":
                    return Result.Failure(Error.Validation(TenantErrors.PageInvalidCode, "The page and the page size must be whole numbers.")).ToHttpResult();
                default:
                    return QueryNotAllowed();
            }
        }

        var result = await sender.Send(new ListTenantsQuery(page, pageSize), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<TenantPageResponse>.Success(new TenantPageResponse(
                [.. result.Value.Items.Select(TenantListItemResponse.From)],
                result.Value.Page,
                result.Value.PageSize,
                result.Value.TotalCount)).ToHttpResult()
            : result.ToHttpResult();
    }

    private static IResult QueryNotAllowed() =>
        Result.Failure(Error.Validation(UnknownParameterCode, "That query parameter is not accepted.")).ToHttpResult();
}
