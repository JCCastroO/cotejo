using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.UnitTests;

/// <summary>
/// Smoke test proving NSubstitute and AwesomeAssertions (ADR-0003, ADR-0005) are wired into this project.
/// </summary>
public class TestingToolsSmokeTests
{
    public sealed record GetPaymentAmount(string PaymentId) : IRequest<Result<decimal>>;

    [Fact]
    public async Task SubstitutedSender_ReturnsConfiguredResult_AndRecordsTheRequest()
    {
        var sender = Substitute.For<ISender>();
        var request = new GetPaymentAmount("payment-42");
        sender.Send(request, Arg.Any<CancellationToken>())
            .Returns(Result<decimal>.Failure(Error.NotFound("payment.not_found", "Payment not found.")));

        var result = await sender.Send(request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().BeEquivalentTo(new { Code = "payment.not_found", Kind = ErrorKind.NotFound });
        await sender.Received(1).Send(request, Arg.Any<CancellationToken>());
    }
}
