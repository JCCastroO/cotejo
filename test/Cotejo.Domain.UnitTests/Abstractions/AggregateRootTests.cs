using Cotejo.Domain.Abstractions;

namespace Cotejo.Domain.UnitTests.Abstractions;

public class AggregateRootTests
{
    private sealed record SomethingHappened(int Number) : IDomainEvent;

    /// <summary>Test-local aggregate exposing the protected members of the base.</summary>
    private sealed class TestAggregate(Guid id) : AggregateRoot(id)
    {
        public void Do(IDomainEvent domainEvent) => Raise(domainEvent);
    }

    private static readonly Guid SomeId = EntityId.New();

    [Fact]
    public void Constructor_KeepsTheId_AndStartsWithNoEvents()
    {
        var aggregate = new TestAggregate(SomeId);

        aggregate.Id.Should().Be(SomeId);
        aggregate.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Constructor_WithEmptyId_Throws()
    {
        var act = () => new TestAggregate(Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("id");
    }

    [Fact]
    public void Raise_AddsTheEvent_InRaiseOrder()
    {
        var aggregate = new TestAggregate(SomeId);
        var first = new SomethingHappened(1);
        var second = new SomethingHappened(2);

        aggregate.Do(first);
        aggregate.Do(second);

        aggregate.DomainEvents.Should().Equal(first, second);
    }

    [Fact]
    public void Raise_WithNullEvent_Throws()
    {
        var aggregate = new TestAggregate(SomeId);

        var act = () => aggregate.Do(null!);

        act.Should().Throw<ArgumentNullException>();
        aggregate.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void ClearDomainEvents_EmptiesTheList()
    {
        var aggregate = new TestAggregate(SomeId);
        aggregate.Do(new SomethingHappened(1));
        aggregate.Do(new SomethingHappened(2));

        aggregate.ClearDomainEvents();

        aggregate.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void DomainEvents_CannotBeCastToAMutableList()
    {
        var aggregate = new TestAggregate(SomeId);
        aggregate.Do(new SomethingHappened(1));

        aggregate.DomainEvents.Should().NotBeAssignableTo<List<IDomainEvent>>();
        aggregate.DomainEvents.Should().NotBeAssignableTo<IDomainEvent[]>();
    }

    [Fact]
    public void DomainEvents_MutatedThroughCollectionInterfaces_Throws_AndLeavesTheAggregateUnchanged()
    {
        var aggregate = new TestAggregate(SomeId);
        var raised = new SomethingHappened(1);
        aggregate.Do(raised);
        var events = aggregate.DomainEvents;

        var asList = (IList<IDomainEvent>)events;
        var asCollection = (ICollection<IDomainEvent>)events;

        asCollection.IsReadOnly.Should().BeTrue();
        ((Action)(() => asList.Add(new SomethingHappened(2)))).Should().Throw<NotSupportedException>();
        ((Action)(() => asList[0] = new SomethingHappened(3))).Should().Throw<NotSupportedException>();
        ((Action)(() => asList.RemoveAt(0))).Should().Throw<NotSupportedException>();
        ((Action)(() => asCollection.Clear())).Should().Throw<NotSupportedException>();
        ((Action)(() => ((System.Collections.IList)events).Add(new SomethingHappened(4))))
            .Should().Throw<NotSupportedException>();

        aggregate.DomainEvents.Should().Equal(raised);
    }
}
