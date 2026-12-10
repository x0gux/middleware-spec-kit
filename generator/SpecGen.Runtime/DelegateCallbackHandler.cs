namespace SpecGen.Runtime;

/// <summary>람다 기반 콜백 핸들러 어댑터.</summary>
public sealed class DelegateCallbackHandler(
    Func<CallbackContext, CancellationToken, Task<CallbackResponse>> handler)
    : ICallbackHandler
{
    private readonly Func<CallbackContext, CancellationToken, Task<CallbackResponse>> _handler =
        handler ?? throw new ArgumentNullException(nameof(handler));

    public Task<CallbackResponse> HandleAsync(CallbackContext context, CancellationToken ct = default) =>
        _handler(context, ct);
}
