using System.Text.Json;
using SpecGen.Core;

// ── SpecGen CLI: middleware-spec.json → 미들웨어 골격 코드 생성 ──
// 사용법: dotnet run -- <spec.json> <출력디렉터리> [--skip-validate] [--with-mock] [--schema <경로>]
//   --with-mock    : 상위 ACS/MES Mock 시뮬레이터(MockHost)를 함께 생성 (update_1.md §1)
//   --schema <경로>: 스키마 구동 구조 검증(SSOT) — 스키마 파일을 구조 규칙의 단일 출처로 사용

if (args.Length < 2)
{
    Console.Error.WriteLine("사용법: dotnet run -- <spec.json> <출력디렉터리> [--skip-validate] [--with-mock] [--schema <경로>]");
    return 2;
}

var specPath = args[0];
var outDir = args[1];
var skipValidate = args.Contains("--skip-validate");
var withMock = args.Contains("--with-mock");
var schemaFlagIndex = Array.IndexOf(args, "--schema");
var schemaPath = schemaFlagIndex >= 0 && schemaFlagIndex + 1 < args.Length ? args[schemaFlagIndex + 1] : null;

var spec = SpecService.Load(specPath);
Console.WriteLine($"스펙 로드: {specPath} (벤더={spec.Meta.VendorName}, 시스템={spec.Meta.SystemName})");

if (!skipValidate)
{
    var vr = SpecService.Validate(spec);

    // 스키마 구동 구조 검증 (SSOT) — 스키마 파일 하나가 JS·C# 검증의 단일 출처
    if (schemaPath is not null)
    {
        var schema = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(schemaPath));
        var raw = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(specPath));
        var unsupported = SpecSchemaValidator.UnsupportedKeywords(schema);
        if (unsupported.Count > 0)
            Console.WriteLine($"  ⚠ 스키마의 미지원 키워드 {unsupported.Count}곳 — 구조 검증 누락 가능: {string.Join(", ", unsupported.Take(5))}…");
        vr.Errors.AddRange(SpecSchemaValidator.Validate(raw, schema));
    }

    foreach (var e in vr.Errors)   Console.WriteLine($"  ✗ {e}");
    foreach (var w in vr.Warnings) Console.WriteLine($"  ⚠ {w}");
    if (vr.Errors.Count > 0)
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
