using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Issue #131, ADR-0013 section 6: the label is 1-64 characters from the safe set.</summary>
public sealed class ApiCredentialLabelTests
{
    [Theory]
    [InlineData("ERP")]
    [InlineData("  Billing sync v2.1_prod-eu  ")]
    [InlineData("a")]
    public void Valid_labels_are_accepted_and_trimmed(string label)
    {
        var result = ApiCredentialLabel.Validate(label);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(label.Trim());
    }

    [Fact]
    public void A_label_of_64_characters_is_accepted_and_65_is_not()
    {
        ApiCredentialLabel.Validate(new string('a', 64)).IsSuccess.Should().BeTrue();
        ApiCredentialLabel.Validate(new string('a', 65)).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ERP/prod")]
    [InlineData("<script>")]
    [InlineData("tab\there")]
    [InlineData("line\nbreak")]
    [InlineData("café")]
    [InlineData("a@b.com")]
    public void Invalid_labels_are_a_Validation_error_that_does_not_echo_the_label(string? label)
    {
        var result = ApiCredentialLabel.Validate(label);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        result.Error.Code.Should().Be(ApiCredentialLabel.InvalidCode);
        if (!string.IsNullOrWhiteSpace(label))
        {
            result.Error.Message.Should().NotContain(label.Trim());
        }
    }
}
