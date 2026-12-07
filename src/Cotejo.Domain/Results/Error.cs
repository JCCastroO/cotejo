namespace Cotejo.Domain.Results;

/// <summary>
/// Describes why an operation failed.
/// </summary>
/// <param name="Code">Stable, machine-readable code, e.g. <c>contract.not_found</c>.</param>
/// <param name="Message">Human-readable description of the failure.</param>
/// <param name="Kind">Category of the failure; drives the HTTP status at the API edge.</param>
public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    /// <summary>Creates an error of kind <see cref="ErrorKind.Validation"/>.</summary>
    public static Error Validation(string code, string message) => new(code, message, ErrorKind.Validation);

    /// <summary>Creates an error of kind <see cref="ErrorKind.NotFound"/>.</summary>
    public static Error NotFound(string code, string message) => new(code, message, ErrorKind.NotFound);

    /// <summary>Creates an error of kind <see cref="ErrorKind.Conflict"/>.</summary>
    public static Error Conflict(string code, string message) => new(code, message, ErrorKind.Conflict);

    /// <summary>Creates an error of kind <see cref="ErrorKind.Unexpected"/>.</summary>
    public static Error Unexpected(string code, string message) => new(code, message, ErrorKind.Unexpected);

    /// <summary>Creates an error of kind <see cref="ErrorKind.Unavailable"/>.</summary>
    public static Error Unavailable(string code, string message) => new(code, message, ErrorKind.Unavailable);
}
