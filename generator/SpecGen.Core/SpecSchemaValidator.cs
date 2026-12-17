using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpecGen.Core;

/// <summary>
/// 스키마 구동 구조 검증기 — tools/validate.mjs와 동일한 JSON Schema 하위집합을 C#에서 수행한다.
/// 스키마 파일(schema/middleware-spec.schema.json)이 구조 규칙의 단일 출처(SSOT)가 되고,
/// SpecService의 의미 규칙(참조 무결성·중복 등)은 이 위에서 동작한다.
/// </summary>
public static partial class SpecSchemaValidator
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex IdentifierRegex();

    private static readonly HashSet<string> SupportedKeywords = new([
        "$schema", "$id", "$ref", "title", "description", "default", "examples",
        "type", "required", "properties", "additionalProperties",
        "items", "enum", "const", "pattern",
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf",
        "minLength", "maxLength", "minItems", "maxItems", "uniqueItems",
        "anyOf", "oneOf", "allOf", "$defs",
    ]);

    /// <summary>스키마가 사용하지만 이 검증기가 지원하지 않는 키워드 목록 (조용한 누락 방지).</summary>
    public static List<string> UnsupportedKeywords(JsonElement schema) => UnsupportedKeywords(schema, "#");

    private static List<string> UnsupportedKeywords(JsonElement node, string path)
    {
        var found = new List<string>();
        if (node.ValueKind != JsonValueKind.Object) return found;

        if (path == "#.$defs")
        {
            foreach (var def in node.EnumerateObject())
                found.AddRange(UnsupportedKeywords(def.Value, $"{path}.{def.Name}"));
            return found;
        }

        foreach (var prop in node.EnumerateObject())
        {
            if (prop.Name == "properties")
            {
                foreach (var sub in prop.Value.EnumerateObject())
                    found.AddRange(UnsupportedKeywords(sub.Value, $"{path}.{sub.Name}"));
                continue;
            }
            if (!SupportedKeywords.Contains(prop.Name))
            {
                found.Add($"{prop.Name}({path})");
                continue;
            }
            if (prop.Name is "$defs")
                found.AddRange(UnsupportedKeywords(prop.Value, $"{path}.$defs"));
            else if (prop.Name is "items" or "additionalProperties" or "anyOf" or "oneOf" or "allOf")
            {
                if (prop.Name == "items" && prop.Value.ValueKind == JsonValueKind.Object)
                    found.AddRange(UnsupportedKeywords(prop.Value, $"{path}.{prop.Name}"));
                else if (prop.Name == "additionalProperties" && prop.Value.ValueKind == JsonValueKind.Object)
                    found.AddRange(UnsupportedKeywords(prop.Value, $"{path}.{prop.Name}"));
                else if (prop.Value.ValueKind == JsonValueKind.Array)
                    foreach (var sub in prop.Value.EnumerateArray())
                        found.AddRange(UnsupportedKeywords(sub, $"{path}.{prop.Name}[]"));
            }
        }
        return found;
    }

    /// <summary>스펙(data)을 스키마에 대해 검증한다 — validate.mjs와 동일한 메시지 형식. $ref 해석 루트는 스키마.</summary>
    public static List<string> Validate(JsonElement data, JsonElement schema) => Validate(data, schema, "$", schema);

    /// <summary>부분 요소를 특정 스키마 노드에 대해 검증한다 (하위 스키마 검증용).</summary>
    public static List<string> Validate(JsonElement data, JsonElement schema, string path)
        => Validate(data, schema, path, schema);

    private static List<string> Validate(JsonElement data, JsonElement schema, string path, JsonElement root)
    {
        var errors = new List<string>();

        if (schema.ValueKind != JsonValueKind.Object) return errors;

        if (schema.TryGetProperty("$ref", out var refProp))
        {
            var reference = refProp.GetString()!;
            if (!reference.StartsWith("#/"))
            {
                errors.Add($"{path}: 지원하지 않는 $ref: {reference} (로컬 참조만 지원)");
                return errors;
            }
            var target = ResolveRef(root, reference);
            if (target is null)
            {
                // $ref 해석 실패를 조용히 통과시키지 않는다 — 검증 누락을 오류로 보고
                errors.Add($"{path}: $ref 해석 실패: {reference}");
                return errors;
            }
            return Validate(data, target.Value, path, root);
        }

        // enum / const
        if (schema.TryGetProperty("enum", out var enumProp))
        {
            var match = false;
            foreach (var option in enumProp.EnumerateArray())
                if (JsonElementEquals(option, data)) { match = true; break; }
            if (!match)
                errors.Add($"{path}: 값 {ToJson(data)}이(가) enum {ToJson(enumProp)}에 없음");
        }
        if (schema.TryGetProperty("const", out var constProp) && !JsonElementEquals(constProp, data))
            errors.Add($"{path}: 값 {ToJson(data)}이(가) const {ToJson(constProp)}와 불일치");

        // type
        if (schema.TryGetProperty("type", out var typeProp))
        {
            var expected = typeProp.ValueKind == JsonValueKind.Array
                ? typeProp.EnumerateArray().Select(t => t.GetString()).ToArray()
                : [typeProp.GetString()];
            var actual = TypeOf(data);
            if (!expected.Contains(actual) && !(data.ValueKind == JsonValueKind.Null && expected.Contains("null")))
            {
                errors.Add($"{path}: 타입 불일치 — 기대 {string.Join("|", expected)}, 실제 {actual}");
                return errors;
            }
        }

        // 결합 키워드 — 분기 오류 누수 방지
        if (schema.TryGetProperty("anyOf", out var anyOf))
        {
            var passes = anyOf.EnumerateArray().Any(branch => Validate(data, branch, path, root).Count == 0);
            if (!passes)
                errors.Add($"{path}: anyOf 분기 중 어느 것도 만족하지 않음");
        }
        if (schema.TryGetProperty("oneOf", out var oneOf))
        {
            var matched = oneOf.EnumerateArray().Count(branch => Validate(data, branch, path, root).Count == 0);
            if (matched != 1)
                errors.Add($"{path}: oneOf 분기 중 {matched}개 일치 (정확히 1개 필요)");
        }
        if (schema.TryGetProperty("allOf", out var allOf))
        {
            var i = 0;
            foreach (var branch in allOf.EnumerateArray())
            {
                var branchErrors = Validate(data, branch, path, root);
                if (branchErrors.Count > 0)
                    errors.Add($"{path}: allOf[{i}] 미만족 — {branchErrors[0]}");
                i++;
            }
        }

        // 수치
        if (data.ValueKind is JsonValueKind.Number)
        {
            var number = data.GetDouble();
            if (schema.TryGetProperty("minimum", out var min) && number < min.GetDouble())
                errors.Add($"{path}: {ToJson(data)} < minimum({min.GetDouble()})");
            if (schema.TryGetProperty("maximum", out var max) && number > max.GetDouble())
                errors.Add($"{path}: {ToJson(data)} > maximum({max.GetDouble()})");
            if (schema.TryGetProperty("exclusiveMinimum", out var exMin) && number <= exMin.GetDouble())
                errors.Add($"{path}: {number} <= exclusiveMinimum({exMin.GetDouble()})");
            if (schema.TryGetProperty("exclusiveMaximum", out var exMax) && number >= exMax.GetDouble())
                errors.Add($"{path}: {number} >= exclusiveMaximum({exMax.GetDouble()})");
            if (schema.TryGetProperty("multipleOf", out var mul) && number % mul.GetDouble() != 0)
                errors.Add($"{path}: {number}은(는) multipleOf({mul.GetDouble()})의 배수가 아님");
        }

        // 문자열
        if (data.ValueKind == JsonValueKind.String)
        {
            var text = data.GetString()!;
            if (schema.TryGetProperty("minLength", out var minLen) && text.Length < minLen.GetInt32())
                errors.Add($"{path}: 길이 {text.Length} < minLength({minLen.GetInt32()})");
            if (schema.TryGetProperty("maxLength", out var maxLen) && text.Length > maxLen.GetInt32())
                errors.Add($"{path}: 길이 {text.Length} > maxLength({maxLen.GetInt32()})");
            if (schema.TryGetProperty("pattern", out var pat) && !Regex.IsMatch(text, pat.GetString()!))
                errors.Add($"{path}: \"{text}\"이(가) pattern {pat.GetString()} 미일치");
        }

        // 배열
        if (data.ValueKind == JsonValueKind.Array)
        {
            var items = data.EnumerateArray().ToArray();
            if (schema.TryGetProperty("minItems", out var minItems) && items.Length < minItems.GetInt32())
                errors.Add($"{path}: 항목 {items.Length}개 < minItems({minItems.GetInt32()})");
            if (schema.TryGetProperty("maxItems", out var maxItems) && items.Length > maxItems.GetInt32())
                errors.Add($"{path}: 항목 {items.Length}개 > maxItems({maxItems.GetInt32()})");
            if (schema.TryGetProperty("uniqueItems", out var uniq) && uniq.GetBoolean()
                && items.Select(ToJson).Distinct().Count() != items.Length)
                errors.Add($"{path}: uniqueItems 위반 — 중복 항목 존재");
            if (schema.TryGetProperty("items", out var itemSchema) && itemSchema.ValueKind == JsonValueKind.Object)
                for (var i = 0; i < items.Length; i++)
                    errors.AddRange(Validate(items[i], itemSchema, $"{path}[{i}]", root));
        }

        // 객체
        if (data.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var requiredProp))
                foreach (var req in requiredProp.EnumerateArray())
                    if (!data.TryGetProperty(req.GetString()!, out _))
                        errors.Add($"{path}: 필수 속성 \"{req.GetString()}\" 누락");

            var knownProps = schema.TryGetProperty("properties", out var propertiesProp)
                ? propertiesProp.EnumerateObject().ToDictionary(p => p.Name, p => p.Value)
                : new Dictionary<string, JsonElement>();

            if (knownProps.Count > 0)
                foreach (var prop in data.EnumerateObject())
                    if (knownProps.TryGetValue(prop.Name, out var sub))
                        errors.AddRange(Validate(prop.Value, sub, $"{path}.{prop.Name}", root));

            if (schema.TryGetProperty("additionalProperties", out var additional))
            {
                if (additional.ValueKind == JsonValueKind.False)
                {
                    foreach (var extraFalse in data.EnumerateObject())
                    {
                        if (!knownProps.ContainsKey(extraFalse.Name))
                            errors.Add($"{path}: 정의되지 않은 속성 \"{extraFalse.Name}\" (additionalProperties=false)");
                    }
                }
                else if (additional.ValueKind == JsonValueKind.Object)
                {
                    foreach (var extraSchema in data.EnumerateObject())
                    {
                        if (!knownProps.ContainsKey(extraSchema.Name))
                            errors.AddRange(Validate(extraSchema.Value, additional, $"{path}.{extraSchema.Name}", root));
                    }
                }
            }
        }

        return errors;
    }

    private static JsonElement? ResolveRef(JsonElement root, string reference)
    {
        var node = root;
        foreach (var segment in reference[2..].Split('/'))
        {
            var key = segment.Replace("~1", "/").Replace("~0", "~");
            JsonElement next = default;
            var found = node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out next);
            Console.Error.WriteLine($"[dbg] rootKind={root.ValueKind} nodeKind={node.ValueKind} key={key} found={found} nextKind={(found ? next.ValueKind.ToString() : "-")}");
            if (!found)
                return null;
            node = next; // 해석 실패 — 호출부가 오류로 보고 (조용한 누락 방지)
        }
        return node;
    }

    private static string TypeOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object  => "object",
        JsonValueKind.Array   => "array",
        JsonValueKind.String  => "string",
        JsonValueKind.Number  => value.TryGetInt64(out _) ? "integer" : "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null    => "null",
        _                     => "undefined",
    };

    private static bool JsonElementEquals(JsonElement a, JsonElement b) => ToJson(a) == ToJson(b);

    private static string ToJson(JsonElement value) =>
        JsonSerializer.Serialize(value, CompactJson.Options);

    internal static class CompactJson
    {
        public static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
    }
}
