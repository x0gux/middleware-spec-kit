namespace SpecGen.Runtime;

/// <summary>지수 백오프 재시도 정책. 기본은 3회 시도, 100ms부터 2배씩 증가.</summary>
public sealed record RetryPolicy
{
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(5);
    public bool RetryOnTimeout { get; init; } = true;

    /// <summary>실패한 시도 번호(1부터) 다음에 기다릴 시간.</summary>
    public TimeSpan DelayFor(int failedAttempt)
    {
        if (failedAttempt < 1)
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), "시도 번호는 1 이상이어야 합니다.");

        var exponent = failedAttempt - 1;
        var milliseconds = BaseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, MaxDelay.TotalMilliseconds));
    }

    public bool CanRetry(int failedAttempt, RuntimeFailureKind failureKind)
    {
        if (failedAttempt >= MaxAttempts) return false;
        return failureKind switch
        {
            RuntimeFailureKind.Transient => true,
            RuntimeFailureKind.Timeout => RetryOnTimeout,
            _ => false,
        };
    }

    public void Validate()
    {
        if (MaxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(MaxAttempts), "MaxAttempts는 1 이상이어야 합니다.");
        if (BaseDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(BaseDelay), "BaseDelay는 0 이상이어야 합니다.");
        if (MaxDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MaxDelay), "MaxDelay는 0 이상이어야 합니다.");
    }
}
