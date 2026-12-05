using Cotejo.Api.Http;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Adds endpoints that return failed or successful results through <c>ToHttpResult()</c>, test project only.
/// Mapped after the Api pipeline (<c>next(app)</c> first), like <see cref="ThrowingEndpointsStartupFilter"/>.
/// </summary>
public sealed class ResultEndpointsStartupFilter : IStartupFilter
{
    public const string NotFoundPath = "/__test/result/not-found";
    public const string UnexpectedPath = "/__test/result/unexpected";
    public const string OkPath = "/__test/result/ok";

    public const string NotFoundCode = "thing.not_found";
    public const string NotFoundMessage = "The thing was not found.";
    public const string UnexpectedCode = "thing.broken";
    public const string SecretMessage = "planted-secret-result-message-42be";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        next(app);

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(NotFoundPath, () =>
                Result<string>.Failure(Error.NotFound(NotFoundCode, NotFoundMessage)).ToHttpResult());
            endpoints.MapGet(UnexpectedPath, () =>
                Result.Failure(Error.Unexpected(UnexpectedCode, SecretMessage)).ToHttpResult());
            endpoints.MapGet(OkPath, () => Result<string>.Success("hello").ToHttpResult());
        });
    };
}
