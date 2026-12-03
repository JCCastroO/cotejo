namespace Cotejo.Domain.Results;

/// <summary>
/// Category of an expected failure. Each kind maps 1:1 to an HTTP status at the API edge
/// (see ADR-0002): <see cref="Validation"/> 400, <see cref="NotFound"/> 404,
/// <see cref="Conflict"/> 409, <see cref="Unexpected"/> 500.
/// </summary>
public enum ErrorKind
{
    Validation,
    NotFound,
    Conflict,
    Unexpected,
}
