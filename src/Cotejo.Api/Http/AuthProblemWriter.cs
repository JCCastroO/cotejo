using Cotejo.Api.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Cotejo.Api.Http;

/// <summary>
/// Writes the 401 and 403 bodies through <see cref="IProblemDetailsService"/>, so the shared customization
/// (no trace id) applies. The body never carries the token, a claim value or the reason a token failed.
/// </summary>
internal static class AuthProblemWriter
{
    public const string UnauthenticatedDetail = "Authentication is required to access this resource.";

    public const string ForbiddenDetail = "You do not have permission to access this resource.";

    public static async Task WriteUnauthenticatedAsync(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = JwtBearerSchemeName;
        await WriteAsync(context, StatusCodes.Status401Unauthorized, AuthErrorCodes.Unauthenticated, UnauthenticatedDetail);
    }

    public static Task WriteForbiddenAsync(HttpContext context, string code = AuthErrorCodes.Forbidden) =>
        WriteAsync(context, StatusCodes.Status403Forbidden, code, DetailFor(code));

    private static string DetailFor(string code) => code switch
    {
        AuthErrorCodes.TenantMissing => "The token does not identify a tenant.",
        AuthErrorCodes.TenantInvalid => "The token carries an invalid tenant.",
        AuthErrorCodes.PrincipalInvalid => "The token carries an invalid principal type.",
        _ => ForbiddenDetail,
    };

    private const string JwtBearerSchemeName = "Bearer";

    private static async Task WriteAsync(HttpContext context, int status, string code, string detail)
    {
        var problemDetails = new ProblemDetails { Status = status, Detail = detail };
        problemDetails.Extensions["code"] = code;

        context.Response.StatusCode = status;
        var written = await context.RequestServices.GetRequiredService<IProblemDetailsService>()
            .TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problemDetails });

        if (!written)
        {
            await TypedResults.Problem(problemDetails).ExecuteAsync(context);
        }
    }
}
