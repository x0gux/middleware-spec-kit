using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>
/// 스펙 기반 미들웨어 런타임 코어.
/// 아웃바운드 호출(재시도·멱등·타임아웃)과 인바운드 콜백(응답 보장·중복 억제)을 담당하고,
/// 실제 프로토콜은 IRuntimeTransport 구현체에 위임한다.
/// </summary>
public sealed class MiddlewareRuntime : IMiddlewareRuntime, IAsyncDisposable
{
    private readonly MiddlewareSpec _spec;
    private readonly IRuntimeTransport _transport;
    private readonly RuntimeOptions _options;
    private readonly ICallbackHandler? _callbackHandler;
    private readonly IClock _clock;
    private readonly IIdempotencyStore<RuntimeResponse> _outboundStore;
    private readonly IIdempotencyStore<CallbackOutcome> _callbackStore;
    private readonly RuntimeMetrics _metrics = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _healthGate = new();
    private readonly TimeSpan _defaultTimeout;

    private RuntimeState _state = RuntimeState.Created;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _lastTransitionAt;
    private string? _lastError;
    private bool _disposed;

    internal MiddlewareRuntime(
        MiddlewareSpec spec,
        IRuntimeTransport transport,
        RuntimeOptions options,
        ICallbackHandler? callbackHandler,
        IClock clock,
        IIdempotencyStore<RuntimeResponse> outboundStore,
        IIdempotencyStore<CallbackOutcome> callbackStore)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _callbackHandler = callbackHandler;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _outboundStore = outboundStore ?? throw new ArgumentNullException(nameof(outboundStore));
        _callbackStore = callbackStore ?? throw new ArgumentNullException(nameof(callbackStore));

        _options.RetryPolicy.Validate();
        _defaultTimeout = _options.DefaultTimeout
                          ?? TimeSpan.FromSeconds(_spec.Timing?.HttpTimeoutSeconds ?? 10);
        if (_defaultTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "DefaultTimeout은 0보다 커야 합니다.");

