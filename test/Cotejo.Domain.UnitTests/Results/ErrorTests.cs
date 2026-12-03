using Cotejo.Domain.Results;

namespace Cotejo.Domain.UnitTests.Results;

public class ErrorTests
{
    [Fact]
    public void Validation_CreatesErrorWithValidationKind()
    {
        var error = Error.Validation("contract.amount_invalid", "Amount must be positive.");

        Assert.Equal("contract.amount_invalid", error.Code);
        Assert.Equal("Amount must be positive.", error.Message);
        Assert.Equal(ErrorKind.Validation, error.Kind);
    }

    [Fact]
    public void NotFound_CreatesErrorWithNotFoundKind()
    {
        var error = Error.NotFound("contract.not_found", "Contract was not found.");

        Assert.Equal("contract.not_found", error.Code);
        Assert.Equal("Contract was not found.", error.Message);
        Assert.Equal(ErrorKind.NotFound, error.Kind);
    }

    [Fact]
    public void Conflict_CreatesErrorWithConflictKind()
    {
        var error = Error.Conflict("contract.duplicate", "Contract already exists.");

        Assert.Equal("contract.duplicate", error.Code);
        Assert.Equal("Contract already exists.", error.Message);
        Assert.Equal(ErrorKind.Conflict, error.Kind);
    }

    [Fact]
    public void Unexpected_CreatesErrorWithUnexpectedKind()
    {
        var error = Error.Unexpected("system.unexpected", "Something went wrong.");

        Assert.Equal("system.unexpected", error.Code);
        Assert.Equal("Something went wrong.", error.Message);
        Assert.Equal(ErrorKind.Unexpected, error.Kind);
    }

    [Fact]
    public void Errors_WithSameValues_AreEqual()
    {
        Assert.Equal(Error.NotFound("a", "b"), Error.NotFound("a", "b"));
        Assert.NotEqual(Error.NotFound("a", "b"), Error.Conflict("a", "b"));
    }
}
