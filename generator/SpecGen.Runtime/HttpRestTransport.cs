using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SpecGen.Runtime;

/// <summary>
/// JSON REST 채널용 기본 전송 구현.
/// 스펙의 endpoint Method/Path를 그대로 사용하고, 런타임이 만든 헤더/타임아웃을 존중한다.
/// 인증(loginSession/apiKey)과 벤더별 특수 처리는 이 클래스를 감싸는 어댑터에서 담당한다.
/// </summary>
public sealed class HttpRestTransport : IRuntimeTransport, IDisposable
{
    private readonly HttpClient _client;
    private readonly Uri _baseUri;
    private readonly bool _ownsClient;
    private bool _connected;

    public HttpRestTransport(string baseUrl, HttpClient? client = null, bool disposeClient = false)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new ArgumentException("baseUrl이 필요합니다.", nameof(baseUrl));
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("http" or "https"))
            throw new ArgumentException($"절대 HTTP(S) URL이 필요합니다: {baseUrl}", nameof(baseUrl));

        _baseUri = baseUri;
        _ownsClient = client is null || disposeClient;
        _client = client ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public string Name => "http-rest";

    public bool IsConnected => _connected;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _connected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        _connected = false;
        return Task.CompletedTask;
    }

    public async Task<RuntimeResponse> SendAsync(RuntimeRequest request, CancellationToken ct = default)
    {
        if (!_connected)
            throw new RuntimeTransportException(
                RuntimeFailureKind.Protocol,
                "HTTP transport가 연결되지 않았습니다. ConnectAsync를 먼저 호출하세요.");

        using var httpRequest = new HttpRequestMessage(
            new HttpMethod(request.Method),
            new Uri(_baseUri, request.Path.TrimStart('/')));

        if (request.Body is { } body)
        {
            httpRequest.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
        }

        foreach (var pair in request.Headers)
        {
            if (!httpRequest.Headers.TryAddWithoutValidation(pair.Key, pair.Value))
                httpRequest.Content?.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(request.Timeout);

        try
        {
            using var response = await _client
                .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            var content = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var bodyElement = ParseBody(content, response.Content.Headers.ContentType);
            return new RuntimeResponse((int)response.StatusCode, bodyElement, CollectHeaders(response));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new RuntimeTransportException(
                RuntimeFailureKind.Timeout,
                $"HTTP 응답 시간 초과 ({request.Timeout.TotalMilliseconds:0}ms)",
                ex);
        }
        catch (HttpRequestException ex)
        {
            throw new RuntimeTransportException(RuntimeFailureKind.Transient, ex.Message, ex);
        }
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }

    private static JsonElement? ParseBody(string content, MediaTypeHeaderValue? contentType)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var isJson = contentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
        if (!isJson)
            return JsonSerializer.SerializeToElement(content);

        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Content-Type이 JSON이어도 실제 본문이 깨진 경우 원문을 보존한다.
            return JsonSerializer.SerializeToElement(content);
        }
    }

    private static IReadOnlyDictionary<string, string> CollectHeaders(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in response.Headers)
            headers[pair.Key] = string.Join(", ", pair.Value);
        foreach (var pair in response.Content.Headers)
            headers[pair.Key] = string.Join(", ", pair.Value);
        return headers;
    }
}
