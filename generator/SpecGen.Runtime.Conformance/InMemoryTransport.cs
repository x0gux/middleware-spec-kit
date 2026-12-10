using System.Text.Json;

namespace SpecGen.Runtime.Conformance;

/// <summary>
/// 적합성 테스트용 결정적 전송 계층.
/// 응답/예외를 큐에 넣어 재시도·타임아웃·영구 실패 시나리오를 재현한다.
/// </summary>
public sealed class InMemoryTransport : IRuntimeTransport
{
    private readonly object _gate = new();
    private readonly Queue<Func<RuntimeRequest, CancellationToken, Task<RuntimeResponse>>> _scripted = new();
    private readonly List<RuntimeRequest> _sent = [];

    public string Name => "in-memory";

    public bool IsConnected { get; private set; }

    public int ConnectCount { get; private set; }

    public int DisconnectCount { get; private set; }

    public IReadOnlyList<RuntimeRequest> SentRequests
    {
        get
        {
            lock (_gate) return _sent.ToArray();
        }
    }

    /// <summary>큐가 비었을 때 사용할 기본 응답. 지정하지 않으면 200 {ok:true}.</summary>
    public Func<RuntimeRequest, CancellationToken, Task<RuntimeResponse>>? DefaultHandler { get; set; }

    public void EnqueueResponse(int statusCode, object? body = null) =>
        EnqueueHandler((_, _) => Task.FromResult(
            new RuntimeResponse(statusCode, RuntimeJson.ToElement(body), RuntimeResponse.EmptyHeaders)));

    public void EnqueueException(Exception exception) =>
        EnqueueHandler((_, _) => Task.FromException<RuntimeResponse>(exception));

    public void EnqueueHandler(Func<RuntimeRequest, CancellationToken, Task<RuntimeResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _scripted.Enqueue(handler);
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        IsConnected = true;
        ConnectCount++;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        IsConnected = false;
        DisconnectCount++;
        return Task.CompletedTask;
    }

    public Task<RuntimeResponse> SendAsync(RuntimeRequest request, CancellationToken ct = default)
    {
        Func<RuntimeRequest, CancellationToken, Task<RuntimeResponse>>? handler;
        lock (_gate)
        {
            _sent.Add(request);
            handler = _scripted.Count > 0 ? _scripted.Dequeue() : null;
        }

        if (handler is not null) return handler(request, ct);
        if (DefaultHandler is not null) return DefaultHandler(request, ct);

        return Task.FromResult(RuntimeResponse.Ok(new { ok = true }));
    }

    /// <summary>테스트 사이 상태를 초기화한다.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _scripted.Clear();
            _sent.Clear();
        }
        IsConnected = false;
        ConnectCount = 0;
        DisconnectCount = 0;
        DefaultHandler = null;
    }
}

/// <summary>적합성 키트가 런타임과 함께 제어하는 테스트 하네스.</summary>
public sealed record ConformanceHarness(
    IMiddlewareRuntime Runtime,
    InMemoryTransport Transport,
    SpecGen.Core.MiddlewareSpec Spec,
    RuntimeOptions Options);
