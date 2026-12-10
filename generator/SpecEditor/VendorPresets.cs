namespace SpecEditor;

/// <summary>
/// 가상 벤더 SampleBot의 기본값 프리셋.
/// 타이밍은 스펙 킷의 운영 교훈 값(하트비트 3s, 타임아웃 3회, 재연결 3s,
/// HTTP 5s, 폴링 2s, 페이지 200)을 공용 사용.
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
    public static readonly string[] KnownVendors = ["SampleBot"];

    public static readonly IReadOnlyDictionary<string, Preset> Map = new Dictionary<string, Preset>
    {
        ["SampleBot"] = new("SampleBot ACS", "SampleBot API v1.0", "SampleBot_Middleware", "Middleware", "SAMPLEBOT_Logo.png",
            3000, 3, 3000, 5, 2000, 200),
    };
}
