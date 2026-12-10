using System.Text.RegularExpressions;
using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>스펙의 restClient 채널 + 실행 환경 자격 증명으로 REST transport를 조립한다.</summary>
public sealed record RestTransportOptions
{
    /// <summary>baseUrl을 직접 지정할 때 사용. 비우면 스펙의 channels.restClient.baseUrl.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>예: { "amrIP": "10.10.0.10", "amrPort": "7777" }</summary>
    public IReadOnlyDictionary<string, string>? Variables { get; init; }

    public string? UserName { get; init; }
    public string? Password { get; init; }
    public string UserNameField { get; init; } = "username";
    public string PasswordField { get; init; } = "password";

    /// <summary>예: "data.token". 비우면 Set-Cookie 세션 쿠키를 사용한다.</summary>
    public string? TokenJsonPath { get; init; }

    public string AuthorizationScheme { get; init; } = "Bearer";
    public string? ApiKey { get; init; }
    public string ApiKeyHeader { get; init; } = "X-API-Key";
    public bool ReloginOnUnauthorized { get; init; } = true;

    /// <summary>테스트/호스팅에서 재사용할 HttpClient. 지정하지 않으면 팩토리가 생성한다.</summary>
    public HttpClient? Client { get; init; }

    /// <summary>외부에서 주입한 Client를 transport Dispose 시 함께 정리할지 여부.</summary>
    public bool DisposeClient { get; init; }
}

/// <summary>
/// 스펙의 restClient.auth.kind를 읽어 none/apiKey/loginSession transport를 만든다.
/// 자격 증명은 스펙에 저장하지 않고 RestTransportOptions로 주입한다.
/// </summary>
public static class RestTransportFactory
{
    private static readonly Regex Placeholder = new(
        @"\{([A-Za-z][A-Za-z0-9_]*)\}",
        RegexOptions.Compiled);

    public static IRuntimeTransport Create(MiddlewareSpec spec, RestTransportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        options ??= new RestTransportOptions();

        var rest = spec.Channels?.RestClient;
        if (rest is null || !rest.Enabled)
            throw new InvalidOperationException(
                "REST transport를 만들려면 channels.restClient.enabled=true인 스펙이 필요합니다.");

        var baseUrl = ResolveBaseUrl(options.BaseUrl ?? rest.BaseUrl, options.Variables);
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException($"절대 HTTP(S) baseUrl이 필요합니다: {baseUrl}");
        }

        var kind = (rest.Auth?.Kind ?? "none").Trim().ToLowerInvariant();
        var loginPath = rest.Auth?.LoginPath;

        ValidateAuthOptions(kind, loginPath, options);

        var client = options.Client
                     ?? new HttpClient(new HttpClientHandler { UseCookies = false })
                     {
                         Timeout = Timeout.InfiniteTimeSpan,
                     };

        var ownsClient = options.Client is null || options.DisposeClient;
        var http = new HttpRestTransport(baseUrl, client, disposeClient: ownsClient);

        try
        {
            return kind switch
            {
                "none" => http,
                "apikey" => new AuthenticatedRestTransport(
                    http,
                    new ApiKeyAuthenticator(options.ApiKeyHeader, options.ApiKey!),
                    reloginOnUnauthorized: false),
                "loginsession" => new AuthenticatedRestTransport(
                    http,
                    new LoginSessionAuthenticator(
                        client,
                        baseUri,
                        new LoginSessionOptions
                        {
                            LoginPath = loginPath!,
                            UserName = options.UserName!,
                            Password = options.Password!,
                            UserNameField = options.UserNameField,
                            PasswordField = options.PasswordField,
                            TokenJsonPath = options.TokenJsonPath,
                            AuthorizationScheme = options.AuthorizationScheme,
                        }),
                    options.ReloginOnUnauthorized),
                _ => throw new InvalidOperationException($"지원하지 않는 인증 방식입니다: {kind}"),
            };
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    private static void ValidateAuthOptions(
        string kind,
        string? loginPath,
        RestTransportOptions options)
    {
        if (kind is not ("none" or "apikey" or "loginsession"))
            throw new InvalidOperationException($"지원하지 않는 인증 방식입니다: {kind}");

        if (kind == "apikey" && string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("apiKey 인증에는 RestTransportOptions.ApiKey가 필요합니다.");

        if (kind != "loginsession") return;

        if (string.IsNullOrWhiteSpace(loginPath))
            throw new InvalidOperationException("loginSession 인증에는 channels.restClient.auth.loginPath가 필요합니다.");
        if (string.IsNullOrWhiteSpace(options.UserName) || string.IsNullOrWhiteSpace(options.Password))
            throw new InvalidOperationException("loginSession 인증에는 UserName/Password가 필요합니다.");
        if (string.IsNullOrWhiteSpace(options.UserNameField) || string.IsNullOrWhiteSpace(options.PasswordField))
            throw new InvalidOperationException("loginSession 인증에는 UserNameField/PasswordField가 필요합니다.");
        if (!string.IsNullOrWhiteSpace(options.TokenJsonPath)
            && string.IsNullOrWhiteSpace(options.AuthorizationScheme))
            throw new InvalidOperationException("토큰 인증에는 AuthorizationScheme이 필요합니다.");
    }

    private static string ResolveBaseUrl(
        string? template,
        IReadOnlyDictionary<string, string>? variables)
    {
        if (string.IsNullOrWhiteSpace(template))
            throw new InvalidOperationException("channels.restClient.baseUrl이 필요합니다.");

        var resolved = template;
        if (variables is not null)
        {
            foreach (var pair in variables)
                resolved = resolved.Replace("{" + pair.Key + "}", pair.Value, StringComparison.Ordinal);
        }

        var missing = Placeholder.Matches(resolved)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"baseUrl 변수를 해석할 수 없습니다: {string.Join(", ", missing)}");

        return resolved;
    }
}
