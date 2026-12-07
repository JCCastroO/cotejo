using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cotejo.Identity.Tenancy;

/// <summary>
/// The part of the Keycloak client representation Cotejo reads and writes. Internal to this project: no Keycloak
/// DTO crosses the <c>ITenantClientManager</c> port (ADR-0013 section 2). Unknown members are ignored on read.
/// </summary>
internal sealed class KeycloakClientRepresentation
{
    public string? Id { get; set; }

    public string? ClientId { get; set; }

    public string? Name { get; set; }

    public bool? Enabled { get; set; }

    public string? Protocol { get; set; }

    public bool? PublicClient { get; set; }

    public bool? BearerOnly { get; set; }

    public string? ClientAuthenticatorType { get; set; }

    public bool? StandardFlowEnabled { get; set; }

    public bool? ImplicitFlowEnabled { get; set; }

    public bool? DirectAccessGrantsEnabled { get; set; }

    public bool? ServiceAccountsEnabled { get; set; }

    public bool? FrontchannelLogout { get; set; }

    public bool? FullScopeAllowed { get; set; }

    public Dictionary<string, string>? Attributes { get; set; }

    public List<string>? DefaultClientScopes { get; set; }

    public List<KeycloakProtocolMapperRepresentation>? ProtocolMappers { get; set; }
}

internal sealed class KeycloakProtocolMapperRepresentation
{
    public string? Name { get; set; }

    public string? Protocol { get; set; }

    public string? ProtocolMapper { get; set; }

    public bool? ConsentRequired { get; set; }

    public Dictionary<string, string>? Config { get; set; }
}

internal sealed class KeycloakSecretRepresentation
{
    public string? Type { get; set; }

    public string? Value { get; set; }
}

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(KeycloakClientRepresentation))]
[JsonSerializable(typeof(List<KeycloakClientRepresentation>))]
[JsonSerializable(typeof(KeycloakSecretRepresentation))]
internal sealed partial class KeycloakJsonContext : JsonSerializerContext;
