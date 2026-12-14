using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cotejo.Api.IntegrationTests.Infrastructure;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #145, ADR-0014 sections 5 to 7, end to end against a real Keycloak and Mailpit: a back-office token onboards a
/// company, the invite e-mail (sender and link lifetime checked) leads to setting a password, and the new admin's token
/// carries the returned <c>tenant_id</c>.
/// </summary>
[Collection(OnboardingStackCollection.Name)]
public sealed partial class OnboardingEndToEndTests(OnboardingStackFixture stack)
{
    private const string RealmSender = "no-reply@cotejo.test";
    private const string NewPassword = "N3w-Passw0rd-for-e2e!";

    [Fact]
    public async Task The_invite_link_sets_a_password_and_the_new_admin_token_carries_the_returned_tenant_id()
    {
        var email = $"admin-{Guid.NewGuid():N}@e2e.cotejo.test";
        using var keycloak = new HttpClient { BaseAddress = stack.KeycloakAddress };
        using var mailpit = new HttpClient { BaseAddress = stack.MailpitAddress };
        using var api = stack.Api.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            await TokenAsync(keycloak, OnboardingStackFixture.BackOfficeClientId, OnboardingStackFixture.BackOfficeSecret));

        var started = DateTimeOffset.UtcNow;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/tenants")
        {
            Content = JsonContent.Create(new
            {
                legalName = "Empresa E2E " + Guid.NewGuid().ToString("N"),
                cnpj = "11.222.333/0001-81",
                adminEmail = email,
                adminFirstName = "Ada",
                adminLastName = "Admin",
            }),
        };
        request.Headers.Add("Idempotency-Key", "e2e-" + Guid.NewGuid().ToString("N"));
        using var response = await api.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var tenantId = body["tenantId"]!.GetValue<Guid>();
        body["status"]!.GetValue<string>().Should().Be("active");
        body["adminInvitation"]!.GetValue<string>().Should().Be("sent");

        // The invite: one e-mail, from the realm SMTP sender, with an action-token link that lives 72 hours.
        var message = await WaitForMessageAsync(mailpit, email);
        message["From"]!["Address"]!.GetValue<string>().Should().Be(RealmSender);
        var link = LinkIn(message);
        var expires = ExpiryOf(link);
        (expires - started).Should().BeGreaterThan(TimeSpan.FromHours(72) - TimeSpan.FromMinutes(2));
        (expires - DateTimeOffset.UtcNow).Should().BeLessThan(TimeSpan.FromHours(72) + TimeSpan.FromMinutes(2));

        // The link leads to setting a password.
        await CompleteInviteAsync(link);

        // The new admin signs in and the token carries the tenant id of the 201 body.
        var token = await PasswordTokenAsync(keycloak, email, NewPassword);
        var claims = ClaimsOf(token);
        claims["tenant_id"]!.GetValue<string>().Should().Be(tenantId.ToString());
        claims["principal_type"]!.GetValue<string>().Should().Be("user");
        claims["roles"]!.AsArray().Select(role => role!.GetValue<string>()).Should().Contain("tenant-admin");

        // The Api accepts it as a tenant principal.
        using var asAdmin = stack.Api.CreateClient();
        asAdmin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var credentials = await asAdmin.GetAsync("/api/v1/api-credentials");
        credentials.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<JsonObject> WaitForMessageAsync(HttpClient mailpit, string email)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var search = await mailpit.GetFromJsonAsync<JsonObject>($"api/v1/search?query={Uri.EscapeDataString("to:" + email)}");
            var messages = search!["messages"]!.AsArray();
            if (messages.Count > 0)
            {
                messages.Should().ContainSingle("exactly one invite is sent");
                return (await mailpit.GetFromJsonAsync<JsonObject>($"api/v1/message/{messages[0]!["ID"]!.GetValue<string>()}"))!;
            }

