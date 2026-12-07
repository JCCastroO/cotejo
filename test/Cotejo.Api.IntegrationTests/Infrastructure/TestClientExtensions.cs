using Microsoft.AspNetCore.Mvc.Testing;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

public static class TestClientExtensions
{
    /// <summary>
    /// A client with no <c>Authorization</c> header. <see cref="CotejoApiFactory"/> clients carry a valid token
    /// by default, so only tests about anonymous access or token failures need this.
    /// </summary>
    public static HttpClient CreateAnonymousClient(this WebApplicationFactory<Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        return client;
    }
}
