namespace SpecGen.Runtime;

/// <summary>스펙 검증 실패. 시작 전에 계약 오류를 차단한다.</summary>
public sealed class SpecValidationException : InvalidOperationException
{
    public SpecValidationException(IReadOnlyList<string> errors)
        : base("스펙 검증 실패: " + string.Join("; ", errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}

/// <summary>정의되지 않은 엔드포인트 ID 호출.</summary>
public sealed class UnknownEndpointException(string endpointId)
    : InvalidOperationException($"스펙에 없는 엔드포인트: {endpointId}")
{
    public string EndpointId { get; } = endpointId;
}

/// <summary>정의되지 않은 콜백 ID 수신.</summary>
public sealed class UnknownCallbackException(string callbackId)
    : InvalidOperationException($"스펙에 없는 콜백: {callbackId}")
{
    public string CallbackId { get; } = callbackId;
}

/// <summary>Running 상태가 아닐 때 호출.</summary>
public sealed class RuntimeNotStartedException(RuntimeState state)
    : InvalidOperationException($"런타임이 Running 상태가 아닙니다 (현재: {state})")
{
    public RuntimeState State { get; } = state;
}

/// <summary>전송 계층에서 분류된 실패. 프로토콜별 세부 예외가 파생할 수 있도록 개방.</summary>
public class RuntimeTransportException(
    RuntimeFailureKind kind,
    string message,
    Exception? inner = null)
    : Exception(message, inner)
{
    public RuntimeFailureKind Kind { get; } = kind;
}

/// <summary>재시도까지 모두 실패했을 때 호출자에게 전달되는 예외.</summary>
public sealed class RuntimeRequestException(
    string endpointId,
    RuntimeFailureKind failureKind,
    int attempts,
    string message,
    Exception? inner = null,
    RuntimeResponse? lastResponse = null)
    : Exception(message, inner)
{
    public string EndpointId { get; } = endpointId;
    public RuntimeFailureKind FailureKind { get; } = failureKind;
    public int Attempts { get; } = attempts;
    public RuntimeResponse? LastResponse { get; } = lastResponse;
}

/// <summary>동일 멱등 키가 이미 처리 중일 때.</summary>
public sealed class IdempotencyConflictException(string key)
    : InvalidOperationException($"동일 멱등 키가 처리 중입니다: {key}")
{
    public string Key { get; } = key;
}


