using System.Net;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;

namespace Cotejo.Api.IntegrationTests;

/// <summary>ADR-0009: OpenAPI document and Swagger UI, mapped in Development only.</summary>
[Collection(ApiCollection.Name)]
public sealed class ApiDocumentationTests(ApiFixture api)
{
    private const string DocumentPath = "/openapi/v1.json";

    [Fact]
    public async Task Get_openapi_document_in_Development_returns_200_json_titled_Cotejo()
    {
        using var client = api.Factory.CreateAnonymousClient();

        using var response = await client.GetAsync(DocumentPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        root.GetProperty("openapi").GetString().Should().StartWith("3.");
        root.GetProperty("info").GetProperty("title").GetString().Should().Be("Cotejo");
        root.GetProperty("paths").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task The_openapi_document_declares_an_http_bearer_scheme_and_a_global_security_requirement()
    {
        using var client = api.Factory.CreateAnonymousClient();

        using var response = await client.GetAsync(DocumentPath);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var bearer = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        bearer.GetProperty("type").GetString().Should().Be("http");
        bearer.GetProperty("scheme").GetString().Should().Be("bearer");
        bearer.GetProperty("bearerFormat").GetString().Should().Be("JWT");
        var requirement = root.GetProperty("security").EnumerateArray().Should().ContainSingle().Subject;
        requirement.GetProperty("Bearer").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Get_swagger_in_Development_follows_redirects_to_an_html_page_whose_config_references_the_document()
    {
        using var client = api.Factory.CreateAnonymousClient(); // follows redirects by default; no token: the UI is anonymous

        using var response = await client.GetAsync("/swagger");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.RequestMessage!.RequestUri!.AbsolutePath.Should().Be("/swagger/index.html");
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain("swagger-ui");

        // The UI config (the document URL) is served as a separate asset, index.js, not inline.
        using var config = await client.GetAsync("/swagger/index.js");
        config.StatusCode.Should().Be(HttpStatusCode.OK);
        (await config.Content.ReadAsStringAsync()).Should().Contain(DocumentPath);
    }

    [Theory]
    [InlineData(DocumentPath)]
    [InlineData("/swagger")]
    [InlineData("/swagger/index.html")]
    public async Task Documentation_routes_in_Production_return_404(string path)
    {
        await using var production = api.Factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        using var client = production.CreateClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
