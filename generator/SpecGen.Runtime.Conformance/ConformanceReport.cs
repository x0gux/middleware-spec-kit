using System.Text;

namespace SpecGen.Runtime.Conformance;

public sealed record ConformanceCheck(string Name, bool Passed, string? Detail = null);

/// <summary>적합성 실행 결과. 실패 상세를 그대로 보존해 CI 로그에서 원인을 바로 확인할 수 있다.</summary>
public sealed class ConformanceReport(
    string version,
    IReadOnlyList<ConformanceCheck> checks)
{
    public string Version { get; } = version;

    public IReadOnlyList<ConformanceCheck> Checks { get; } = checks;

    public int Passed => Checks.Count(c => c.Passed);

    public int Failed => Checks.Count(c => !c.Passed);

    public bool AllPassed => Failed == 0;

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Runtime conformance v{Version}: {Passed}/{Checks.Count} passed");

        foreach (var check in Checks)
        {
            sb.Append(check.Passed ? "PASS  " : "FAIL  ").Append(check.Name);
            if (!string.IsNullOrWhiteSpace(check.Detail)) sb.Append(" — ").Append(check.Detail);
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }
}
