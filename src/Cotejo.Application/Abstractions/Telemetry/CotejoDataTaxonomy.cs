using Microsoft.Extensions.Compliance.Classification;

namespace Cotejo.Application.Abstractions.Telemetry;

/// <summary>
/// The Cotejo data taxonomy (ADR-0010 section 10, O7). A classified value may reach a log parameter only with
/// the matching attribute, and the redaction registered by <c>Cotejo.Api</c> erases it.
/// </summary>
public static class CotejoDataTaxonomy
{
    /// <summary>The taxonomy name shared by all Cotejo classifications.</summary>
    public const string Name = "Cotejo";

    /// <summary>CPF/CNPJ, names, e-mail, bank accounts.</summary>
    public static DataClassification Personal { get; } = new(Name, nameof(Personal));

    /// <summary>Monetary amounts, tenant ids.</summary>
    public static DataClassification Financial { get; } = new(Name, nameof(Financial));
}

/// <summary>Marks personal data: CPF/CNPJ, names, e-mail, bank accounts.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PersonalAttribute() : DataClassificationAttribute(CotejoDataTaxonomy.Personal);

/// <summary>Marks financial data: monetary amounts, tenant ids.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class FinancialAttribute() : DataClassificationAttribute(CotejoDataTaxonomy.Financial);
