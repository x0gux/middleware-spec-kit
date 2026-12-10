using SpecGen.Runtime.Conformance;
using Xunit;

namespace SpecGen.Runtime.Tests;

public class RuntimeConformanceTests
{
    [Fact]
    public async Task TutorialRuntime_Passes_ConformanceSuite()
    {
        var report = await RuntimeConformanceSuite.RunAsync(TestHarness.Create, CancellationToken.None);

        Assert.True(report.AllPassed, report.ToString());
        Assert.Equal(13, report.Checks.Count);
    }
}
