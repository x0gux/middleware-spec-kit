using System.Net.Http.Json;
using System.Text.Json;

namespace SpecGen.Runtime;

/// <summary>REST 인증 어댑터 계약. 전송 계층은 인증 방식(쿠키/토큰/API 키)을 알지 않는다.</summary>
public interface IRestAuthenticator
{
    Task EnsureAuthenticatedAsync(CancellationToken ct = default);

    Task ApplyAsync(IDictionary<string, string> headers, CancellationToken ct = default);

    void Invalidate();
}

/// <summary>로그인/인증 실패. 비밀번호는 메시지에 포함하지 않는다.</summary>
public sealed class RuntimeAuthenticationException(
    string message,
    int? statusCode = null,
    Exception? inner = null)
    : InvalidOperationException(message, inner)
{
    public int? StatusCode { get; } = statusCode;
}

/// <summary>loginSession 인증 설정. 자격 증명은 스펙이 아니라 실행 환경에서 주입한다.</summary>
public sealed record LoginSessionOptions
{
    public string LoginPath { get; init; } = "/login";
    public string UserName { get; init; } = "";
    public string Password { get; init; } = "";
    public string UserNameField { get; init; } = "username";
    public string PasswordField { get; init; } = "password";

    /// <summary>예: "data.token". 비우면 Set-Cookie 세션 쿠키를 사용한다.</summary>
    public string? TokenJsonPath { get; init; }

    public string AuthorizationScheme { get; init; } = "Bearer";
}

/// <summary>
/// 로그인 엔드포인트를 호출해 세션 쿠키 또는 bearer 토큰을 확보한다.
/// 로그인 응답의 Set-Cookie를 직접 보관하므로 HttpClient 핸들러의 쿠키 설정에 의존하지 않는다.
/// </summary>
public sealed class LoginSessionAuthenticator : IRestAuthenticator
{
    private readonly HttpClient _client;
    private readonly Uri _baseUri;
    private readonly LoginSessionOptions _options;
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private readonly object _stateGate = new();

    private bool _authenticated;
    private string? _token;
    private string? _cookieHeader;

    public LoginSessionAuthenticator(HttpClient client, Uri baseUri, LoginSessionOptions options)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
        _options = options ?? throw new ArgumentNullException(nameof(options));

        if (string.IsNullOrWhiteSpace(_options.LoginPath))
            throw new ArgumentException("LoginPath가 필요합니다.", nameof(options));
        if (string.IsNullOrWhiteSpace(_options.UserName) || string.IsNullOrWhiteSpace(_options.Password))
            throw new ArgumentException("loginSession에는 UserName/Password가 필요합니다.", nameof(options));
        if (string.IsNullOrWhiteSpace(_options.UserNameField) || string.IsNullOrWhiteSpace(_options.PasswordField))
            throw new ArgumentException("로그인 필드명이 필요합니다.", nameof(options));
    }

    public async Task EnsureAuthenticatedAsync(CancellationToken ct = default)
    {
        lock (_stateGate)
        {
            if (_authenticated) return;
        }

        await _loginGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_authenticated) return;
            }

            await LoginAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _loginGate.Release();
        }
    }

    public Task ApplyAsync(IDictionary<string, string> headers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(headers);

        lock (_stateGate)
        {
            if (!string.IsNullOrWhiteSpace(_cookieHeader))
                headers["Cookie"] = _cookieHeader;
            if (!string.IsNullOrWhiteSpace(_token))
                headers["Authorization"] = $"{_options.AuthorizationScheme} {_token}";
        }

        return Task.CompletedTask;
    }

    public void Invalidate()
    {
        lock (_stateGate)
        {
            _authenticated = false;
            _token = null;
            _cookieHeader = null;
        }
    }

    private async Task LoginAsync(CancellationToken ct)
    {
        var loginUri = new Uri(_baseUri, _options.LoginPath.TrimStart('/'));
        var payload = new Dictionary<string, object?>
        {
            [_options.UserNameField] = _options.UserName,
            [_options.PasswordField] = _options.Password,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, loginUri)
        {
            Content = JsonContent.Create(payload),
        };

        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new RuntimeAuthenticationException(
                $"로그인 실패: HTTP {(int)response.StatusCode}",
                (int)response.StatusCode);
        }

        var cookie = ExtractCookieHeader(response);
        var token = _options.TokenJsonPath is null
            ? null
            : ExtractToken(content, _options.TokenJsonPath);

        if (string.IsNullOrWhiteSpace(cookie) && string.IsNullOrWhiteSpace(token))
        {
            throw new RuntimeAuthenticationException(
                "로그인 응답에 세션 쿠키나 토큰이 없습니다. TokenJsonPath를 설정하거나 Set-Cookie를 확인하세요.");
        }

        lock (_stateGate)
        {
            _cookieHeader = cookie;
            _token = token;
            _authenticated = true;
        }
    }

    private static string? ExtractCookieHeader(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return null;

        var cookies = new List<string>();
        foreach (var value in values)
        {
            var semicolon = value.IndexOf(';');
            var pair = (semicolon >= 0 ? value[..semicolon] : value).Trim();
            if (pair.Length > 0) cookies.Add(pair);
        }

        return cookies.Count == 0 ? null : string.Join("; ", cookies);
    }

    private static string ExtractToken(string content, string tokenPath)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var current = document.RootElement;

            foreach (var segment in tokenPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current.ValueKind is not JsonValueKind.Object
                    || !current.TryGetProperty(segment, out var next))
                {
                    throw new RuntimeAuthenticationException(
                        $"로그인 응답에서 토큰 경로를 찾을 수 없습니다: {tokenPath}");
                }

                current = next;
            }

            if (current.ValueKind is not JsonValueKind.String
                || string.IsNullOrWhiteSpace(current.GetString()))
            {
                throw new RuntimeAuthenticationException(
                    $"로그인 토큰이 문자열이 아닙니다: {tokenPath}");
            }

            return current.GetString()!;
        }
        catch (JsonException ex)
        {
            throw new RuntimeAuthenticationException(
                "로그인 응답 JSON 파싱에 실패했습니다.",
                inner: ex);
        }
    }
}

/// <summary>고정 API 키를 지정 헤더에 주입하는 단순 인증 어댑터.</summary>
public sealed class ApiKeyAuthenticator(string headerName, string apiKey) : IRestAuthenticator
{
    private readonly string _headerName = string.IsNullOrWhiteSpace(headerName)
        ? throw new ArgumentException("API 키 헤더명이 필요합니다.", nameof(headerName))
        : headerName;

    private readonly string _apiKey = string.IsNullOrWhiteSpace(apiKey)
        ? throw new ArgumentException("API 키가 필요합니다.", nameof(apiKey))
        : apiKey;

    public Task EnsureAuthenticatedAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task ApplyAsync(IDictionary<string, string> headers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(headers);
        headers[_headerName] = _apiKey;
        return Task.CompletedTask;
    }

    public void Invalidate()
    {
        // 정적 API 키는 무효화할 세션이 없다.
    }
}
