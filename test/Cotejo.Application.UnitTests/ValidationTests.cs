using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

public class ValidationTests
{
    private sealed record SampleRequest(string ContractId, decimal Amount);

    private sealed class SampleRequestValidator : AbstractValidator<SampleRequest>
    {
        public SampleRequestValidator()
        {
            RuleFor(x => x.ContractId).NotEmpty();
            RuleFor(x => x.Amount).GreaterThan(0m);
        }
    }

    [Fact]
    public void Validate_InvalidInput_ReturnsErrors()
    {
        var validator = new SampleRequestValidator();

        var result = validator.Validate(new SampleRequest(string.Empty, -1m));

        Assert.False(result.IsValid);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SampleRequest.ContractId));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SampleRequest.Amount));
    }

    [Fact]
    public void Validate_ValidInput_ReturnsNoErrors()
    {
        var validator = new SampleRequestValidator();

        var result = validator.Validate(new SampleRequest("contract-42", 150.25m));

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void AddApplication_WithValidatorScanning_BuildsWithoutDiErrors()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();

        var exception = Record.Exception(() =>
        {
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
            using var scope = provider.CreateScope();
            _ = scope.ServiceProvider.GetServices<IValidator<SampleRequest>>().ToList();
        });

        Assert.Null(exception);
    }
}
