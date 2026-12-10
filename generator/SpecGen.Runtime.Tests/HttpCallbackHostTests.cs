using System.Net;
using System.Net.Http.Json;
using SpecGen.Runtime.Conformance;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class HttpCallbackHostTests
{
    [Fact]
    public async Task CallbackHost_DispatchesToRuntime_AndClosesDuplicateResponse()
    {
        var spec = TestHarness.TutorialSpec();
        var callbackCalls = 0;

        await using var runtime = new RuntimeBuilder(spec)
            .UseTransport(new InMemoryTransport())
            .UseOptions(TestHarness.CreateOptions())
            .UseCallbackHandler((context, _) =>
            {
                callbackCalls++;
                return Task.FromResult(new CallbackResponse(200, new
                {
                    code = 200,
                    callback = context.CallbackId,
                }));
            })
            .Build();

        await runtime.StartAsync();
        await using var host = new HttpCallbackHost(runtime, new HttpCallbackOptions
        {
            Host = "127.0.0.1",
            Port = 0,
        });
        await host.StartAsync();

        Assert.False(string.IsNullOrWhiteSpace(host.BaseUrl));
        using var client = new HttpClient();

        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{host.BaseUrl}/callback/feedback")
        {
            Content = JsonContent.Create(new { task_id = "T-1", result = "DONE" }),
        };
        request.Headers.Add("Idempotency-Key", "callback-T-1");

        using var first = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadAsStringAsync();
        Assert.Contains("FeedbackTask", firstBody);

        using var duplicateRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"{host.BaseUrl}/callback/feedback")
        {
            Content = JsonContent.Create(new { task_id = "T-1", result = "DONE" }),
        };
        duplicateRequest.Headers.Add("Idempotency-Key", "callback-T-1");

        using var duplicate = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.True(duplicate.Headers.TryGetValues("X-Idempotent-Replay", out var replay));
        Assert.Equal("true", Assert.Single(replay));

        Assert.Equal(1, callbackCalls);
    }
}
