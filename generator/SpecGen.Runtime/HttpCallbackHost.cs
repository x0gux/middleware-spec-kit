using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SpecGen.Runtime;

/// <summary>HTTP 콜백 호스트 설정. 포트 0은 OS가 빈 포트를 배정한다.</summary>
public sealed record HttpCallbackOptions
{
    public string Host { get; init; } = "0.0.0.0";
    public int Port { get; init; }
    public string? Url { get; init; }
    public string CorrelationHeader { get; init; } = "X-Correlation-Id";
    public string IdempotencyHeader { get; init; } = "Idempotency-Key";
    public long MaxBodyBytes { get; init; } = 1_048_576;
}

/// <summary>
/// 스펙 callback 경로를 Kestrel에 매핑하고 <see cref="IMiddlewareRuntime.HandleCallbackAsync"/>로 전달한다.
/// 핸들러 예외/본문 오류가 나도 항상 HTTP 응답을 닫는 것을 목표로 한다.
/// </summary>
public sealed class HttpCallbackHost : IAsyncDisposable
{
    private readonly IMiddlewareRuntime _runtime;
    private readonly HttpCallbackOptions _options;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _stateGate = new();

    private WebApplication? _app;
    private string? _baseUrl;
    private bool _disposed;

    public HttpCallbackHost(IMiddlewareRuntime runtime, HttpCallbackOptions? options = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _options = options ?? new HttpCallbackOptions();

        if (string.IsNullOrWhiteSpace(_options.Host))
            throw new ArgumentException("콜백 호스트 주소가 필요합니다.", nameof(options));
        if (_options.Port is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(options), "콜백 포트는 0~65535 범위여야 합니다.");
        if (_options.MaxBodyBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxBodyBytes는 0보다 커야 합니다.");
    }

    public string? BaseUrl
    {
        get
        {
            lock (_stateGate) return _baseUrl;
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateGate) return _app is not null;
        }
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_app is not null) return;

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ApplicationName = "SpecGen.Runtime.CallbackHost",
            });

            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls(string.IsNullOrWhiteSpace(_options.Url)
                ? $"http://{_options.Host}:{_options.Port}"
                : _options.Url);

            var app = builder.Build();
            MapCallbacks(app);

            try
            {
                await app.StartAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            lock (_stateGate)
            {
                _app = app;
                _baseUrl = ResolveBaseUrl(app);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WebApplication? app;
            lock (_stateGate)
            {
                app = _app;
                _app = null;
                _baseUrl = null;
            }

            if (app is null) return;

            try
            {
                await app.StopAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Dispose();
        }
    }

    private void MapCallbacks(WebApplication app)
    {
        var callbacks = _runtime.Contract.CallbackIds
            .Select(id => _runtime.Contract.GetCallback(id))
            .GroupBy(callback => callback.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var group in callbacks)
        {
            var methods = group
                .Select(callback => callback.Method)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            app.MapMethods(group.Key, methods, async context =>
            {
                var callback = group.FirstOrDefault(item =>
                                   string.Equals(item.Method, context.Request.Method, StringComparison.OrdinalIgnoreCase))
                               ?? group.First();

                await HandleCallbackAsync(context, callback.Id).ConfigureAwait(false);
            });
        }
    }

    private async Task HandleCallbackAsync(HttpContext context, string callbackId)
    {
        try
        {
            var body = await ReadBodyAsync(context.Request, context.RequestAborted).ConfigureAwait(false);
            var options = new CallbackCallOptions
            {
                IdempotencyKey = GetHeader(context.Request, _options.IdempotencyHeader),
                CorrelationId = GetHeader(context.Request, _options.CorrelationHeader),
                Headers = CollectHeaders(context.Request.Headers),
            };

            var outcome = await _runtime
                .HandleCallbackAsync(callbackId, body, options, context.RequestAborted)
                .ConfigureAwait(false);

            context.Response.StatusCode = outcome.StatusCode;
            if (outcome.Duplicate)
                context.Response.Headers["X-Idempotent-Replay"] = "true";

            if (outcome.Body is { } responseBody)
            {
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response
                    .WriteAsync(responseBody.GetRawText(), context.RequestAborted)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // 클라이언트가 끊은 경우 응답을 쓸 수 없다.
        }
        catch (Exception ex)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = 500;
                context.Response.ContentType = "application/json; charset=utf-8";
                var payload = JsonSerializer.Serialize(new { code = 500, error = ex.Message });
                await context.Response
                    .WriteAsync(payload, context.RequestAborted)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task<object?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is 0) return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        long total = 0;

        while (true)
        {
            var read = await request.Body.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;

            total += read;
            if (total > _options.MaxBodyBytes)
                throw new InvalidOperationException(
                    $"콜백 본문이 최대 크기({_options.MaxBodyBytes} bytes)를 초과했습니다.");

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0) return null;

        var text = Encoding.UTF8.GetString(buffer.ToArray());
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string? GetHeader(HttpRequest request, string name)
    {
        if (!request.Headers.TryGetValue(name, out var values)) return null;
        var value = values.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static IReadOnlyDictionary<string, string> CollectHeaders(IHeaderDictionary headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
            result[header.Key] = header.Value.ToString();
        return result;
    }

    private static string? ResolveBaseUrl(WebApplication app)
    {
        var server = app.Services.GetService<IServer>();
        var addresses = server?.Features.Get<IServerAddressesFeature>()?.Addresses;
        return addresses?.FirstOrDefault()?.TrimEnd('/');
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(HttpCallbackHost));
    }
}
