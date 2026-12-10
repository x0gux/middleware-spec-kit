using System.Net;
using System.Text;

namespace SpecGen.Runtime.Tests;

internal sealed record CapturedHttpRequest(
    string Method,
    string Uri,
    string? Body,
    IReadOnlyDictionary<string, string> Headers);

internal sealed class TestHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly List<CapturedHttpRequest> _requests = [];

    public IReadOnlyList<CapturedHttpRequest> Requests
    {
        get
        {
            lock (_gate) return _requests.ToArray();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
            headers[header.Key] = string.Join(", ", header.Value);

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
                headers.TryAdd(header.Key, string.Join(", ", header.Value));
        }

        lock (_gate)
        {
            _requests.Add(new CapturedHttpRequest(
                request.Method.Method,
                request.RequestUri!.ToString(),
                body,
                headers));
        }

        return handler(request);
    }
}

internal static class HttpTestResponses
{
    public static HttpResponseMessage Json(
        HttpStatusCode status,
        string json,
        string? setCookie = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        if (setCookie is not null) response.Headers.Add("Set-Cookie", setCookie);
        return response;
    }
}
