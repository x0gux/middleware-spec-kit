using SpecGen.Runtime.Conformance;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class MiddlewareRuntimeTests
{
    private static (MiddlewareRuntime Runtime, InMemoryTransport Transport) Build(
        ICallbackHandler? callbackHandler = null,
        RuntimeOptions? options = null)
    {
        var transport = new InMemoryTransport();
        var builder = new RuntimeBuilder(TestHarness.TutorialSpec())
            .UseTransport(transport)
            .UseOptions(options ?? TestHarness.CreateOptions());

        if (callbackHandler is not null) builder.UseCallbackHandler(callbackHandler);
        return (builder.Build(), transport);
    }

    [Fact]
    public async Task Start_InvalidSpec_Throws_AndMarksFaulted()
    {
        var spec = TestHarness.TutorialSpec();
        spec.Meta.VendorName = "";
        var runtime = new RuntimeBuilder(spec).UseTransport(new InMemoryTransport()).Build();

        var error = await Assert.ThrowsAsync<SpecValidationException>(() => runtime.StartAsync());

        Assert.Equal(RuntimeState.Faulted, runtime.Health.State);
        Assert.Contains(error.Errors, e => e.Contains("meta.vendorName"));
    }

    [Fact]
    public async Task Start_RequireSpecVerified_RejectsUnverifiedSpec()
    {
        var options = TestHarness.CreateOptions() with { RequireSpecVerified = true };
        var (runtime, _) = Build(options: options);

        var error = await Assert.ThrowsAsync<SpecValidationException>(() => runtime.StartAsync());

        Assert.Contains(error.Errors, e => e.Contains("specDocVerified=false"));
    }

    [Fact]
    public void Build_WithoutTransport_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new RuntimeBuilder(TestHarness.TutorialSpec()).Build());
    }

    [Fact]
    public async Task Start_ConnectsTransport_AndSetsHealthy()
    {
        var (runtime, transport) = Build();

        await runtime.StartAsync();

        Assert.True(transport.IsConnected);
        Assert.Equal(1, transport.ConnectCount);
        Assert.True(runtime.Health.IsHealthy);
        Assert.Equal(RuntimeState.Running, runtime.Health.State);
    }

    [Fact]
    public async Task CallbackHandler_Response_IsUsed()
    {
        var (runtime, _) = Build(new DelegateCallbackHandler((_, _) =>
            Task.FromResult(new CallbackResponse(202, new { accepted = true }))));

        await runtime.StartAsync();
        var callback = runtime.Contract.GetCallback("FeedbackTask");
        var outcome = await runtime.HandleCallbackAsync(callback.Id, new { task_id = "T-1" });

        Assert.True(outcome.Completed);
        Assert.Equal(202, outcome.StatusCode);
        Assert.NotNull(outcome.Body);
        Assert.True(outcome.Body.Value.GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task CallbackHandler_Exception_Returns500_AndDoesNotCache()
    {
        var calls = 0;
        var (runtime, _) = Build(new DelegateCallbackHandler((_, _) =>
        {
            calls++;
            throw new InvalidOperationException("boom");
        }));

        await runtime.StartAsync();
        var callback = runtime.Contract.GetCallback("FeedbackTask");
        var options = new CallbackCallOptions { IdempotencyKey = "callback-failure" };

        var first = await runtime.HandleCallbackAsync(callback.Id, new { task_id = "T-2" }, options);
        var second = await runtime.HandleCallbackAsync(callback.Id, new { task_id = "T-2" }, options);

        Assert.False(first.Completed);
        Assert.Equal(500, first.StatusCode);
        Assert.False(second.Duplicate);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Invoke_WithoutIdempotencyKey_DoesNotReuseResponse()
    {
        var (runtime, transport) = Build();
        await runtime.StartAsync();
        transport.EnqueueResponse(200, new { call = 1 });
        transport.EnqueueResponse(200, new { call = 2 });

        var endpointId = runtime.Contract.EndpointIds.First();
        var first = await runtime.InvokeAsync(endpointId);
        var second = await runtime.InvokeAsync(endpointId);

        Assert.Equal(2, transport.SentRequests.Count);
        Assert.Equal(1, first.Body!.Value.GetProperty("call").GetInt32());
        Assert.Equal(2, second.Body!.Value.GetProperty("call").GetInt32());
    }

    [Fact]
    public async Task Invoke_UnknownEndpoint_Throws()
    {
        var (runtime, _) = Build();
        await runtime.StartAsync();

        await Assert.ThrowsAsync<UnknownEndpointException>(() => runtime.InvokeAsync("NoSuchEndpoint"));
    }

    [Fact]
    public async Task Stop_IsIdempotent()
    {
        var (runtime, _) = Build();
        await runtime.StartAsync();

        await runtime.StopAsync();
        await runtime.StopAsync();

        Assert.Equal(RuntimeState.Stopped, runtime.Health.State);
        Assert.False(runtime.Health.IsHealthy);
    }
}
