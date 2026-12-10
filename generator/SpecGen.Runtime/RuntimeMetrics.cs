namespace SpecGen.Runtime;

/// <summary>런타임 계측. Interlocked로 증가시켜 동시 호출에서도 정확한 스냅샷을 제공한다.</summary>
internal sealed class RuntimeMetrics
{
    private long _outboundRequests;
    private long _outboundSucceeded;
    private long _outboundFailed;
    private long _outboundRetries;
    private long _outboundTimeouts;
    private long _outboundIdempotentHits;
    private long _callbackRequests;
    private long _callbackSucceeded;
    private long _callbackFailed;
    private long _callbackDuplicates;

    public void OutboundRequest() => Interlocked.Increment(ref _outboundRequests);
    public void OutboundSuccess() => Interlocked.Increment(ref _outboundSucceeded);
    public void OutboundFailure() => Interlocked.Increment(ref _outboundFailed);
    public void OutboundRetry() => Interlocked.Increment(ref _outboundRetries);
    public void OutboundTimeout() => Interlocked.Increment(ref _outboundTimeouts);
    public void OutboundIdempotentHit() => Interlocked.Increment(ref _outboundIdempotentHits);
    public void CallbackRequest() => Interlocked.Increment(ref _callbackRequests);
    public void CallbackSuccess() => Interlocked.Increment(ref _callbackSucceeded);
    public void CallbackFailure() => Interlocked.Increment(ref _callbackFailed);
    public void CallbackDuplicate() => Interlocked.Increment(ref _callbackDuplicates);

    public RuntimeMetricsSnapshot Snapshot() => new(
        Interlocked.Read(ref _outboundRequests),
        Interlocked.Read(ref _outboundSucceeded),
        Interlocked.Read(ref _outboundFailed),
        Interlocked.Read(ref _outboundRetries),
        Interlocked.Read(ref _outboundTimeouts),
        Interlocked.Read(ref _outboundIdempotentHits),
        Interlocked.Read(ref _callbackRequests),
        Interlocked.Read(ref _callbackSucceeded),
        Interlocked.Read(ref _callbackFailed),
        Interlocked.Read(ref _callbackDuplicates));
}
