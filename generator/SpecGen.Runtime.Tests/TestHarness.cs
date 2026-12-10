using SpecGen.Core;
using SpecGen.Runtime.Conformance;

namespace SpecGen.Runtime.Tests;

internal static class TestHarness
{
    public static string RepoRoot { get; } = FindRepoRoot();

    public static MiddlewareSpec TutorialSpec() =>
        SpecService.Load(Path.Combine(RepoRoot, "examples", "tutorial.middleware-spec.json"));

    public static RuntimeOptions CreateOptions() => new()
    {
        RetryPolicy = new RetryPolicy
        {
            MaxAttempts = 3,
            BaseDelay = TimeSpan.FromMilliseconds(1),
            MaxDelay = TimeSpan.FromMilliseconds(5),
        },
        DefaultTimeout = TimeSpan.FromMilliseconds(100),
    };

    public static ConformanceHarness Create()
    {
        var spec = TutorialSpec();
        var transport = new InMemoryTransport();
        var options = CreateOptions();
        var runtime = new RuntimeBuilder(spec)
            .UseTransport(transport)
            .UseOptions(options)
            .Build();

        return new ConformanceHarness(runtime, transport, spec, options);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "examples", "tutorial.middleware-spec.json")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new InvalidOperationException("예제 스펙을 찾을 수 없습니다. 테스트 실행 디렉터리를 확인하세요.");
    }
}
