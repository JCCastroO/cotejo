using Cotejo.Domain.Results;

namespace Cotejo.Domain.UnitTests;

/// <summary>
/// Smoke test proving NSubstitute and AwesomeAssertions (ADR-0003, ADR-0005) are wired into this project.
/// </summary>
public class TestingToolsSmokeTests
{
    /// <summary>Test-local port; Domain declares no abstractions yet.</summary>
    public interface IPaymentLookup
    {
        Result<decimal> FindAmount(string paymentId);
    }

    [Fact]
    public void Substitute_ReturnsConfiguredResult_AndRecordsTheCall()
    {
        var lookup = Substitute.For<IPaymentLookup>();
        lookup.FindAmount("payment-42").Returns(Result<decimal>.Success(150.25m));

        var result = lookup.FindAmount("payment-42");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(150.25m);
        lookup.Received(1).FindAmount("payment-42");
    }
}
