using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class HttpRestTransportTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(handler(request));
    }

    private static RuntimeRequest Request(string path = "/rpc/task/create") => new(
        EndpointId: "CreateTask",
        Method: "POST",
        Path: path,
        Body: RuntimeJson.ToElement(new { task_id = "T-1" }),
        Headers: new Dictionary<string, string> { ["X-Correlation-Id"] = "corr-1" },
        CorrelationId: "corr-1",
        IdempotencyKey: "idem-1",
        Timeout: TimeSpan.FromSeconds(1));

    [Fact]
    public async Task SendAsync_MapsRequestAndJsonResponse()
    {
        HttpMethod? method = null;
        Uri? uri = null;
        string? correlationId = null;
        string? requestBody = null;
        var handler = new StubHandler(request =>
        {
            method = request.Method;
            uri = request.RequestUri;
            correlationId = request.Headers.GetValues("X-Correlation-Id").Single();
            requestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"code\":200,\"msg\":\"success\"}", Encoding.UTF8, "application/json"),
            };
            response.Headers.Add("X-Test", "ok");
            return response;
        });
        using var transport = new HttpRestTransport("http://samplebot.test", new HttpClient(handler));
        await transport.ConnectAsync();

        var response = await transport.SendAsync(Request());

        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("http://samplebot.test/rpc/task/create", uri!.ToString());
        Assert.Equal("corr-1", correlationId);
        Assert.Contains("task_id", requestBody ?? "");

        Assert.Equal(200, response.StatusCode);
        Assert.NotNull(response.Body);
        Assert.Equal(200, response.Body.Value.GetProperty("code").GetInt32());
        Assert.Equal("ok", response.HeadersOrEmpty["X-Test"]);
    }

    [Fact]
    public async Task SendAsync_NonJsonResponse_IsPreservedAsStringElement()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("plain text", Encoding.UTF8, "text/plain"),
        });
        using var transport = new HttpRestTransport("http://samplebot.test", new HttpClient(handler));
        await transport.ConnectAsync();

        var response = await transport.SendAsync(Request());

        Assert.Equal("plain text", response.Body!.Value.GetString());
    }

    [Fact]
    public async Task SendAsync_HttpFailure_IsClassifiedAsTransient()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("connection refused"));
        using var transport = new HttpRestTransport("http://samplebot.test", new HttpClient(handler));
        await transport.ConnectAsync();

        var error = await Assert.ThrowsAsync<RuntimeTransportException>(() => transport.SendAsync(Request()));

        Assert.Equal(RuntimeFailureKind.Transient, error.Kind);
    }

    [Fact]
    public async Task SendAsync_RequiresConnect()
    {
        using var transport = new HttpRestTransport(
            "http://samplebot.test",
            new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));

        var error = await Assert.ThrowsAsync<RuntimeTransportException>(() => transport.SendAsync(Request()));

        Assert.Equal(RuntimeFailureKind.Protocol, error.Kind);
    }
}
