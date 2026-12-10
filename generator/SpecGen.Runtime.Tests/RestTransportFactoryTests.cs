using System.Net;
using SpecGen.Core;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class RestTransportFactoryTests
{
    [Fact]
    public async Task Create_SampleBotSpec_WiresLoginSession_EndToEnd()
    {
        var handler = new TestHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/login" => HttpTestResponses.Json(
                HttpStatusCode.OK,
                "{\"code\":200}",
                "session=factory; Path=/"),
            "/rpc/task/create" => HttpTestResponses.Json(
                HttpStatusCode.OK,
                "{\"code\":200,\"msg\":\"success\"}"),
            _ => HttpTestResponses.Json(HttpStatusCode.NotFound, "{}"),
        });

        using var client = new HttpClient(handler);
        var spec = SpecService.Load(Path.Combine(TestHarness.RepoRoot, "examples", "tutorial.middleware-spec.json"));
        var transport = RestTransportFactory.Create(spec, new RestTransportOptions
        {
            Variables = new Dictionary<string, string>
            {
                ["amrIP"] = "10.0.0.10",
                ["amrPort"] = "7777",
            },
            UserName = "operator",
            Password = "secret",
            Client = client,
        });

        await using var runtime = new RuntimeBuilder(spec)
            .UseTransport(transport)
            .UseOptions(TestHarness.CreateOptions())
            .Build();

        await runtime.StartAsync();
        var response = await runtime.InvokeAsync("CreateTask", new { taskId = "T-1" });

        Assert.Equal(200, response.StatusCode);
        var requests = handler.Requests;
        Assert.Equal(2, requests.Count);
        Assert.Equal("http://10.0.0.10:7777/login", requests[0].Uri);
        Assert.Equal("http://10.0.0.10:7777/rpc/task/create", requests[1].Uri);
        Assert.Equal("session=factory", requests[1].Headers["Cookie"]);
    }

    [Fact]
    public void Create_UnresolvedBaseUrlVariable_Throws()
    {
        var spec = TestHarness.TutorialSpec();

        var error = Assert.Throws<InvalidOperationException>(
            () => RestTransportFactory.Create(spec));

        Assert.Contains("amrIP", error.Message);
    }

    [Fact]
    public async Task Create_ApiKeySpec_AppliesHeader()
    {
        var handler = new TestHttpHandler(_ => HttpTestResponses.Json(
            HttpStatusCode.OK,
            "{\"code\":200}"));
        using var client = new HttpClient(handler);

        var spec = TestHarness.TutorialSpec();
        spec.Channels!.RestClient!.Auth = new AuthConfig { Kind = "apiKey" };

        var transport = RestTransportFactory.Create(spec, new RestTransportOptions
        {
            BaseUrl = "http://acs.test",
            ApiKey = "key-1",
            Client = client,
        });

        await using var runtime = new RuntimeBuilder(spec)
            .UseTransport(transport)
            .UseOptions(TestHarness.CreateOptions())
            .Build();

        await runtime.StartAsync();
        var response = await runtime.InvokeAsync("CreateTask", new { taskId = "T-1" });

        Assert.Equal(200, response.StatusCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("key-1", request.Headers["X-API-Key"]);
    }
}
