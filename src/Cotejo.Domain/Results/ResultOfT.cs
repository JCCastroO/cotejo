namespace Cotejo.Domain.Results;

/// <summary>
/// Outcome of an operation that returns a value of type <typeparamref name="T"/> on success,
/// or an <see cref="Results.Error"/> on failure (ADR-0002).
/// </summary>
/// <typeparam name="T">Type of the value carried by a successful result.</typeparam>
public sealed class Result<T> : Result
{
    private readonly T _value;

    private Result(T value, Error? error)
        : base(error)
    {
        _value = value;
    }

    /// <summary>
    /// The value produced by the operation. Valid only on a success.
    /// </summary>
    /// <remarks>
    /// Reading <see cref="Value"/> on a failure is a programming error, so it throws instead of
    /// returning a default value. Check <see cref="Result.IsSuccess"/> first.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess
        ? _value
        : throw new InvalidOperationException("A failed result has no value. Check IsSuccess before reading Value.");

    /// <summary>Creates a successful result carrying <paramref name="value"/>.</summary>
    public static Result<T> Success(T value) => new(value, null);

    /// <summary>Creates a failed result.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is <see langword="null"/>.</exception>
    public static new Result<T> Failure(Error error) => new(default!, GuardError(error));

    /// <summary>Converts a value into a successful result.</summary>
    public static implicit operator Result<T>(T value) => Success(value);

    /// <summary>Converts an <see cref="Results.Error"/> into a failed result.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> is <see langword="null"/>.</exception>
    public static implicit operator Result<T>(Error error) => Failure(error);
}
