namespace SpecGen.Runtime;

/// <summary>
/// 인증 어댑터를 전송 계층 앞에 두는 데코레이터.
/// 매 요청 전에 인증 헤더/쿠키를 주입하고, 401이면 한 번 재로그인 후 재전송한다.
/// </summary>
public sealed class AuthenticatedRestTransport : IRuntimeTransport, IDisposable
{
    private readonly IRuntimeTransport _inner;
    private readonly IRestAuthenticator _authenticator;
    private readonly bool _reloginOnUnauthorized;

    public AuthenticatedRestTransport(
        IRuntimeTransport inner,
        IRestAuthenticator authenticator,
        bool reloginOnUnauthorized = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _authenticator = authenticator ?? throw new ArgumentNullException(nameof(authenticator));
        _reloginOnUnauthorized = reloginOnUnauthorized;
    }

    public string Name => $"{_inner.Name}+auth";

    public bool IsConnected => _inner.IsConnected;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await _inner.ConnectAsync(ct).ConfigureAwait(false);
        await _authenticator.EnsureAuthenticatedAsync(ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _authenticator.Invalidate();
        await _inner.DisconnectAsync(ct).ConfigureAwait(false);
    }

    public async Task<RuntimeResponse> SendAsync(RuntimeRequest request, CancellationToken ct = default)
    {
        var response = await SendAuthenticatedAsync(request, ct).ConfigureAwait(false);

        if (response.StatusCode == 401 && _reloginOnUnauthorized)
        {
            _authenticator.Invalidate();
            response = await SendAuthenticatedAsync(request, ct).ConfigureAwait(false);
        }

        return response;
    }

    public void Dispose()
    {
        if (_inner is IDisposable disposable) disposable.Dispose();
    }

    private async Task<RuntimeResponse> SendAuthenticatedAsync(
        RuntimeRequest request,
        CancellationToken ct)
    {
        await _authenticator.EnsureAuthenticatedAsync(ct).ConfigureAwait(false);

        var headers = new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase);
        await _authenticator.ApplyAsync(headers, ct).ConfigureAwait(false);

        return await _inner.SendAsync(request with { Headers = headers }, ct).ConfigureAwait(false);
    }
}
