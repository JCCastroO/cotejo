namespace Cotejo.Api.Http;

/// <summary>
/// Event ids of <c>Cotejo.Api</c> log messages, kept in one place so duplicates are visible in review
/// (ADR-0010 section 3: range 1000-1999).
/// </summary>
internal static class ApiLogEvents
{
    public const int UnhandledException = 1000;

    public const int UnexpectedResult = 1001;
}
