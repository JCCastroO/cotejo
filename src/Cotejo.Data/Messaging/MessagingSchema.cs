namespace Cotejo.Data.Messaging;

/// <summary>
/// The PostgreSQL schema of the messaging tables and of the EF Core migrations history
/// (ADR-0006 section 7, ADR-0008 sections 6 and 9).
/// </summary>
public static class MessagingSchema
{
    public const string Name = "messaging";
}