        Contract = new SpecContract(_spec);
    }

    public MiddlewareSpec Spec => _spec;

    public SpecContract Contract { get; }

    public RuntimeHealth Health
    {
        get
        {
            lock (_healthGate)
            {
                return new RuntimeHealth(
                    _state,
                    _startedAt,
                    _lastTransitionAt,
                    _lastError,
                    _transport.IsConnected);
            }
        }
    }

    public RuntimeMetricsSnapshot Metrics => _metrics.Snapshot();

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state is RuntimeState.Running or RuntimeState.Starting) return;
            if (_state is RuntimeState.Stopping)
                throw new InvalidOperationException("중지 중인 런타임은 시작할 수 없습니다.");

            if (_options.ValidateSpecOnStart)
            {
                var validation = SpecService.Validate(_spec);
                if (!validation.IsValid)
                {
                    var error = new SpecValidationException(validation.Errors);
                    Transition(RuntimeState.Faulted, error.Message);
                    throw error;
                }

                if (_options.RequireSpecVerified && !_spec.Meta.SpecDocVerified)
                {
                    var error = new SpecValidationException(
                        ["meta.specDocVerified=false — 실기 검증 전 배포 금지 정책이 켜져 있습니다."]);
                    Transition(RuntimeState.Faulted, error.Message);
                    throw error;
                }
            }

            Transition(RuntimeState.Starting);
            try
            {
                await _transport.ConnectAsync(ct).ConfigureAwait(false);
                Transition(RuntimeState.Running);
            }
            catch (Exception ex)
            {
                Transition(RuntimeState.Faulted, ex.Message);
                throw;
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
            if (_state is RuntimeState.Created or RuntimeState.Stopped)
            {
                Transition(RuntimeState.Stopped);
                return;
            }

            Transition(RuntimeState.Stopping);
            try
            {
                await _transport.DisconnectAsync(ct).ConfigureAwait(false);
                Transition(RuntimeState.Stopped);
            }
            catch (Exception ex)
            {
                Transition(RuntimeState.Faulted, ex.Message);
                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<RuntimeResponse> InvokeAsync(
        string endpointId,
        object? body = null,
        RuntimeCallOptions? options = null,
        CancellationToken ct = default)
    {
        EnsureRunning();
        var endpoint = Contract.GetEndpoint(endpointId);
        options ??= new RuntimeCallOptions();

        var timeout = options.Timeout ?? _defaultTimeout;
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout은 0보다 커야 합니다.");

        var correlationId = string.IsNullOrWhiteSpace(options.CorrelationId)
            ? Guid.NewGuid().ToString("N")
            : options.CorrelationId;
        var callerIdempotencyKey = string.IsNullOrWhiteSpace(options.IdempotencyKey)
            ? null
            : options.IdempotencyKey;
        // 호출자가 키를 준 경우에만 응답을 캐시한다. 자동 생성 키는
        // 네트워크 재시도 간 동일 요청임을 상대에게 알리는 용도로만 쓴다.
        var idempotencyKey = callerIdempotencyKey ?? Guid.NewGuid().ToString("N");
        var storeKey = callerIdempotencyKey is null
            ? null
            : $"outbound:{endpoint.Id}:{callerIdempotencyKey}";

        _metrics.OutboundRequest();
        if (storeKey is not null)
        {
            var begin = _outboundStore.TryBegin(storeKey, out var completed);
            if (begin is IdempotencyBeginResult.Completed)
            {
                _metrics.OutboundIdempotentHit();
                return completed;
            }
            if (begin is IdempotencyBeginResult.InFlight)
                throw new IdempotencyConflictException(storeKey);
        }

        var keepCompleted = false;
        try
        {
            var request = new RuntimeRequest(
                endpoint.Id,
                endpoint.Method,
                endpoint.Path,
                RuntimeJson.ToElement(body),
                BuildHeaders(options.Headers, correlationId, idempotencyKey),
                correlationId,
                idempotencyKey,
                timeout);

            var attempts = 0;
            while (true)
            {
                attempts++;
                RuntimeResponse response;
                try
                {
                    response = await SendOnceAsync(request, timeout, ct).ConfigureAwait(false)
                               ?? throw new RuntimeTransportException(
                                   RuntimeFailureKind.Protocol,
                                   "전송 계층이 null 응답을 반환했습니다.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var failure = ClassifyFailure(ex, ct);
                    if (_options.RetryPolicy.CanRetry(attempts, failure.Kind))
                    {
                        _metrics.OutboundRetry();
                        if (failure.Kind is RuntimeFailureKind.Timeout) _metrics.OutboundTimeout();
                        await _clock.DelayAsync(_options.RetryPolicy.DelayFor(attempts), ct).ConfigureAwait(false);
                        continue;
                    }

                    _metrics.OutboundFailure();
                    if (failure.Kind is RuntimeFailureKind.Timeout) _metrics.OutboundTimeout();
                    throw new RuntimeRequestException(
                        endpoint.Id,
                        failure.Kind,
                        attempts,
                        $"'{endpoint.Id}' 호출 실패 ({attempts}회 시도): {failure.Message}",
                        failure.Inner);
                }

                if (response.IsSuccess)
                {
                    _metrics.OutboundSuccess();
                    if (storeKey is not null) _outboundStore.Complete(storeKey, response);
                    keepCompleted = true;
                    return response;
                }

                if (IsRetryableStatus(response.StatusCode)
                    && _options.RetryPolicy.CanRetry(attempts, RuntimeFailureKind.Transient))
                {
                    _metrics.OutboundRetry();
                    await _clock.DelayAsync(_options.RetryPolicy.DelayFor(attempts), ct).ConfigureAwait(false);
                    continue;
                }

                _metrics.OutboundFailure();
                return response;
            }
        }
        finally
        {
            // 성공 응답만 멱등 저장소에 남긴다. 실패/취소는 동일 키 재시도를 허용한다.
            if (!keepCompleted && storeKey is not null) _outboundStore.Abandon(storeKey);
        }
    }

    public async Task<CallbackOutcome> HandleCallbackAsync(
        string callbackId,
        object? body = null,
        CallbackCallOptions? options = null,
        CancellationToken ct = default)
    {
        EnsureRunning();
        var callback = Contract.GetCallback(callbackId);
        options ??= new CallbackCallOptions();

        var correlationId = string.IsNullOrWhiteSpace(options.CorrelationId)
            ? Guid.NewGuid().ToString("N")
            : options.CorrelationId;
        var idempotencyKey = string.IsNullOrWhiteSpace(options.IdempotencyKey)
            ? null
            : options.IdempotencyKey;
        var storeKey = idempotencyKey is null ? null : $"callback:{callback.Id}:{idempotencyKey}";

        _metrics.CallbackRequest();
        if (storeKey is not null)
        {
            var begin = _callbackStore.TryBegin(storeKey, out var completed);
            if (begin is IdempotencyBeginResult.Completed)
            {
                _metrics.CallbackDuplicate();
                return completed with { Duplicate = true };
            }
            if (begin is IdempotencyBeginResult.InFlight)
                throw new IdempotencyConflictException(storeKey);
        }

        var keepCompleted = false;
        try
        {
            var context = new CallbackContext(
                callback.Id,
                callback.Method,
                callback.Path,
                RuntimeJson.ToElement(body),
                correlationId,
                idempotencyKey,
                options.Headers ?? RuntimeResponse.EmptyHeaders);

            CallbackResponse response;
            if (_callbackHandler is null)
            {
                // 핸들러 미등록 시 스펙의 성공 응답을 그대로 사용 — 계약 적합성 기본값.
                response = new CallbackResponse(200, callback.SuccessResponse);
            }
            else
            {
                response = await _callbackHandler.HandleAsync(context, ct).ConfigureAwait(false)
                           ?? throw new InvalidOperationException("콜백 핸들러가 null을 반환했습니다.");
            }

            if (response.StatusCode is < 100 or > 599)
                throw new InvalidOperationException($"콜백 응답 상태 코드가 범위를 벗어났습니다: {response.StatusCode}");

            var completed = response.StatusCode is >= 200 and < 300;
            var outcome = new CallbackOutcome(
                callback.Id,
                completed,
                false,
                response.StatusCode,
                RuntimeJson.ToElement(response.Body),
                null);

            if (completed)
            {
                _metrics.CallbackSuccess();
                if (storeKey is not null)
                {
                    _callbackStore.Complete(storeKey, outcome);
                    keepCompleted = true;
                }
            }
            else
            {
                _metrics.CallbackFailure();
            }

            return outcome;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 인바운드 콜백은 예외가 나도 반드시 응답을 돌려준다 (alwaysCloseResponse 패턴).
            _metrics.CallbackFailure();
            return new CallbackOutcome(callback.Id, false, false, 500, null, ex.Message);
        }
        finally
        {
            if (!keepCompleted && storeKey is not null) _callbackStore.Abandon(storeKey);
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
        catch
        {
            // Dispose는 정리 경로이므로 중지 실패를 다시 던지지 않는다.
        }
        finally
        {
            if (_transport is IDisposable disposable) disposable.Dispose();
            _lifecycleGate.Dispose();
        }
    }

    private async Task<RuntimeResponse> SendOnceAsync(
        RuntimeRequest request,
        TimeSpan timeout,
        CancellationToken ct)
    {
        try
        {
            return await _transport.SendAsync(request, ct)
                .WaitAsync(timeout, ct)
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new RuntimeTransportException(
                RuntimeFailureKind.Timeout,
                $"응답 시간 초과 ({timeout.TotalMilliseconds:0}ms)",
                ex);
        }
    }

    private IReadOnlyDictionary<string, string> BuildHeaders(
        IReadOnlyDictionary<string, string>? callerHeaders,
        string correlationId,
        string idempotencyKey)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (callerHeaders is not null)
        {
            foreach (var pair in callerHeaders) headers[pair.Key] = pair.Value;
        }

        if (!string.IsNullOrWhiteSpace(_options.CorrelationHeader))
            headers[_options.CorrelationHeader] = correlationId;
        if (!string.IsNullOrWhiteSpace(_options.IdempotencyHeader))
            headers[_options.IdempotencyHeader] = idempotencyKey;

        return headers;
    }

    private static bool IsRetryableStatus(int statusCode) =>
        statusCode is 408 or 425 or 429 or (>= 500 and <= 599);

    private static RuntimeFailure ClassifyFailure(Exception exception, CancellationToken ct) => exception switch
    {
        RuntimeTransportException transport => new(
            transport.Kind,
            transport.Message,
            transport.InnerException ?? transport),
        TimeoutException timeout => new(
            RuntimeFailureKind.Timeout,
            timeout.Message,
            timeout),
        OperationCanceledException canceled when !ct.IsCancellationRequested => new(
            RuntimeFailureKind.Timeout,
            "전송 계층이 요청을 취소했습니다.",
            canceled),
        _ => new(
            RuntimeFailureKind.Transient,
            exception.Message,
            exception),
    };

    private void EnsureRunning()
    {
        lock (_healthGate)
        {
            if (_state is not RuntimeState.Running)
                throw new RuntimeNotStartedException(_state);
        }
    }

    private void Transition(RuntimeState state, string? error = null)
    {
        lock (_healthGate)
        {
            _state = state;
            _lastTransitionAt = _clock.UtcNow;

            switch (state)
            {
                case RuntimeState.Running:
                    _startedAt = _lastTransitionAt;
                    _lastError = null;
                    break;
                case RuntimeState.Faulted:
                    _lastError = error;
                    break;
                case RuntimeState.Created:
                    _lastError = null;
                    break;
            }
        }
    }

    private readonly record struct RuntimeFailure(
        RuntimeFailureKind Kind,
        string Message,
        Exception? Inner);
}
