using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cotejo.Identity.Tenancy;

/// <summary>
/// The part of the Keycloak user representation the onboarding adapter reads and writes. Internal: no Keycloak DTO
/// crosses the <c>ITenantAdminProvisioner</c> port (ADR-0014 section 6). Unknown members are ignored on read.
/// </summary>
internal sealed class KeycloakUserRepresentation
{
    public string? Id { get; set; }

    public string? Username { get; set; }

    public string? Email { get; set; }

    public string? FirstName { get; set; }

    public string? LastName { get; set; }

    public bool? Enabled { get; set; }

    public bool? EmailVerified { get; set; }

    public List<string>? RequiredActions { get; set; }

    public Dictionary<string, List<string>>? Attributes { get; set; }
}

internal sealed class KeycloakRoleRepresentation
{
    public string? Id { get; set; }

    public string? Name { get; set; }
}

/// <summary>The <c>GET users/{id}/role-mappings</c> response.</summary>
internal sealed class KeycloakRoleMappingsRepresentation
{
    public Dictionary<string, KeycloakClientRoleMappingsRepresentation>? ClientMappings { get; set; }
}

internal sealed class KeycloakClientRoleMappingsRepresentation
{
    public string? Id { get; set; }

    public string? Client { get; set; }

    public List<KeycloakRoleRepresentation>? Mappings { get; set; }
}

/// <summary>One entry of the admin console's <c>ui-ext/available-roles/users/{id}</c> response.</summary>
internal sealed class KeycloakAvailableRoleRepresentation
{
    public string? Id { get; set; }

    public string? Role { get; set; }

    public string? Client { get; set; }

    /// <summary>The Keycloak id (UUID) of the client that owns the role.</summary>
    public string? ClientId { get; set; }
}

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(KeycloakUserRepresentation))]
[JsonSerializable(typeof(List<KeycloakUserRepresentation>))]
[JsonSerializable(typeof(KeycloakRoleMappingsRepresentation))]
[JsonSerializable(typeof(List<KeycloakAvailableRoleRepresentation>))]
[JsonSerializable(typeof(List<KeycloakRoleRepresentation>))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class KeycloakUserJsonContext : JsonSerializerContext;
