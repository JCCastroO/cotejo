using Cotejo.Domain.Results;

namespace Cotejo.Api.Http;

/// <summary>
/// The only place that translates a <see cref="Result"/> or <see cref="Error"/> to HTTP (ADR-0002,
/// ADR-0010 section 9). Endpoints return <c>result.ToHttpResult()</c> and never build ProblemDetails by hand.
/// </summary>
public static class ResultHttpExtensions
{
    /// <summary>Maps a <see cref="Result"/> to 204 No Content, or to a ProblemDetails on failure.</summary>
    public static IResult ToHttpResult(this Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsSuccess ? TypedResults.NoContent() : new ErrorHttpResult(result.Error);
    }

    /// <summary>Maps a <see cref="Result{T}"/> to 200 OK with the value, or to a ProblemDetails on failure.</summary>
    public static IResult ToHttpResult<T>(this Result<T> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : new ErrorHttpResult(result.Error);
    }

    /// <summary>
    /// Maps a <see cref="Result{T}"/> to 201 Created with the value and a <c>Location</c> header, or to a
    /// ProblemDetails on failure.
    /// </summary>
    /// <param name="result">The result to map.</param>
    /// <param name="location">Builds the <c>Location</c> URI from the created value.</param>
    public static IResult ToHttpResult<T>(this Result<T> result, Func<T, string> location)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(location);
        return result.IsSuccess
            ? TypedResults.Created(location(result.Value), result.Value)
            : new ErrorHttpResult(result.Error);
    }

    /// <summary>
    /// Maps a <see cref="Result{T}"/> to 201 Created with a body that carries a secret shown once, with
    /// <c>Cache-Control: no-store</c> and <c>Pragma: no-cache</c>, or to a ProblemDetails on failure.
    /// </summary>
    /// <param name="result">The result to map.</param>
    /// <param name="body">Builds the response body from the created value.</param>
    public static IResult ToSecretHttpResult<T, TBody>(this Result<T> result, Func<T, TBody> body)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(body);
        return result.IsSuccess
            ? new SecretCreatedHttpResult<TBody>(body(result.Value))
            : new ErrorHttpResult(result.Error);
    }

    /// <summary>
    /// Maps a <see cref="Result{T}"/> to 200 OK with a body that carries a secret shown once, with
    /// <c>Cache-Control: no-store</c> and <c>Pragma: no-cache</c>, or to a ProblemDetails on failure.
    /// </summary>
    /// <param name="result">The result to map.</param>
    /// <param name="body">Builds the response body from the value.</param>
    public static IResult ToSecretOkHttpResult<T, TBody>(this Result<T> result, Func<T, TBody> body)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(body);
        return result.IsSuccess
            ? new SecretCreatedHttpResult<TBody>(body(result.Value), StatusCodes.Status200OK)
            : new ErrorHttpResult(result.Error);
    }
}
