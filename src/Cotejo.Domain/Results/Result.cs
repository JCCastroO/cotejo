namespace Cotejo.Domain.Results;

/// <summary>
/// Outcome of an operation that returns no value: either a success or a failure carrying an
/// <see cref="Results.Error"/>. Used instead of exceptions for expected failures (ADR-0002).
/// </summary>
public class Result
{
    private readonly Error? _error;

    /// <summary>Creates a success (<paramref name="error"/> is <see langword="null"/>) or a failure.</summary>
    protected Result(Error? error)
    {
        _error = error;
    }

    /// <summary><see langword="true"/> when the operation succeeded.</summary>
    public bool IsSuccess => _error is null;

    /// <summary><see langword="true"/> when the operation failed; <see cref="Error"/> is then available.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>
    /// The error that caused the failure. Never <see langword="null"/> on a failure.
    /// </summary>
    /// <exception cref="InvalidOperationException">The result is a success. Check <see cref="IsFailure"/> first.</exception>
    public Error Error => _error
        ?? throw new InvalidOperationException("A successful result has no error. Check IsFailure before reading Error.");

    /// <summary>Creates a successful result.</summary>
    public static Result Success() => new(null);

    /// <summary>Creates a failed result.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is <see langword="null"/>.</exception>
    public static Result Failure(Error error) => new(GuardError(error));

    /// <summary>Converts an <see cref="Results.Error"/> into a failed result.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is <see langword="null"/>.</exception>
    public static implicit operator Result(Error error) => Failure(error);

    /// <summary>Ensures a failure is never created without an error.</summary>
    protected static Error GuardError(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error;
    }
}
