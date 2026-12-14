using System.Diagnostics;
using System.Diagnostics.Metrics;
using Cotejo.Application.Abstractions.Behaviors;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Ledger.BehaviorFixtures;
using Cotejo.Domain.Results;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Abstractions.Behaviors;

public sealed class LoggingTracingBehaviorTests : IDisposable
{
    private const string PlantedRequestValue = "planted-cpf-123.456.789-00";
    private const string PlantedResponseValue = "98765.43";
    private const string PlantedErrorMessage = "planted-error-message-token";
    private const string PlantedExceptionMessage = "planted-exception-message-token";

    private readonly List<Activity> _activities = [];
    private readonly ActivityListener _listener;
    private readonly FakeLogger<LoggingTracingBehavior<SampleCommand, Result>> _commandLogger = new();
    private readonly ServiceProvider _metricsProvider = new ServiceCollection().AddTestMetrics().BuildServiceProvider();
    private readonly ApplicationMetrics _metrics;
    private readonly MetricCollector<double> _durations;

    public LoggingTracingBehaviorTests()
    {
        // Filtered to this test's own activities: the shared source is also used by tests in other classes.
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == nameof(SampleCommand))
                {
                    lock (_activities)
                    {
                        _activities.Add(activity);
                    }
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);

        var factory = _metricsProvider.GetRequiredService<IMeterFactory>();
        _metrics = new ApplicationMetrics(factory);
        _durations = new MetricCollector<double>(factory, ApplicationTelemetry.MeterName, ApplicationTelemetry.RequestDurationInstrumentName);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _metricsProvider.Dispose();
    }

    private static readonly SampleCommand Command = new(PlantedRequestValue);

    private Task<Result> RunAsync(Func<Result> handler) => RunAsync(() => ValueTask.FromResult(handler()));

    private async Task<Result> RunAsync(Func<ValueTask<Result>> handler)
    {
        var behavior = new LoggingTracingBehavior<SampleCommand, Result>(_commandLogger, _metrics);
        return await behavior.Handle(Command, (_, _) => handler(), CancellationToken.None);
    }

    private Activity SingleActivity()
    {
        lock (_activities)
        {
            return _activities.Should().ContainSingle().Subject;
        }
    }

    [Fact]
    public async Task Success_StartsInternalActivityNamedAfterRequest_WithUnsetStatusAndSuccessTags()
    {
        await RunAsync(Result.Success);

        var activity = SingleActivity();
        activity.OperationName.Should().Be("SampleCommand");
        activity.Kind.Should().Be(ActivityKind.Internal);
        activity.Status.Should().Be(ActivityStatusCode.Unset);
        activity.GetTagItem("cotejo.request.name").Should().Be("SampleCommand");
        activity.GetTagItem("cotejo.module").Should().Be("ledger");
        activity.GetTagItem("cotejo.request.outcome").Should().Be("success");
        activity.GetTagItem("cotejo.error.code").Should().BeNull();
    }

    [Fact]
    public async Task Success_NestsUnderTheCurrentActivity()
    {
        using var parentSource = new ActivitySource("Cotejo.Tests.Parent");
        using var parentListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Cotejo.Tests.Parent",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(parentListener);
        using var parent = parentSource.StartActivity("http");

        await RunAsync(Result.Success);

        SingleActivity().ParentId.Should().Be(parent!.Id);
    }

    [Fact]
    public async Task Success_LogsDebugStartAndInformationCompletion_WithStandardProperties()
    {
        await RunAsync(Result.Success);

        var records = _commandLogger.Collector.GetSnapshot();
        records.Should().HaveCount(2);
        records[0].Level.Should().Be(LogLevel.Debug);
        records[0].Id.Id.Should().Be(ApplicationLogEvents.RequestStarted);
        records[1].Level.Should().Be(LogLevel.Information);
        records[1].Id.Id.Should().Be(ApplicationLogEvents.RequestSucceeded);
        State(records[1], "RequestName").Should().Be("SampleCommand");
        State(records[1], "Module").Should().Be("ledger");
        State(records[1], "Outcome").Should().Be("success");
        State(records[1], "ElapsedMilliseconds").Should().NotBeNull();
        State(records[1], "ErrorCode").Should().BeNull();
    }

    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    public async Task ExpectedFailure_KeepsStatusUnset_AndTagsOutcomeCodeAndKind(ErrorKind kind)
    {
        await RunAsync(() => Result.Failure(new Error("sample.failed", PlantedErrorMessage, kind)));

        var activity = SingleActivity();
        activity.Status.Should().Be(ActivityStatusCode.Unset);
        activity.GetTagItem("cotejo.request.outcome").Should().Be("failure");
        activity.GetTagItem("cotejo.error.code").Should().Be("sample.failed");
        activity.GetTagItem("cotejo.error.kind").Should().Be(kind.ToString());
        activity.GetTagItem("error.type").Should().Be("sample.failed");

        var completion = _commandLogger.Collector.GetSnapshot()[^1];
        completion.Level.Should().Be(LogLevel.Information);
        completion.Id.Id.Should().Be(ApplicationLogEvents.RequestFailed);
        State(completion, "Outcome").Should().Be("failure");
        State(completion, "ErrorCode").Should().Be("sample.failed");
        State(completion, "ErrorKind").Should().Be(kind.ToString());
    }

    [Fact]
    public async Task UnexpectedFailure_SetsStatusError_ButLogsNoErrorRecord()
    {
        await RunAsync(() => Result.Failure(Error.Unexpected("sample.boom", PlantedErrorMessage)));

        var activity = SingleActivity();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("cotejo.request.outcome").Should().Be("failure");
        activity.GetTagItem("cotejo.error.kind").Should().Be("Unexpected");
        _commandLogger.Collector.GetSnapshot().Should().NotContain(r => r.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Exception_SetsErrorStatus_RecordsException_Rethrows_AndNeverLogsError()
    {
        var thrown = new InvalidOperationException(PlantedExceptionMessage);

        var act = () => RunAsync(() => ValueTask.FromException<Result>(thrown));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
        var activity = SingleActivity();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("error.type").Should().Be(typeof(InvalidOperationException).FullName);
        activity.GetTagItem("cotejo.request.outcome").Should().Be("exception");
        activity.Events.Should().ContainSingle(e => e.Name == "exception");

        var records = _commandLogger.Collector.GetSnapshot();
        records.Should().NotContain(r => r.Level >= LogLevel.Warning);
        var completion = records[^1];
        completion.Level.Should().Be(LogLevel.Information);
        completion.Id.Id.Should().Be(ApplicationLogEvents.RequestThrew);
        completion.Exception.Should().BeNull();
        State(completion, "Outcome").Should().Be("exception");
    }

    [Fact]
    public async Task Cancelled_WithCancelledToken_KeepsStatusUnset_LogsDebug_AndRethrows()
    {
        using var cts = new CancellationTokenSource();
        var behavior = new LoggingTracingBehavior<SampleCommand, Result>(_commandLogger, _metrics);
        var thrown = new OperationCanceledException(cts.Token);

        var act = async () => await behavior.Handle(
            Command,
            (_, _) =>
            {
                cts.Cancel();
                return ValueTask.FromException<Result>(thrown);
            },
            cts.Token);

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(thrown);
        var activity = SingleActivity();
        activity.Status.Should().Be(ActivityStatusCode.Unset);
        activity.GetTagItem("cotejo.request.outcome").Should().Be("cancelled");
        activity.Events.Should().NotContain(e => e.Name == "exception");

        var records = _commandLogger.Collector.GetSnapshot();
        records.Should().NotContain(r => r.Level > LogLevel.Debug);
        var completion = records[^1];
        completion.Level.Should().Be(LogLevel.Debug);
        completion.Id.Id.Should().Be(ApplicationLogEvents.RequestCancelled);
        completion.Exception.Should().BeNull();
        State(completion, "Outcome").Should().Be("cancelled");
    }

    [Fact]
    public async Task Cancelled_WithoutCancelledToken_KeepsExceptionHandling()
    {
        var act = () => RunAsync(() => ValueTask.FromException<Result>(new OperationCanceledException("timeout")));

        await act.Should().ThrowAsync<OperationCanceledException>();
        var activity = SingleActivity();
        activity.Status.Should().Be(ActivityStatusCode.Error);
        activity.GetTagItem("cotejo.request.outcome").Should().Be("exception");
        var completion = _commandLogger.Collector.GetSnapshot()[^1];
        completion.Level.Should().Be(LogLevel.Information);
        completion.Id.Id.Should().Be(ApplicationLogEvents.RequestThrew);
        State(completion, "Outcome").Should().Be("exception");
    }

    [Fact]
    public async Task HandlerRunsInsideScopeWithRequestNameAndModule()
    {
        string? scopeText = null;
        await RunAsync(() =>
        {
            _commandLogger.LogInformation("inside handler");
            return Result.Success();
        });

        var inside = _commandLogger.Collector.GetSnapshot().Single(r => r.Message == "inside handler");
        scopeText = string.Join(' ', inside.Scopes.Select(s => s?.ToString()));
        scopeText.Should().Contain("RequestName=SampleCommand").And.Contain("Module=ledger");
    }

    [Fact]
    public async Task PlantedSensitiveValues_AreAbsentFromLogsScopesAndTags()
    {
        await RunAsync(() => Result.Failure(Error.Conflict("sample.conflict", PlantedErrorMessage)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunAsync(() => ValueTask.FromException<Result>(new InvalidOperationException("boom"))));

        var logText = string.Join('\n', _commandLogger.Collector.GetSnapshot().Select(r =>
            r.Message + " " + string.Join(' ', r.StructuredState!.Select(p => $"{p.Key}={p.Value}"))
            + " " + string.Join(' ', r.Scopes.Select(s => s?.ToString()))));
        string tagText;
        lock (_activities)
        {
            tagText = string.Join('\n', _activities.SelectMany(a => a.TagObjects).Select(t => $"{t.Key}={t.Value}"));
        }

        foreach (var planted in new[] { PlantedRequestValue, PlantedResponseValue, PlantedErrorMessage })
        {
            logText.Should().NotContain(planted);
            tagText.Should().NotContain(planted);
        }
    }

    [Fact]
    public async Task Query_ReturningResultOfT_IsLoggedAndTraced()
    {
        var logger = new FakeLogger<LoggingTracingBehavior<SampleQuery, Result<SampleDto>>>();
        var behavior = new LoggingTracingBehavior<SampleQuery, Result<SampleDto>>(logger, _metrics);

        var response = await behavior.Handle(
            new SampleQuery(PlantedRequestValue),
            (_, _) => ValueTask.FromResult(Result<SampleDto>.Success(new SampleDto(PlantedResponseValue))),
            CancellationToken.None);

        response.IsSuccess.Should().BeTrue();
        var completion = logger.Collector.GetSnapshot()[^1];
        State(completion, "Outcome").Should().Be("success");
        State(completion, "RequestName").Should().Be("SampleQuery");
        completion.Message.Should().NotContain(PlantedResponseValue);
    }

    [Fact]
    public async Task Query_ReturningFailedResultOfT_IsDetectedAsFailure()
    {
        var logger = new FakeLogger<LoggingTracingBehavior<SampleQuery, Result<SampleDto>>>();
        var behavior = new LoggingTracingBehavior<SampleQuery, Result<SampleDto>>(logger, _metrics);

        await behavior.Handle(
            new SampleQuery("x"),
            (_, _) => ValueTask.FromResult(Result<SampleDto>.Failure(Error.NotFound("sample.missing", "m"))),
            CancellationToken.None);

        var completion = logger.Collector.GetSnapshot()[^1];
        State(completion, "Outcome").Should().Be("failure");
        State(completion, "ErrorKind").Should().Be("NotFound");
    }

    [Fact]
    public async Task RealMediator_RunsFirstConfiguredBehaviorOutermost()
    {
        var order = new List<string>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddSingleton<ApplicationMetrics>();
        services.AddSingleton(order);
        // The test assembly generates registrations for the Application handlers too, and the Tenancy ones are resolved
        // with the mediator: give them their dependencies.
        services.AddTenancy().AddTestInfrastructurePorts();
        services.AddScoped(_ => Substitute.For<ITenantContext>());
        services.AddScoped(_ => Substitute.For<ICurrentActor>());
        // Mediator resolves IPipelineBehavior<,> from DI and wraps the handler from the last entry to the first,
        // so the first registered behaviour is outermost. Static call: the Application assembly has an identically
        // named generated extension, so the extension-method form is ambiguous; the type declared here wins (CS0436).
#pragma warning disable CS0436
        MediatorDependencyInjectionExtensions.AddMediator(services, null);
#pragma warning restore CS0436
        services.AddSingleton(typeof(IPipelineBehavior<,>), typeof(LoggingTracingBehavior<,>));
        services.AddSingleton(typeof(IPipelineBehavior<,>), typeof(ProbeBehavior<,>));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await sender.Send(new SampleQuery("x"));

        // The probe is the second behaviour: it runs inside the logging behaviour's activity.
        order.Should().Equal("probe-before:SampleQuery", "probe-after:SampleQuery");
        ProbeBehavior<SampleQuery, Result<SampleDto>>.ObservedParentActivityName.Should().Be("SampleQuery");
    }

    private static object? State(Microsoft.Extensions.Logging.Testing.FakeLogRecord record, string key) =>
        record.StructuredState?.FirstOrDefault(p => p.Key == key).Value;
}

public sealed class ProbeBehavior<TMessage, TResponse> : IPipelineBehavior<TMessage, TResponse>
    where TMessage : IMessage
{
    private readonly List<string> _order;

    public ProbeBehavior(List<string> order) => _order = order;

    public static string? ObservedParentActivityName { get; private set; }

    public async ValueTask<TResponse> Handle(
        TMessage message, MessageHandlerDelegate<TMessage, TResponse> next, CancellationToken cancellationToken)
    {
        ObservedParentActivityName = Activity.Current?.OperationName;
        _order.Add($"probe-before:{typeof(TMessage).Name}");
        var response = await next(message, cancellationToken);
        _order.Add($"probe-after:{typeof(TMessage).Name}");
        return response;
    }
}
