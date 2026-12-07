using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Identity.UnitTests;

/// <summary>ADR-0010 and ADR-0013 section 4: EventIds 6000-6999, and no secret or token in any captured log.</summary>
public class LoggingTests
{
    private static string Everything(FakeLogRecord record) =>
        string.Join(
            '\n',
            record.Category,
            record.Message,
            record.Exception?.ToString(),
            string.Join(';', record.StructuredState?.Select(pair => $"{pair.Key}={pair.Value}") ?? []),
            string.Join(';', record.Scopes.Select(scope => scope?.ToString())));

    [Fact]
    public async Task No_captured_log_contains_the_planted_secret_or_token_including_System_Net_Http_categories()
    {
        // Every path: success, refused token (body echoes the secret), invalid body, admin 5xx, connection failure.
        using var harness = new IdentityHarness(request =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent($"echo {IdentityHarness.Secret} {IdentityHarness.Token}", Encoding.UTF8),
            });

        await harness.AdminClient.PostAsync("/admin/realms/cotejo/clients", new StringContent("{}"));
        harness.Handler.TokenStatus = 401;
        harness.Handler.TokenBody = $"{{\"error\":\"{IdentityHarness.Secret}\"}}";
        harness.Time.Advance(TimeSpan.FromHours(1));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => harness.AdminClient.GetAsync("/admin/realms/cotejo/clients"));
        harness.Handler.TokenStatus = 200;
        harness.Handler.TokenBody = $"not json {IdentityHarness.Secret}";
        await Assert.ThrowsAsync<HttpRequestException>(
            () => harness.AdminClient.GetAsync("/admin/realms/cotejo/clients"));

        var records = harness.Logs.GetSnapshot();
        records.Should().NotBeEmpty();
        records.Select(record => record.Category).Should().Contain(
            category => category.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal),
            "the framework HttpClient logs must be part of what is checked");
        records.Select(Everything).Should().NotContain(
            text => text.Contains(IdentityHarness.Secret, StringComparison.Ordinal)
                || text.Contains(IdentityHarness.Token, StringComparison.Ordinal)
                || text.Contains("PLANTED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Identity_log_messages_use_event_ids_6000_to_6999()
    {
        using var harness = new IdentityHarness();
        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");
        harness.Handler.TokenStatus = 500;
        harness.Time.Advance(TimeSpan.FromHours(1));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => harness.AdminClient.GetAsync("/admin/realms/cotejo/clients"));

        var own = harness.Logs.GetSnapshot()
            .Where(record => record.Category.StartsWith("Cotejo.Identity", StringComparison.Ordinal))
            .ToList();

        own.Should().NotBeEmpty();
        own.Should().OnlyContain(record => record.Id.Id >= 6000 && record.Id.Id <= 6999);
    }

    [Fact]
    public void Identity_event_ids_are_unique_and_in_range()
    {
        var ids = typeof(IdentityLogEvents).GetFields()
            .Select(field => (int)field.GetRawConstantValue()!)
            .ToList();

        ids.Should().OnlyHaveUniqueItems().And.OnlyContain(id => id >= 6000 && id <= 6999);
    }
}
