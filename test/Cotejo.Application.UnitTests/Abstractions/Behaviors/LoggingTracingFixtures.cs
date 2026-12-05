using Cotejo.Domain.Results;
using Mediator;

// Namespace under Cotejo.Application.Ledger so the behaviour derives the module "ledger" (ADR-0006).
namespace Cotejo.Application.Ledger.BehaviorFixtures;

public sealed record SampleCommand(string Secret) : IRequest<Result>;

public sealed record SampleQuery(string Secret) : IRequest<Result<SampleDto>>;

public sealed record SampleDto(string Amount);

public sealed class SampleCommandHandler : IRequestHandler<SampleCommand, Result>
{
    public static Func<SampleCommand, Result> Behavior { get; set; } = _ => Result.Success();

    public ValueTask<Result> Handle(SampleCommand request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Behavior(request));
}

public sealed class SampleQueryHandler : IRequestHandler<SampleQuery, Result<SampleDto>>
{
    public ValueTask<Result<SampleDto>> Handle(SampleQuery request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Result<SampleDto>.Success(new SampleDto("98765.43")));
}
