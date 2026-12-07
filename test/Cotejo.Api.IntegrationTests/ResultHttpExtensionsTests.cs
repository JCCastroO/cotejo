using System.Diagnostics;
using System.Text.Json;
using Cotejo.Api.Http;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Unit tests of the Result to HTTP mapper (ADR-0002, ADR-0010 section 9). They use a
/// <see cref="DefaultHttpContext"/> and need no container.
/// </summary>
public sealed class ResultHttpExtensionsTests
{
    private const string Code = "contract.some_code";
    private const string Message = "planted-error-message-9c1d";

    public static TheoryData<ErrorKind, int> KindsAndStatuses => new()
    {
        { ErrorKind.Validation, 400 },
        { ErrorKind.NotFound, 404 },
        { ErrorKind.Conflict, 409 },
        { ErrorKind.Unexpected, 500 },
        { ErrorKind.Unavailable, 503 },
    };

    [Theory]
    [MemberData(nameof(KindsAndStatuses))]
    public async Task Failed_result_maps_each_kind_to_its_status_with_code_and_no_trace_id(ErrorKind kind, int status)
    {
        var (context, _) = CreateContext();

        await new Error(Code, Message, kind).AsFailure().ToHttpResult().ExecuteAsync(context);

        var body = await ReadBodyAsync(context);
        context.Response.StatusCode.Should().Be(status);
        context.Response.ContentType.Should().StartWith("application/problem+json");
        body.GetProperty("status").GetInt32().Should().Be(status);
        body.GetProperty("code").GetString().Should().Be(Code);
        body.TryGetProperty("traceId", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    public async Task Expected_failures_put_the_error_message_in_detail(ErrorKind kind)
    {
        var (context, logs) = CreateContext();

        await new Error(Code, Message, kind).AsFailure().ToHttpResult().ExecuteAsync(context);

        (await ReadBodyAsync(context)).GetProperty("detail").GetString().Should().Be(Message);
        logs.GetSnapshot().Where(r => r.Level > LogLevel.Information).Should().BeEmpty();
    }

    [Fact]
    public async Task Unexpected_failure_has_a_generic_detail_and_never_leaks_the_message()
    {
        var (context, _) = CreateContext();

        await Error.Unexpected(Code, Message).AsFailure().ToHttpResult().ExecuteAsync(context);

        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        text.Should().NotContain(Message);
        JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString().Should().Be(ErrorHttpResult.UnexpectedDetail);
    }

    [Fact]
    public async Task Validation_failure_is_a_validation_problem_with_an_empty_errors_object()
    {
        var (context, _) = CreateContext();

        await Error.Validation(Code, Message).AsFailure().ToHttpResult().ExecuteAsync(context);

        var errors = (await ReadBodyAsync(context)).GetProperty("errors");
        errors.ValueKind.Should().Be(JsonValueKind.Object);
        errors.EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task Other_kinds_have_no_errors_property()
    {
        var (context, _) = CreateContext();

        await Error.NotFound(Code, Message).AsFailure().ToHttpResult().ExecuteAsync(context);

        (await ReadBodyAsync(context)).TryGetProperty("errors", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Unexpected_failure_is_logged_at_Error_exactly_once_with_code_message_and_trace_id()
    {
        var (context, logs) = CreateContext();
        using var activity = new Activity("test-request").Start();

        await Error.Unexpected(Code, Message).AsFailure().ToHttpResult().ExecuteAsync(context);

        var record = logs.GetSnapshot().Should().ContainSingle(r => r.Level >= LogLevel.Error).Subject;
        record.Level.Should().Be(LogLevel.Error);
        record.Id.Id.Should().Be(ApiLogEvents.UnexpectedResult);
        record.Message.Should().Contain(Code).And.Contain(Message).And.Contain(activity.TraceId.ToHexString());
        var state = record.StructuredState!.ToDictionary(p => p.Key, p => p.Value);
        state["ErrorCode"].Should().Be(Code);
        state["ErrorMessage"].Should().Be(Message);
        state["TraceId"].Should().Be(activity.TraceId.ToHexString());
    }

    [Fact]
    public async Task Successful_generic_result_maps_to_200_with_the_value()
    {
        var (context, _) = CreateContext();

        await Result<Dto>.Success(new Dto("abc")).ToHttpResult().ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(200);
        (await ReadBodyAsync(context)).GetProperty("name").GetString().Should().Be("abc");
    }

    [Fact]
    public async Task Successful_non_generic_result_maps_to_204_without_body()
    {
        var (context, _) = CreateContext();

        await Result.Success().ToHttpResult().ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(204);
        context.Response.Body.Length.Should().Be(0);
    }

    [Fact]
    public async Task Successful_result_with_a_location_maps_to_201_with_value_and_location_header()
    {
        var (context, _) = CreateContext();

        await Result<Dto>.Success(new Dto("abc")).ToHttpResult(v => $"/api/v1/things/{v.Name}").ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(201);
        context.Response.Headers.Location.ToString().Should().Be("/api/v1/things/abc");
        (await ReadBodyAsync(context)).GetProperty("name").GetString().Should().Be("abc");
    }

    [Fact]
    public async Task Failed_result_with_a_location_maps_to_a_problem_instead_of_201()
    {
        var (context, _) = CreateContext();

        await Result<Dto>.Failure(Error.Conflict(Code, Message)).ToHttpResult(v => "/x").ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(409);
    }

    private static (DefaultHttpContext Context, FakeLogCollector Logs) CreateContext()
    {
        var logs = FakeLogCollector.Create(new FakeLogCollectorOptions());
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(new FakeLoggerProvider(logs)));
        services.AddCotejoProblemDetails();
        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
        };
        context.Request.Path = "/api/v1/things";
        context.Response.Body = new MemoryStream();
        return (context, logs);
    }

    private static async Task<JsonElement> ReadBodyAsync(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body);
        return document.RootElement.Clone();
    }

    private sealed record Dto(string Name);
}

internal static class ErrorTestExtensions
{
    public static Result AsFailure(this Error error) => Result.Failure(error);
}