            await Task.Delay(500);
        }

        throw new TimeoutException("The invite e-mail did not arrive in Mailpit.");
    }

    private static Uri LinkIn(JsonObject message)
    {
        var text = message["Text"]!.GetValue<string>();
        var match = ActionLink().Match(text);
        match.Success.Should().BeTrue("the invite carries an action-token link");
        return new Uri(System.Net.WebUtility.HtmlDecode(match.Value));
    }

    private static DateTimeOffset ExpiryOf(Uri link)
    {
        var key = System.Web.HttpUtility.ParseQueryString(link.Query)["key"]!;
        return DateTimeOffset.FromUnixTimeSeconds(ClaimsOf(key)["exp"]!.GetValue<long>());
    }

    // Walks the Keycloak action pages: sets the password where asked, submits any other form as it is.
    private static async Task CompleteInviteAsync(Uri link)
    {
        // Keycloak marks its cookies Secure, which a cookie container refuses to send over the plain-http test
        // container: this minimal browser keeps them by hand and follows redirects itself.
        using var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
        using var http = new HttpClient(handler);
        var browser = new CookieBrowser(http);
        var page = await browser.SendAsync(HttpMethod.Get, link, null);
        var passwordSet = false;

        for (var step = 0; step < 6; step++)
        {
            var html = await page.Content.ReadAsStringAsync();
            page.IsSuccessStatusCode.Should().BeTrue(html);
            var form = FormIn(html);
            if (form is null)
            {
                // Keycloak first asks to confirm the link: "Click here to proceed".
                var proceed = ProceedLink().Match(html);
                if (!proceed.Success)
                {
                    break;
                }

                page = await browser.SendAsync(HttpMethod.Get, new Uri(page.RequestMessage!.RequestUri!, WebUtility.HtmlDecode(proceed.Groups["href"].Value)), null);
                continue;
            }

            var fields = form.Value.Fields;
            if (fields.ContainsKey("password-new"))
            {
                fields["password-new"] = NewPassword;
                fields["password-confirm"] = NewPassword;
                passwordSet = true;
            }

            var target = new Uri(page.RequestMessage!.RequestUri!, System.Net.WebUtility.HtmlDecode(form.Value.Action));
            page = await browser.SendAsync(HttpMethod.Post, target, new FormUrlEncodedContent(fields));
        }

        passwordSet.Should().BeTrue("the link leads to the set-password form");
    }

    private sealed class CookieBrowser(HttpClient http)
    {
        private readonly Dictionary<string, string> _cookies = [];

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, HttpContent? content)
        {
            for (var hop = 0; hop < 10; hop++)
            {
                using var request = new HttpRequestMessage(method, uri) { Content = content };
                if (_cookies.Count > 0)
                {
                    request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value)));
                }

                var response = await http.SendAsync(request);
                if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                {
                    foreach (var setCookie in setCookies)
                    {
                        var pair = setCookie.Split(';')[0].Split('=', 2);
                        _cookies[pair[0]] = pair[1];
                    }
                }

                if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.MovedPermanently) || response.Headers.Location is null)
                {
                    return response;
                }

                uri = new Uri(uri, response.Headers.Location);
                method = HttpMethod.Get;
                content = null;
                response.Dispose();
            }

            throw new InvalidOperationException("Too many redirects.");
        }
    }

    private static (string Action, Dictionary<string, string> Fields)? FormIn(string html)
    {
        var form = FormTag().Match(html);
        if (!form.Success)
        {
            return null;
        }

        var fields = new Dictionary<string, string>();
        foreach (Match input in InputTag().Matches(form.Groups["body"].Value))
        {
            var name = Attribute(input.Value, "name");
            if (name is not null && Attribute(input.Value, "type") is not ("submit" or "button"))
            {
                fields[name] = System.Net.WebUtility.HtmlDecode(Attribute(input.Value, "value") ?? string.Empty);
            }
        }

        return (Attribute(form.Value, "action")!, fields);

        static string? Attribute(string tag, string name)
        {
            var match = Regex.Match(tag, @"(?<![\w-])" + name + "=\"(?<v>[^\"]*)\"");
            return match.Success ? match.Groups["v"].Value : null;
        }
    }

    private static async Task<string> TokenAsync(HttpClient keycloak, string clientId, string secret) =>
        await RequestTokenAsync(keycloak, new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
        });

    private static async Task<string> PasswordTokenAsync(HttpClient keycloak, string username, string password) =>
        await RequestTokenAsync(keycloak, new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = "cotejo-dev",
            ["username"] = username,
            ["password"] = password,
        });

    private static async Task<string> RequestTokenAsync(HttpClient keycloak, Dictionary<string, string> form)
    {
        using var response = await keycloak.PostAsync("realms/cotejo/protocol/openid-connect/token", new FormUrlEncodedContent(form));
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(text);
        return JsonNode.Parse(text)!["access_token"]!.GetValue<string>();
    }

    private static JsonObject ClaimsOf(string jwt)
    {
        var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        return JsonNode.Parse(Convert.FromBase64String(payload))!.AsObject();
    }

    [GeneratedRegex(@"https?://[^\s""<>]*action-token[^\s""<>]*")]
    private static partial Regex ActionLink();

    [GeneratedRegex(@"<a\b[^>]*href=""(?<href>[^""]*)""[^>]*>[^<]*proceed", RegexOptions.IgnoreCase)]
    private static partial Regex ProceedLink();

    [GeneratedRegex(@"<form\b[^>]*>(?<body>.*?)</form>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex FormTag();

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InputTag();
}
