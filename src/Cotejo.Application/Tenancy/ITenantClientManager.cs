namespace Cotejo.Application.Tenancy;

/// <summary>
/// Port to the identity provider that manages the confidential clients (API credentials) of tenants
/// (ADR-0013 section 2). Implemented by <c>Cotejo.Identity</c>. The create, list, rotate and revoke
/// operations are added by their own tasks; no identity-provider type may cross this port.
/// </summary>
public interface ITenantClientManager;
