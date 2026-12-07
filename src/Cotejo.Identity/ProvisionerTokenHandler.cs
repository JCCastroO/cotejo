using System.Net;
using System.Net.Http.Headers;

namespace Cotejo.Identity;

/// <summary>
/// Adds the cached provisioner bearer token to each Admin API request (ADR-0013 section 4). It sits inside the
/// resilience pipeline, so a retried GET gets a fresh token when the cached one was dropped.
/// </summary>
internal sealed class ProvisionerTokenHandler(ProvisionerTokenProvider tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var token = await tokens.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            tokens.Invalidate(token);
        }

        return response;
    }
}
