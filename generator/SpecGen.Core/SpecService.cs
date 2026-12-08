using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpecGen.Core;

/// <summary>스펙 로드/저장/검증. 검증 규칙은 스키마의 하위집합 + 실무 품질 규칙(중복 등).</summary>
public static class SpecService
{
    private static readonly Regex IdPattern = new("^[A-Za-z][A-Za-z0-9]*$", RegexOptions.Compiled);
    private static readonly Regex PathPattern = new("^/", RegexOptions.Compiled);
    private static readonly Regex PortRefPattern = new("^\\{[A-Za-z][A-Za-z0-9_]*\\}$", RegexOptions.Compiled);
    private static readonly string[] HttpMethods = ["GET", "POST", "PUT", "DELETE"];
    private static readonly string[] ModelKinds = ["request", "response", "dto", "webSocket"];
    private static readonly string[] PropTypes = ["string", "int", "long", "double", "bool", "datetime", "object", "array", "enum"];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    public static MiddlewareSpec Load(string path)
    {
        var spec = JsonSerializer.Deserialize<MiddlewareSpec>(File.ReadAllText(path), JsonOpts)
                   ?? throw new InvalidDataException($"스펙 파싱 실패: {path}");
        return spec;
    }

    public static void Save(MiddlewareSpec spec, string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(spec, JsonOpts));
    }

    public sealed class ValidationResult
    {
        public List<string> Errors { get; } = [];
        public List<string> Warnings { get; } = [];
        public bool IsValid => Errors.Count == 0;
    }

    public static ValidationResult Validate(MiddlewareSpec spec)
    {
        var r = new ValidationResult();

        // ── meta ──
        if (string.IsNullOrWhiteSpace(spec.Meta.VendorName)) r.Errors.Add("meta.vendorName 누락");
        if (string.IsNullOrWhiteSpace(spec.Meta.SystemName)) r.Errors.Add("meta.systemName 누락");
        if (!spec.Meta.SpecDocVerified)
            r.Warnings.Add("meta.specDocVerified=false — 실기 트래픽 검증 전에는 배포 금지");

        // ── endpoints ──
        foreach (var ep in spec.Endpoints)
        {
            if (!IdPattern.IsMatch(ep.Id)) r.Errors.Add($"endpoints[{ep.Id}]: ID가 C# 식별자 규칙 미일치");
            if (!PathPattern.IsMatch(ep.Path)) r.Errors.Add($"endpoints[{ep.Id}]: 경로는 '/'로 시작해야 함 ({ep.Path})");
            if (!HttpMethods.Contains(ep.Method)) r.Errors.Add($"endpoints[{ep.Id}]: 지원하지 않는 HTTP 메서드 {ep.Method}");
            if (ep.Paged == true && string.IsNullOrWhiteSpace(ep.ResponseModel))
                r.Warnings.Add($"endpoints[{ep.Id}]: paged=true인데 responseModel 없음 — 페이징 누락 주의");
        }

        // ── callbacks ──
        foreach (var cb in spec.Callbacks)
        {
            if (!IdPattern.IsMatch(cb.Id)) r.Errors.Add($"callbacks[{cb.Id}]: ID가 C# 식별자 규칙 미일치");
            if (!PathPattern.IsMatch(cb.Path)) r.Errors.Add($"callbacks[{cb.Id}]: 경로는 '/'로 시작해야 함 ({cb.Path})");
            if (!HttpMethods.Contains(cb.Method)) r.Errors.Add($"callbacks[{cb.Id}]: 지원하지 않는 HTTP 메서드 {cb.Method}");
            if (string.IsNullOrWhiteSpace(cb.RequestModel)) r.Errors.Add($"callbacks[{cb.Id}]: requestModel 누락");
        }

        // ── pushChannels ──
        foreach (var pc in spec.PushChannels)
        {
            if (!IdPattern.IsMatch(pc.Id)) r.Errors.Add($"pushChannels[{pc.Id}]: ID가 C# 식별자 규칙 미일치");
            if (!PathPattern.IsMatch(pc.Path)) r.Errors.Add($"pushChannels[{pc.Id}]: 경로는 '/'로 시작해야 함 ({pc.Path})");
            if (string.IsNullOrWhiteSpace(pc.RequestPayload)) r.Errors.Add($"pushChannels[{pc.Id}]: requestPayload 누락");
        }

        // ── models ──
        var modelNames = spec.Models.Select(m => m.Name).ToHashSet();
        var enumNames = spec.Enums.Select(e => e.Name).ToHashSet();
        foreach (var m in spec.Models)
        {
            if (!IdPattern.IsMatch(m.Name)) r.Errors.Add($"models[{m.Name}]: 이름이 C# 식별자 규칙 미일치");
            if (!ModelKinds.Contains(m.Kind)) r.Errors.Add($"models[{m.Name}]: 지원하지 않는 kind {m.Kind}");
            if (m.Array == true && string.IsNullOrWhiteSpace(m.ModelRef))
                r.Errors.Add($"models[{m.Name}]: array=true인데 modelRef 없음");

            foreach (var p in m.Properties)
            {
                if (!IdPattern.IsMatch(p.Name)) r.Errors.Add($"models[{m.Name}].{p.Name}: 프로퍼티 이름이 식별자 규칙 미일치");
                if (!PropTypes.Contains(p.Type)) r.Errors.Add($"models[{m.Name}].{p.Name}: 지원하지 않는 타입 {p.Type}");
                if (p.Type == "enum" && (p.EnumRef is null || !enumNames.Contains(p.EnumRef)))
                    r.Errors.Add($"models[{m.Name}].{p.Name}: enumRef '{p.EnumRef}'가 enums에 없음");
                if (p.Type == "object" && p.ModelRef is { } mr && !modelNames.Contains(mr))
                    r.Errors.Add($"models[{m.Name}].{p.Name}: modelRef '{mr}'가 models에 없음");
                if (p.Type == "array" && p.ItemType == "object" && p.ModelRef is { } mr2 && !modelNames.Contains(mr2))
                    r.Errors.Add($"models[{m.Name}].{p.Name}: modelRef '{mr2}'가 models에 없음");
            }
        }

        // ── enums ──
        foreach (var en in spec.Enums)
        {
            if (!IdPattern.IsMatch(en.Name)) r.Errors.Add($"enums[{en.Name}]: 이름이 C# 식별자 규칙 미일치");
            if (en.Values.Count == 0) r.Errors.Add($"enums[{en.Name}]: 값이 비어 있음");
        }

        // ── stateMapping: '*'는 최대 1개 ──
        var fallbacks = spec.StateMapping.Count(s => s.From == "*");
        if (fallbacks > 1) r.Errors.Add("stateMapping: '*' 폴백 항목이 2개 이상");

        // ── 중복 검사 ──
        foreach (var g in spec.Endpoints.Concat<EndpointDef>(spec.Callbacks.Select(c => new EndpointDef
                     { Id = c.Id, Method = c.Method, Path = c.Path })).GroupBy(x => x.Path).Where(g => g.Count() > 1))
            r.Warnings.Add($"중복 경로: {g.Key} → {string.Join(", ", g.Select(x => x.Id))}");

        foreach (var g in spec.Endpoints.GroupBy(e => e.Id).Where(g => g.Count() > 1))
            r.Errors.Add($"endpoints: 중복 ID {g.Key}");
        foreach (var g in spec.Callbacks.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            r.Errors.Add($"callbacks: 중복 ID {g.Key}");
        foreach (var g in spec.Models.GroupBy(m => m.Name).Where(g => g.Count() > 1))
            r.Errors.Add($"models: 중복 이름 {g.Key}");
        foreach (var g in spec.Enums.GroupBy(e => e.Name).Where(g => g.Count() > 1))
            r.Errors.Add($"enums: 중복 이름 {g.Key}");

        // ── timing 최소값 ──
        if (spec.Timing is { } t)
        {
            if (t.PollIntervalMs is < 100) r.Errors.Add("timing.pollIntervalMs ≥ 100 필요");
            if (t.IoPollIntervalMs is < 10) r.Errors.Add("timing.ioPollIntervalMs ≥ 10 필요");
            if (t.HeartbeatTimeoutCount is < 1) r.Errors.Add("timing.heartbeatTimeoutCount ≥ 1 필요");
        }

        // ── 채널 포트 형식 (스키마 portOrRef anyOf와 정렬: 정수 또는 {설정키} 문자열만) ──
        if (spec.Channels?.RestListener?.Port is string s && !PortRefPattern.IsMatch(s))
            r.Errors.Add($"channels.restListener.port: '{s}'는 포트 번호 또는 {{설정키}} 형식이어야 함");

        return r;
    }
}
