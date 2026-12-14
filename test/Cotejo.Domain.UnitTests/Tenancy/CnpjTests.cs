using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Domain.UnitTests.Tenancy;

/// <summary>Issue #139, ADR-0014 section 4: the CNPJ value object (numeric and alphanumeric, IN RFB 2.229/2024).</summary>
public class CnpjTests
{
    [Theory]
    [InlineData("11222333000181")]
    [InlineData("11.222.333/0001-81")]
    [InlineData(" 11.222.333/0001-81 ")]
    [InlineData("11444777000161")]
    [InlineData("12ABC34501DE35")]
    [InlineData("12.ABC.345/01DE-35")]
    [InlineData("12.abc.345/01de-35")]
    public void Accepts_valid_numeric_and_alphanumeric_values_with_or_without_mask(string input)
    {
        var result = Cnpj.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(14).And.Match(v => v == v.ToUpperInvariant());
    }

    [Fact]
    public void Normalizes_the_mask_and_the_case()
    {
        Cnpj.Create("12.abc.345/01de-35").Value.Value.Should().Be("12ABC34501DE35");
        Cnpj.Create("11.222.333/0001-81").Value.Value.Should().Be("11222333000181");
    }

    [Fact]
    public void Equal_values_are_equal_whatever_the_input_format()
    {
        Cnpj.Create("11.222.333/0001-81").Value.Should().Be(Cnpj.Create("11222333000181").Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1122233300018")]
    [InlineData("112223330001811")]
    [InlineData("11222333000182")]
    [InlineData("11222333000191")]
    [InlineData("12ABC34501DE36")]
    [InlineData("12ABC34501DE3A")]
    [InlineData("12ABC34501DEAA")]
    [InlineData("12ABC345*01DE35")]
    [InlineData("12ABC3450 1DE35")]
    [InlineData("12ÁBC34501DE35")]
    public void Rejects_invalid_values_with_a_Validation_error(string? input)
    {
        var result = Cnpj.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        result.Error.Code.Should().Be(Cnpj.InvalidCode);
    }

    [Theory]
    [InlineData("00000000000000")]
    [InlineData("11111111111111")]
    [InlineData("AAAAAAAAAAAA00")]
    public void Rejects_a_single_repeated_character(string input) =>
        Cnpj.Create(input).IsFailure.Should().BeTrue();

    [Fact]
    public void Error_message_and_ToString_never_carry_the_value()
    {
        const string input = "11222333000182";

        var result = Cnpj.Create(input);
        var valid = Cnpj.Create("11222333000181").Value;

        result.Error.Message.Should().NotContain("1122");
        valid.ToString().Should().NotContain("112223330001");
    }
}
