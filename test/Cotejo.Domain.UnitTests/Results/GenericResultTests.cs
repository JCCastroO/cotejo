using Cotejo.Domain.Results;

namespace Cotejo.Domain.UnitTests.Results;

public class GenericResultTests
{
    private static readonly Error SomeError = Error.Validation("contract.amount_invalid", "Amount must be positive.");

    [Fact]
    public void Success_CarriesValue()
    {
        var result = Result<decimal>.Success(150.25m);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(150.25m, result.Value);
    }

    [Fact]
    public void Failure_CarriesErrorCodeAndMessage()
    {
        var result = Result<decimal>.Failure(SomeError);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.NotNull(result.Error);
        Assert.Equal("contract.amount_invalid", result.Error.Code);
        Assert.Equal("Amount must be positive.", result.Error.Message);
        Assert.Equal(ErrorKind.Validation, result.Error.Kind);
    }

    [Fact]
    public void Value_OnFailure_Throws()
    {
        var result = Result<decimal>.Failure(SomeError);

        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public void Error_OnSuccess_Throws()
    {
        var result = Result<decimal>.Success(1m);

        Assert.Throws<InvalidOperationException>(() => result.Error);
    }

    [Fact]
    public void Failure_WithNullError_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Result<decimal>.Failure(null!));
    }

    [Fact]
    public void ImplicitConversion_FromValue_CreatesSuccess()
    {
        Result<string> result = "contract-42";

        Assert.True(result.IsSuccess);
        Assert.Equal("contract-42", result.Value);
    }

    [Fact]
    public void ImplicitConversion_FromError_CreatesFailure()
    {
        Result<string> result = SomeError;

        Assert.True(result.IsFailure);
        Assert.Same(SomeError, result.Error);
    }

    [Fact]
    public void ImplicitConversion_FromNullError_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            Result<string> result = (Error)null!;
            return result;
        });
    }

    [Fact]
    public void GenericResult_IsUsableAsNonGenericResult()
    {
        Result result = Result<int>.Failure(SomeError);

        Assert.True(result.IsFailure);
        Assert.Same(SomeError, result.Error);
    }
}
