namespace SpecEditor;

/// <summary>
/// 제조사별 기본값 프리셋 (확장 가능한 레지스트리).
///
/// SampleBot은 튜토리얼 예제 기준, Tusk/KUKA는 검증된 운영 기본값,
/// Omron/Dambach는 명명 규칙을 따르는 값. 타이밍은 스펙 킷의 운영 교훈 값
/// (하트비트 3s, 타임아웃 3회, 재연결 3s, HTTP 5s, 폴링 2s, 페이지 200)을 공용 사용.
///
/// 새 제조사를 추가하려면 이 파일에 항목 하나만 추가하면 된다 —
/// KnownVendors + Map에 등록하면 편집기 드롭다운에 자동 반영되고,
/// 기본 선택은 프리셋의 값을 채운다 (사용자가 수정한 값은 유지).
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

    /// <summary>프리셋이 있는 알려진 벤더 — 편집기 드롭다운에 표시됨. 새 벤더 추가 시 여기와 Map에 함께 등록.</summary>
    public static readonly string[] KnownVendors = ["SampleBot", "Tusk", "KUKA", "Omron", "Dambach"];

    public static readonly IReadOnlyDictionary<string, Preset> Map = new Dictionary<string, Preset>
    {
        ["SampleBot"] = new("SampleBot ACS", "SampleBot API v1.0", "SampleBot_Middleware", "Middleware", "SAMPLEBOT_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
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
