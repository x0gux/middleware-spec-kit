namespace SpecEditor;

/// <summary>
/// 4개 벤더(Tusk/KUKA/Omron/Dambach)의 검증된 기본값 프리셋.
/// Tusk/KUKA는 저장소 예제 스펙에서 추출한 실제 값, Omron/Dambach는
/// 명명 규칙을 따르는 값. 타이밍은 스펙 킷의 운영 교훈 값(하트비트 3s,
/// 타임아웃 3회, 재연결 3s, HTTP 5s, 폴링 2s, 페이지 200)을 공용 사용.
/// </summary>
public static class VendorPresets
{
    public sealed record Preset(
        string SystemName,
        string? SpecDoc,
        string ProjectName,
        string RootNamespace,
        string LogoFile,
        int? HeartbeatIntervalMs,
        int? HeartbeatTimeoutCount,
        int? ReconnectDelayMs,
        int? HttpTimeoutSeconds,
        int? PollIntervalMs,
        int? PageQuerySize);

    /// <summary>프리셋이 있는 알려진 벤더 — 편집기 드롭다운에 표시됨.</summary>
    public static readonly string[] KnownVendors = ["Tusk", "KUKA", "Omron", "Dambach"];

    public static readonly IReadOnlyDictionary<string, Preset> Map = new Dictionary<string, Preset>
    {
        ["Tusk"] = new("Tusk ACS (Lothar)", "Lothar API v5.8", "Tusk_Middleware", "Middleware", "TUSK_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
        ["KUKA"] = new("K-MReS", "K-MReS REST API", "Kuka_Middleware", "Middleware", "KUKA_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
        ["Omron"] = new("Omron ACS", null, "Omron_Middleware", "Middleware", "OMRON_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
        ["Dambach"] = new("Dambach ACS", null, "Dambach_Middleware", "Middleware", "DAMBACH_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
    };
}
