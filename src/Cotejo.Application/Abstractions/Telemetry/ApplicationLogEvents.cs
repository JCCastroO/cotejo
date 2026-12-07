namespace Cotejo.Application.Abstractions.Telemetry;

/// <summary>
/// Event ids of <c>Cotejo.Application</c> log messages (ADR-0010 section 3, range 2000-2999;
/// 2000-2099 are the shared kernel behaviours). Kept in one place so duplicates are visible in review.
/// </summary>
public static class ApplicationLogEvents
{
    /// <summary>A mediator request started.</summary>
    public const int RequestStarted = 2000;

    /// <summary>A mediator request completed with a success.</summary>
    public const int RequestSucceeded = 2001;

    /// <summary>A mediator request completed with a failed <c>Result</c>.</summary>
    public const int RequestFailed = 2002;

    /// <summary>A mediator request completed with an exception.</summary>
    public const int RequestThrew = 2003;

    /// <summary>A mediator request was cancelled by its caller (cancelled token, <c>OperationCanceledException</c>).</summary>
    public const int RequestCancelled = 2004;

    /// <summary>Tenancy (2100-2199): the audit completion of an API credential operation could not be committed.</summary>
    public const int ApiCredentialCompletionNotRecorded = 2100;
}
