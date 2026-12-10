using SpecGen.Core;

namespace SpecGen.Runtime;

/// <summary>
/// 스펙의 조회 계약. 런타임은 문자열 ID를 직접 쓰지 않고 이 클래스를 통해
/// 엔드포인트/콜백/상태 매핑을 해석한다. (스펙 = 단일 출처)
/// </summary>
public sealed class SpecContract
{
    private readonly Dictionary<string, EndpointDef> _endpointsById;
    private readonly Dictionary<string, CallbackDef> _callbacksById;
    private readonly Dictionary<string, EndpointDef> _endpointsByRoute;

    public SpecContract(MiddlewareSpec spec)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _endpointsById = spec.Endpoints
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _callbacksById = spec.Callbacks
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _endpointsByRoute = spec.Endpoints
            .GroupBy(e => RouteKey(e.Method, e.Path), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    public MiddlewareSpec Spec { get; }

    public IReadOnlyCollection<string> EndpointIds => _endpointsById.Keys;

    public IReadOnlyCollection<string> CallbackIds => _callbacksById.Keys;

    public EndpointDef GetEndpoint(string endpointId) =>
        _endpointsById.TryGetValue(endpointId, out var endpoint)
            ? endpoint
            : throw new UnknownEndpointException(endpointId);

    public CallbackDef GetCallback(string callbackId) =>
        _callbacksById.TryGetValue(callbackId, out var callback)
            ? callback
            : throw new UnknownCallbackException(callbackId);

    public bool TryGetEndpointByRoute(string method, string path, out EndpointDef endpoint)
    {
        if (_endpointsByRoute.TryGetValue(RouteKey(method, path), out var found))
        {
            endpoint = found;
            return true;
        }

        endpoint = null!;
        return false;
    }

    /// <summary>stateMapping 해석 — 정확한 from 우선, 없으면 '*' 폴백, 둘 다 없으면 원문 유지.</summary>
    public string MapState(string entity, string from)
    {
        var entityKey = string.IsNullOrWhiteSpace(entity) ? "task" : entity;
        var candidates = Spec.StateMapping
            .Where(s => string.Equals(
                string.IsNullOrWhiteSpace(s.Entity) ? "task" : s.Entity,
                entityKey,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        var exact = candidates.FirstOrDefault(s => string.Equals(s.From, from, StringComparison.Ordinal));
        if (exact is not null) return exact.To;

        var fallback = candidates.FirstOrDefault(s => s.From == "*");
        return fallback?.To ?? from;
    }

    public bool IsChannelEnabled(string channel) => channel switch
    {
        "restClient" => Spec.Channels?.RestClient?.Enabled == true,
        "restListener" => Spec.Channels?.RestListener?.Enabled == true,
        "websocketClient" => Spec.Channels?.WebSocketClient?.Enabled == true,
        "mqtt" => Spec.Channels?.Mqtt?.Enabled == true,
        "amqp" => Spec.Channels?.Amqp?.Enabled == true,
        "opcua" => Spec.Channels?.Opcua?.Enabled == true,
        "modbus" => Spec.Channels?.Modbus?.Enabled == true,
        _ => false,
    };

    private static string RouteKey(string method, string path) => $"{method.ToUpperInvariant()} {path}";
}
