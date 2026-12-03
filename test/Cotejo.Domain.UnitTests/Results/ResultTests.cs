using Cotejo.Domain.Results;

namespace Cotejo.Domain.UnitTests.Results;

public class ResultTests
{
    private static readonly Error SomeError = Error.Conflict("payment.duplicate", "Payment already registered.");

    [Fact]
    public void Success_IsSuccessAndNotFailure()
    {
        var result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
    }

    [Fact]
    public void Failure_IsFailureAndCarriesError()
    {
        var result = Result.Failure(SomeError);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Same(SomeError, result.Error);
        Assert.Equal("payment.duplicate", result.Error.Code);
        Assert.Equal("Payment already registered.", result.Error.Message);
        Assert.Equal(ErrorKind.Conflict, result.Error.Kind);
    }

    [Fact]
    public void Failure_WithNullError_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Result.Failure(null!));
    }

    [Fact]
    public void Error_OnSuccess_Throws()
    {
        var result = Result.Success();

        Assert.Throws<InvalidOperationException>(() => result.Error);
    }

    [Fact]
    public void ImplicitConversion_FromError_CreatesFailure()
    {
        Result result = SomeError;

        Assert.True(result.IsFailure);
        Assert.Same(SomeError, result.Error);
    }

    [Fact]
    public void ImplicitConversion_FromNullError_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            Result result = (Error)null!;
            return result;
        });
    }
}
