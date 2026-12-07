using System.Security.Claims;
using System.Text.Json;
using Cotejo.Api.Authentication;
using Cotejo.Api.Http;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Domain.Results;
using Mediator;
using Microsoft.AspNetCore.Mvc;

namespace Cotejo.Api.Tenancy;

/// <summary>
/// <c>/api/v1/api-credentials</c> (ADR-0013 section 8): self-service machine credentials. Needs a <c>user</c>
/// principal with <c>tenant-admin</c>. The tenant comes only from the token, through <c>ITenantContext</c> in the
/// handlers; headers are never read, and a query string or an unknown body member is refused with 400.
/// </summary>
internal static class ApiCredentialEndpoints
{
    public const string Path = "/api/v1/api-credentials";

    public const string UnknownParameterCode = "api_credentials.parameter_not_allowed";

    public const string InvalidBodyCode = "api_credentials.body_invalid";

    public static IEndpointRouteBuilder MapApiCredentialEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Path)
            .RequireAuthorization(CotejoPolicies.ApiCredentialsAdmin)
            .WithTags("API credentials");

        group.MapPost("/", CreateAsync)
            .WithName("CreateApiCredential")
            .WithSummary("Creates an API credential for the caller's tenant.")
            .WithDescription(
                "Returns 201 with the client secret. The secret is returned once, by this response only, with "
                + "'Cache-Control: no-store'; Cotejo never stores it. Failures: 400 (label, unknown member or query), "
                + "403, 409 api_credentials.limit_reached, 503 identity.unavailable (with Retry-After), 500.")
            .Accepts<CreateApiCredentialRequest>("application/json")
            .Produces<CreatedApiCredentialResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/", ListAsync)
            .WithName("ListApiCredentials")
            .WithSummary("Lists the API credentials of the caller's tenant.")
            .WithDescription("Never returns a secret. Failures: 400 (any query), 403, 503 identity.unavailable (with Retry-After), 500.")
            .Produces<IReadOnlyList<ApiCredentialResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> CreateAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ISender sender,
        CancellationToken cancellationToken)
    {
        if (request.Query.Count > 0)
        {
            return QueryNotAllowed();
        }

        // Read by hand so an unknown member (such as tenantId) or malformed JSON becomes a Result error like any
        // other 400, not a framework binding failure.
        CreateApiCredentialRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<CreateApiCredentialRequest>(cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            body = null;
        }

        if (body is null)
        {
            return Result.Failure(Error.Validation(InvalidBodyCode, "The request body is not valid: it accepts only a 'label'."))
                .ToHttpResult();
        }

        var result = await sender.Send(
            new CreateApiCredentialCommand(
                body.Label,
                user.FindFirstValue("sub") ?? string.Empty,
                user.FindFirstValue(CotejoClaims.PrincipalType) ?? string.Empty),
            cancellationToken).ConfigureAwait(false);

        return result.ToSecretHttpResult(
            issued => new CreatedApiCredentialResponse(issued.ClientId, issued.Secret.Reveal(), issued.CreatedAt));
    }

    private static async Task<IResult> ListAsync(
        HttpRequest request, ISender sender, CancellationToken cancellationToken)
    {
        if (request.Query.Count > 0)
        {
            return QueryNotAllowed();
        }

        var result = await sender.Send(new ListApiCredentialsQuery(), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<IReadOnlyList<ApiCredentialResponse>>
                .Success(result.Value.Select(c => new ApiCredentialResponse(c.ClientId, c.Label, c.CreatedAt)).ToList())
                .ToHttpResult()
            : result.ToHttpResult();
    }

    private static IResult QueryNotAllowed() =>
        Result.Failure(Error.Validation(UnknownParameterCode, "Query parameters are not accepted; the tenant comes from the token."))
            .ToHttpResult();
}
