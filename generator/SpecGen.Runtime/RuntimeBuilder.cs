using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>
/// 런타임 조립 빌더. 전송 계층/저장소/시계/콜백 핸들러를 교체 가능하게 주입한다.
/// </summary>
public sealed class RuntimeBuilder
{
    private readonly MiddlewareSpec _spec;
    private IRuntimeTransport? _transport;
    private RuntimeOptions _options = new();
    private ICallbackHandler? _callbackHandler;
    private IClock _clock = SystemClock.Instance;
    private IIdempotencyStore<RuntimeResponse>? _outboundStore;
    private IIdempotencyStore<CallbackOutcome>? _callbackStore;

    public RuntimeBuilder(MiddlewareSpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
    }

    public RuntimeBuilder UseTransport(IRuntimeTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        return this;
    }

    public RuntimeBuilder UseOptions(RuntimeOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    public RuntimeBuilder UseCallbackHandler(ICallbackHandler handler)
    {
        _callbackHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        return this;
    }

    public RuntimeBuilder UseCallbackHandler(
        Func<CallbackContext, CancellationToken, Task<CallbackResponse>> handler)
    {
        _callbackHandler = new DelegateCallbackHandler(handler);
        return this;
    }

    public RuntimeBuilder UseClock(IClock clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        return this;
    }

    public RuntimeBuilder UseOutboundStore(IIdempotencyStore<RuntimeResponse> store)
    {
        _outboundStore = store ?? throw new ArgumentNullException(nameof(store));
        return this;
    }

    public RuntimeBuilder UseCallbackStore(IIdempotencyStore<CallbackOutcome> store)
    {
        _callbackStore = store ?? throw new ArgumentNullException(nameof(store));
        return this;
    }

    public MiddlewareRuntime Build()
    {
        if (_transport is null)
            throw new InvalidOperationException("전송 계층이 필요합니다. UseTransport(...)를 호출하세요.");

        var outboundStore = _outboundStore
                            ?? new InMemoryIdempotencyStore<RuntimeResponse>(_options.IdempotencyRetention);
        var callbackStore = _callbackStore
                            ?? new InMemoryIdempotencyStore<CallbackOutcome>(_options.IdempotencyRetention);

        return new MiddlewareRuntime(
            _spec,
            _transport,
            _options,
            _callbackHandler,
            _clock,
            outboundStore,
            callbackStore);
    }
}
