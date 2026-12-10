using System.Net;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class LoginSessionAuthenticatorTests
{
    private static LoginSessionOptions Options() => new()
    {
        LoginPath = "/login",
        UserName = "operator",
        Password = "secret",
    };

    [Fact]
    public async Task EnsureAuthenticated_SendsLogin_AndAppliesSessionCookie()
    {
        var handler = new TestHttpHandler(_ => HttpTestResponses.Json(
            HttpStatusCode.OK,
            "{\"code\":200}",
            "session=abc; Path=/; HttpOnly"));
        using var client = new HttpClient(handler);
        var auth = new LoginSessionAuthenticator(client, new Uri("http://acs.test/"), Options());

        await auth.EnsureAuthenticatedAsync();
        var headers = new Dictionary<string, string>();
        await auth.ApplyAsync(headers);

        Assert.Equal("session=abc", headers["Cookie"]);
        var login = Assert.Single(handler.Requests);
        Assert.Equal("POST", login.Method);
        Assert.Equal("http://acs.test/login", login.Uri);
        Assert.Contains("\"username\":\"operator\"", login.Body ?? "");
        Assert.Contains("\"password\":\"secret\"", login.Body ?? "");

        await auth.EnsureAuthenticatedAsync();
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task EnsureAuthenticated_SupportsBearerTokenJsonPath()
    {
        var handler = new TestHttpHandler(_ => HttpTestResponses.Json(
            HttpStatusCode.OK,
            "{\"data\":{\"token\":\"tok-1\"}}"));
        using var client = new HttpClient(handler);
        var options = Options() with { TokenJsonPath = "data.token" };
        var auth = new LoginSessionAuthenticator(client, new Uri("http://acs.test/"), options);

        await auth.EnsureAuthenticatedAsync();
        var headers = new Dictionary<string, string>();
        await auth.ApplyAsync(headers);

        Assert.Equal("Bearer tok-1", headers["Authorization"]);
    }

    [Fact]
    public async Task Invalidate_ForcesRelogin()
    {
        var calls = 0;
        var handler = new TestHttpHandler(_ =>
        {
            calls++;
            return HttpTestResponses.Json(HttpStatusCode.OK, "{\"code\":200}", $"session=s{calls}; Path=/");
        });
        using var client = new HttpClient(handler);
        var auth = new LoginSessionAuthenticator(client, new Uri("http://acs.test/"), Options());

        await auth.EnsureAuthenticatedAsync();
        auth.Invalidate();
        await auth.EnsureAuthenticatedAsync();

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LoginFailure_ThrowsTypedException_WithStatusCode()
    {
        var handler = new TestHttpHandler(_ => HttpTestResponses.Json(
            HttpStatusCode.Unauthorized,
            "{\"code\":401}"));
        using var client = new HttpClient(handler);
        var auth = new LoginSessionAuthenticator(client, new Uri("http://acs.test/"), Options());

        var error = await Assert.ThrowsAsync<RuntimeAuthenticationException>(
            () => auth.EnsureAuthenticatedAsync());

        Assert.Equal(401, error.StatusCode);
    }

    [Fact]
    public async Task ApiKeyAuthenticator_AppliesConfiguredHeader()
    {
        var auth = new ApiKeyAuthenticator("X-API-Key", "key-1");
        var headers = new Dictionary<string, string>();

        await auth.ApplyAsync(headers);

        Assert.Equal("key-1", headers["X-API-Key"]);
    }
}
