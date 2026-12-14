namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>The wire values of the <c>Action</c> and <c>Outcome</c> fields of the credential audit events (ADR-0013 section 7).</summary>
public static class ApiCredentialAuditValues
{
    /// <summary>A credential was created.</summary>
    public const string Create = "create";

    /// <summary>A credential's secret was rotated.</summary>
    public const string Rotate = "rotate";

    /// <summary>A credential was revoked.</summary>
    public const string Revoke = "revoke";

    /// <summary>The identity provider completed the operation.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>The operation failed.</summary>
    public const string Failed = "failed";
}

/// <summary>An operation whose <c>requested</c> event is committed; passed back to complete it.</summary>
/// <param name="OperationId">Links the requested and completed events.</param>
/// <param name="Action">One of <see cref="ApiCredentialAuditValues"/> create, rotate or revoke.</param>
/// <param name="ClientId">The credential's client id.</param>
public sealed record ApiCredentialOperation(Guid OperationId, string Action, string ClientId);
