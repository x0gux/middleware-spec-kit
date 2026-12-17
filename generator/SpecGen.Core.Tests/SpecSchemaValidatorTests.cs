using System.Text.Json;
using Xunit;

namespace SpecGen.Core.Tests;

/// <summary>
/// 스키마 구동 구조 검증기(SSOT) — tools/validate.mjs와 동일한 스키마 파일로
/// 동일한 실패 예제를 C#에서도 잡는지 검증한다. 구조 규칙의 단일 출처 증명.
/// </summary>
public class SpecSchemaValidatorTests
{
    private static readonly string RepoRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static JsonElement LoadSchema() =>
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(RepoRoot, "schema/middleware-spec.schema.json")));

    private static (JsonElement spec, JsonElement schema) Load(string relativePath)
    {
        var schema = LoadSchema();
        var spec = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(RepoRoot, relativePath)));
        return (spec, schema);
    }

    [Fact]
    public void TutorialSpec_Passes_SchemaValidation()
    {
        var (spec, schema) = Load("examples/tutorial.middleware-spec.json");
        Assert.Empty(SpecSchemaValidator.Validate(spec, schema));
    }

    [Fact]
    public void Schema_Uses_Only_Supported_Keywords()
    {
        // 스키마가 이 검증기의 지원 범위를 벗어나면 조용한 누락이 생긴다 — 0건이어야 함
        Assert.Empty(SpecSchemaValidator.UnsupportedKeywords(LoadSchema()));
    }

    [Theory]
    [InlineData("examples/invalid/invalid-missing-required.json", "필수 속성 \"systemName\" 누락")]
    [InlineData("examples/invalid/invalid-identifier.json", "pattern ^[A-Za-z][A-Za-z0-9]*$ 미일치")]
    [InlineData("examples/invalid/invalid-enum-method.json", "enum [\"GET\",\"POST\",\"PUT\",\"DELETE\"]에 없음")]
    [InlineData("examples/invalid/invalid-unknown-property.json", "정의되지 않은 속성 \"respoonseModel\"")]
    [InlineData("examples/invalid/invalid-timing-range.json", "50 < minimum(100)")]
    [InlineData("examples/invalid/invalid-port-format.json", "anyOf")]
    public void InvalidExamples_Are_Rejected_By_CSharp_SchemaValidator(string file, string expectedFragment)
    {
        // JS 검증기(validate.mjs)와 같은 스키마 파일, 같은 실패 예제 — SSOT 증명
        var (spec, schema) = Load(file);
        var errors = SpecSchemaValidator.Validate(spec, schema);

        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Contains(expectedFragment));
    }

    [Fact]
    public void NestedErrors_Report_Full_Path()
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("""
        {
          "type": "object",
          "properties": {
            "timing": { "type": "object", "properties": {
              "pollIntervalMs": { "type": "integer", "minimum": 100 } } }
          }
        }
        """);
        var spec = JsonSerializer.Deserialize<JsonElement>("""{ "timing": { "pollIntervalMs": 50 } }""");

        var errors = SpecSchemaValidator.Validate(spec, schema);
        Assert.Single(errors);
        Assert.Contains("$.timing.pollIntervalMs", errors[0]);
    }

    [Fact]
    public void AnyOf_PortOrRef_Rejects_Numeric_String()
    {
        var (spec, schema) = Load("examples/tutorial.middleware-spec.json");
        Assert.Empty(SpecSchemaValidator.Validate(spec, schema));

        // 포트를 숫자 문자열로 바꾸면 anyOf 위반 — JS 검증기와 동일 판정
        var broken = JsonSerializer.Deserialize<JsonElement>(
            JsonSerializer.Serialize(spec).Replace("\"port\":\"{amrServerPort}\"", "\"port\":\"8080\""));
        var errors = SpecSchemaValidator.Validate(broken, schema);
        Assert.Contains(errors, e => e.Contains("anyOf"));
    }
}
