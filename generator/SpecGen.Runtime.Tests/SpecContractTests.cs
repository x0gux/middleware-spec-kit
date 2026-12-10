using Xunit;

namespace SpecGen.Runtime.Tests;

public class SpecContractTests
{
    private static SpecContract Contract() => new(TestHarness.TutorialSpec());

    [Fact]
    public void MapState_UsesExactMapping_ThenFallback_ThenIdentity()
    {
        var contract = Contract();

        Assert.Equal("Running", contract.MapState("task", "RUNNING"));
        Assert.Equal("Paused", contract.MapState("task", "PAUSED"));
        Assert.Equal("Unknown", contract.MapState("task", "NOT_DEFINED"));
        Assert.Equal("NOT_DEFINED", contract.MapState("robot", "NOT_DEFINED"));
    }

    [Fact]
    public void TryGetEndpointByRoute_MatchesMethodAndPath()
    {
        var contract = Contract();

        Assert.True(contract.TryGetEndpointByRoute("POST", "/rpc/task/create", out var endpoint));
        Assert.Equal("CreateTask", endpoint.Id);

        Assert.False(contract.TryGetEndpointByRoute("GET", "/rpc/task/create", out _));
    }

    [Fact]
    public void UnknownEndpointAndCallback_ThrowTypedExceptions()
    {
        var contract = Contract();

        Assert.Throws<UnknownEndpointException>(() => contract.GetEndpoint("NoSuchEndpoint"));
        Assert.Throws<UnknownCallbackException>(() => contract.GetCallback("NoSuchCallback"));
    }

    [Fact]
    public void IsChannelEnabled_ReflectsSpecChannels()
    {
        var contract = Contract();

        Assert.True(contract.IsChannelEnabled("mqtt"));
        Assert.True(contract.IsChannelEnabled("restClient"));
        Assert.False(contract.IsChannelEnabled("amqp"));
        Assert.False(contract.IsChannelEnabled("unknown"));
    }
}
