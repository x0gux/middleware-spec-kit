using System.Net;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class AuthenticatedRestTransportTests
{
    [Fact]
    public async Task SendAsync_ReloginsAndRetriesOnce_OnUnauthorized()
    {
        var loginCount = 0;
        var endpointCount = 0;
        var endpointCookies = new List<string>();

        var handler = new TestHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/login")
            {
                loginCount++;
                return HttpTestResponses.Json(
                    HttpStatusCode.OK,
                    "{\"code\":200}",
                    $"session=login{loginCount}; Path=/");
            }

            if (path == "/rpc/task/create")
            {
                endpointCount++;
                endpointCookies.Add(request.Headers.TryGetValues("Cookie", out var values)
                    ? string.Join("; ", values)
                    : "");

                return endpointCount == 1
                    ? HttpTestResponses.Json(HttpStatusCode.Unauthorized, "{\"code\":401}")
                    : HttpTestResponses.Json(HttpStatusCode.OK, "{\"code\":200}");
            }

            return HttpTestResponses.Json(HttpStatusCode.NotFound, "{}");
        });

        using var client = new HttpClient(handler);
        var inner = new HttpRestTransport("http://acs.test", client);
        var auth = new LoginSessionAuthenticator(
            client,
            new Uri("http://acs.test/"),
            new LoginSessionOptions
            {
                LoginPath = "/login",
                UserName = "operator",
                Password = "secret",
            });
        using var transport = new AuthenticatedRestTransport(inner, auth);

        await transport.ConnectAsync();
        var response = await transport.SendAsync(new RuntimeRequest(
            "CreateTask",
            "POST",
            "/rpc/task/create",
            RuntimeJson.ToElement(new { taskId = "T-1" }),
            new Dictionary<string, string>(),
            "corr-1",
            "idem-1",
            TimeSpan.FromSeconds(1)));

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(2, loginCount);
        Assert.Equal(2, endpointCount);
        Assert.Equal("session=login1", endpointCookies[0]);
        Assert.Equal("session=login2", endpointCookies[1]);
    }
}
