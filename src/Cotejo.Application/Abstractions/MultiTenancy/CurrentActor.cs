namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// Scoped holder behind <see cref="ICurrentActor"/> and <see cref="ICurrentActorSetter"/>. Set once, no clear, no
/// change. <see cref="ToString"/> and exception messages never carry the subject.
/// </summary>
internal sealed class CurrentActor : ICurrentActor, ICurrentActorSetter
{
    private bool _isSet;
    private ActorKind _kind;
    private string _subject = string.Empty;
    private string? _clientId;

    public ActorKind Kind => Ensure(_kind);

    public string Subject => Ensure(_subject);

    public string? ClientId => Ensure(_clientId);

    public void Set(ActorKind kind, string subject, string? clientId)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "The actor kind is not defined.");
        }

        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("The actor subject cannot be empty.", nameof(subject));
        }

        if (_isSet)
        {
            throw new InvalidOperationException("The actor of this scope was already set.");
        }

        _kind = kind;
        _subject = subject;
        _clientId = string.IsNullOrWhiteSpace(clientId) ? null : clientId;
        _isSet = true;
    }

    public override string ToString() => nameof(CurrentActor);

    private T Ensure<T>(T value) =>
        _isSet ? value : throw new InvalidOperationException("No actor was resolved for this scope.");
}
