using SpecGen.Core;

// ── SpecGen CLI: middleware-spec.json → 미들웨어 골격 코드 생성 ──
// 사용법: dotnet run -- <spec.json> <출력디렉터리> [--skip-validate] [--with-mock]
//   --with-mock : 상위 ACS/MES Mock 시뮬레이터(MockHost)를 함께 생성 (update_1.md §1)

if (args.Length < 2)
{
    Console.Error.WriteLine("사용법: dotnet run -- <spec.json> <출력디렉터리> [--skip-validate] [--with-mock]");
    return 2;
}

var specPath = args[0];
var outDir = args[1];
var skipValidate = args.Contains("--skip-validate");
var withMock = args.Contains("--with-mock");

var spec = SpecService.Load(specPath);
Console.WriteLine($"스펙 로드: {specPath} (벤더={spec.Meta.VendorName}, 시스템={spec.Meta.SystemName})");

if (!skipValidate)
{
    var vr = SpecService.Validate(spec);
    foreach (var e in vr.Errors)   Console.WriteLine($"  ✗ {e}");
    foreach (var w in vr.Warnings) Console.WriteLine($"  ⚠ {w}");
    if (!vr.IsValid)
    {
        Console.Error.WriteLine($"검증 실패 ({vr.Errors.Count}개 오류) — --skip-validate로 강제 가능");
        return 1;
    }
    Console.WriteLine($"검증 통과 (경고 {vr.Warnings.Count}개)");
}

var result = CodeGenerator.Generate(spec, outDir, new CodeGenerator.GenerateOptions { WithMock = withMock });
foreach (var w in result.Warnings) Console.WriteLine($"  ⚠ {w}");
foreach (var f in result.WrittenFiles) Console.WriteLine($"  ✓ {f}");

Console.WriteLine($"\n생성 완료: {result.FilesWritten}개 파일 → {outDir}");
return 0;
