using System.Collections.ObjectModel;
using System.Text.Json;
using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>런타임 생명주기 상태.</summary>
public enum RuntimeState
{
    Created,
    Starting,
    Running,
    Stopping,
    Stopped,
    Faulted,
}

/// <summary>실패 분류 — 재시도 여부를 결정하는 기준.</summary>
public enum RuntimeFailureKind
{
    /// <summary>네트워크 단절, 5xx, 429 등 재시도 가능한 실패.</summary>
    Transient,

    /// <summary>4xx, 계약 위반 등 재시도해도 결과가 같은 실패.</summary>
    Permanent,

    /// <summary>응답 시간 초과.</summary>
    Timeout,

    /// <summary>전송 계층이 감지한 프로토콜 오류.</summary>
    Protocol,
}

/// <summary>멱등 저장소에서 키 선점을 시도한 결과.</summary>
public enum IdempotencyBeginResult
{
    Started,
    Completed,
    InFlight,
}

/// <summary>MW → 상대 시스템으로 나가는 요청. 재시도 시에도 동일 인스턴스를 재사용한다.</summary>
public sealed record RuntimeRequest(
    string EndpointId,
    string Method,
    string Path,
    JsonElement? Body,
    IReadOnlyDictionary<string, string> Headers,
    string CorrelationId,
    string? IdempotencyKey,
    TimeSpan Timeout);

/// <summary>상대 시스템의 응답. HTTP 상태를 그대로 보존하므로 호출자가 정책을 결정할 수 있다.</summary>
public sealed record RuntimeResponse(
    int StatusCode,
    JsonElement? Body = null,
    IReadOnlyDictionary<string, string>? Headers = null)
{
    public static IReadOnlyDictionary<string, string> EmptyHeaders { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public IReadOnlyDictionary<string, string> HeadersOrEmpty => Headers ?? EmptyHeaders;

    public static RuntimeResponse Ok(object? body = null) => new(200, RuntimeJson.ToElement(body), EmptyHeaders);
}

/// <summary>아웃바운드 호출 옵션. IdempotencyKey를 지정하면 동일 키 호출이 한 번만 전송된다.</summary>
public sealed record RuntimeCallOptions
{
    public string? IdempotencyKey { get; init; }
    public string? CorrelationId { get; init; }
    public TimeSpan? Timeout { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>인바운드 콜백 호출 옵션. IdempotencyKey는 중복 콜백 억제에 사용한다.</summary>
public sealed record CallbackCallOptions
{
    public string? IdempotencyKey { get; init; }
    public string? CorrelationId { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>콜백 핸들러에 전달되는 컨텍스트.</summary>
public sealed record CallbackContext(
    string CallbackId,
    string Method,
    string Path,
    JsonElement? Body,
    string CorrelationId,
    string? IdempotencyKey,
    IReadOnlyDictionary<string, string> Headers);

/// <summary>콜백 처리 결과. 스펙의 successResponse를 기본값으로 사용할 수 있다.</summary>
public sealed record CallbackResponse(
    int StatusCode = 200,
    object? Body = null,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>콜백 처리 후 상대 시스템에 돌려줄 결과.</summary>
public sealed record CallbackOutcome(
    string CallbackId,
    bool Completed,
    bool Duplicate,
    int StatusCode,
    JsonElement? Body,
    string? Error = null)
{
    public bool IsSuccess => Completed && StatusCode is >= 200 and < 300;
}

/// <summary>런타임 건강 상태. Transport까지 연결되어야 Healthy다.</summary>
public sealed record RuntimeHealth(
    RuntimeState State,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastTransitionAt,
    string? LastError,
    bool TransportConnected)
{
    public bool IsHealthy => State == RuntimeState.Running && TransportConnected;
}

/// <summary>런타임 누적 지표 스냅샷.</summary>
public sealed record RuntimeMetricsSnapshot(
    long OutboundRequests,
    long OutboundSucceeded,
    long OutboundFailed,
    long OutboundRetries,
    long OutboundTimeouts,
    long OutboundIdempotentHits,
    long CallbackRequests,
    long CallbackSucceeded,
    long CallbackFailed,
    long CallbackDuplicates);

/// <summary>런타임 동작 정책. 스펙의 timing 섹션과 별개로 실행 환경에서 조정한다.</summary>
public sealed record RuntimeOptions
{
    public RetryPolicy RetryPolicy { get; init; } = new();
    public TimeSpan? DefaultTimeout { get; init; }
    public bool ValidateSpecOnStart { get; init; } = true;
    public bool RequireSpecVerified { get; init; }
    public string CorrelationHeader { get; init; } = "X-Correlation-Id";
    public string IdempotencyHeader { get; init; } = "Idempotency-Key";
    public TimeSpan IdempotencyRetention { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>전송 계층 추상화. REST/WebSocket/MQTT/AMQP/OPC-UA/Modbus 어댑터가 구현한다.</summary>
public interface IRuntimeTransport
{
    string Name { get; }
    bool IsConnected { get; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<RuntimeResponse> SendAsync(RuntimeRequest request, CancellationToken ct = default);
}

/// <summary>스펙 기반 미들웨어 런타임의 공개 계약. 적합성 테스트도 이 인터페이스를 대상으로 한다.</summary>
public interface IMiddlewareRuntime
{
    SpecContract Contract { get; }
    RuntimeHealth Health { get; }
    RuntimeMetricsSnapshot Metrics { get; }

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    Task<RuntimeResponse> InvokeAsync(
        string endpointId,
        object? body = null,
        RuntimeCallOptions? options = null,
        CancellationToken ct = default);

    Task<CallbackOutcome> HandleCallbackAsync(
        string callbackId,
        object? body = null,
        CallbackCallOptions? options = null,
        CancellationToken ct = default);
}

/// <summary>콜백 비즈니스 로직 진입점. 미등록 시 스펙의 successResponse를 그대로 반환한다.</summary>
public interface ICallbackHandler
{
    Task<CallbackResponse> HandleAsync(CallbackContext context, CancellationToken ct = default);
}

/// <summary>테스트 가능한 시간 추상화.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken ct = default);
}

/// <summary>멱등 처리 저장소. 동일 키의 동시 실행을 InFlight로 차단한다.</summary>
public interface IIdempotencyStore<T>
{
    IdempotencyBeginResult TryBegin(string key, out T value);
    void Complete(string key, T value);
    void Abandon(string key);
}

/// <summary>JSON 본문 변환 헬퍼. JsonDocument는 수명 문제를 피하기 위해 Clone한다.</summary>
public static class RuntimeJson
{
    public static JsonElement? ToElement(object? value) => value switch
    {
        null => null,
        JsonElement element => element.ValueKind == JsonValueKind.Undefined ? null : element,
        JsonDocument document => document.RootElement.Clone(),
        _ => JsonSerializer.SerializeToElement(value),
    };
}
