namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>Who is acting on a request (ADR-0012 section 1, ADR-0014 section 2).</summary>
public enum ActorKind
{
    /// <summary>A person of one tenant (<c>principal_type = user</c>).</summary>
    User = 1,

    /// <summary>A machine credential of one tenant (<c>principal_type = service</c>).</summary>
    Service = 2,

    /// <summary>A back-office system that acts for Cotejo itself and belongs to no tenant (<c>principal_type = platform</c>).</summary>
    Platform = 3,
}
