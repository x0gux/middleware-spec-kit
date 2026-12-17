using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Scriban;
using Scriban.Runtime;

namespace SpecGen.Core;

/// <summary>스펙 → 미들웨어 골격 코드 생성. 템플릿은 어셈블리 임베디드 리소스.</summary>
public static class CodeGenerator
{
    private static readonly (string ResourceSuffix, string OutPath)[] BaseTemplates =
    [
        ("Endpoints.scriban",         "Middleware/Shared/Contracts/Endpoints.cs"),
        ("ApiEnums.scriban",          "Middleware/Shared/Contracts/ApiEnums.cs"),
        ("ApiRequestModels.scriban",  "Middleware/Shared/Contracts/ApiRequestModels.cs"),
        ("ApiResponseModels.scriban", "Middleware/Shared/Contracts/ApiResponseModels.cs"),
        ("ProcessLogic.scriban",      "Middleware/Application/ProcessLogic.cs"),
        ("Network.Json.scriban",      "Desktop/Files/Network.Json"),
        ("schema.sql.scriban",        "Database/schema.sql"),
        ("OutputReadme.scriban",      "README.generated.md"),
    ];

    private static readonly (string ResourceSuffix, string OutPath)[] MqttTemplates =
    [
        ("IMQTTPort.scriban",      "Middleware/Application/Ports/IOT/IMQTTPort.cs"),
        ("MQTTAdapter.scriban",    "Middleware/Communication/Adapters/IOT/MQTTAdapter.cs"),
        ("MQTTClient.scriban",     "Middleware/Communication/Infrastructure/IOT/MQTTClient.cs"),
    ];

    private static readonly (string ResourceSuffix, string OutPath)[] AmqpTemplates =
    [
        ("IAMQPPort.scriban",      "Middleware/Application/Ports/IOT/IAMQPPort.cs"),
        ("AMQPAdapter.scriban",    "Middleware/Communication/Adapters/IOT/AMQPAdapter.cs"),
        ("AMQPClient.scriban",     "Middleware/Communication/Infrastructure/IOT/AMQPClient.cs"),
    ];

    private static readonly (string ResourceSuffix, string OutPath)[] OpcuaTemplates =
    [
        ("IOpcuaPort.scriban",     "Middleware/Application/Ports/Plc/IOpcuaPort.cs"),
        ("OPCUAAdapter.scriban",   "Middleware/Communication/Adapters/Plc/OPCUAAdapter.cs"),
        ("OPCUAClient.scriban",    "Middleware/Communication/Infrastructure/Plc/OPCUAClient.cs"),
    ];

    private static readonly (string ResourceSuffix, string OutPath)[] ModbusTemplates =
    [
        ("IModbusPort.scriban",    "Middleware/Application/Ports/Plc/IModbusPort.cs"),
        ("MODBUSAdapter.scriban",  "Middleware/Communication/Adapters/Plc/MODBUSAdapter.cs"),
        ("MODBUSClient.scriban",   "Middleware/Communication/Infrastructure/Plc/MODBUSClient.cs"),
    ];

    private static readonly (string ResourceSuffix, string OutPath)[] MockTemplates =
    [
        ("MockHostProgram.scriban", "MockHost/Program.cs"),
        ("MockHostCsproj.scriban",  "MockHost/MockHost.csproj"),
    ];

    /// <summary>코드 생성 옵션 — WithMock이면 상위 ACS/MES Mock 시뮬레이터를 함께 출력 (update_1.md §1).</summary>
    public sealed class GenerateOptions
    {
        public bool WithMock { get; init; }
    }

    // REST client가 활성인 스펙만 생성 — SpecGen.Runtime을 실제로 참조하는 조립 계층.
    private static readonly (string ResourceSuffix, string OutPath)[] RuntimeTemplates =
    [
        ("GeneratedApiClient.scriban",          "Middleware/Hosting/GeneratedApiClient.cs"),
        ("ProcessLogicCallbackHandler.scriban", "Middleware/Hosting/ProcessLogicCallbackHandler.cs"),
        ("RuntimeHost.scriban",                 "Middleware/Hosting/RuntimeHost.cs"),
    ];

    public sealed class GenerationResult
    {
        public List<string> Warnings { get; } = [];
        public List<string> WrittenFiles { get; } = [];
        public int FilesWritten => WrittenFiles.Count;
    }

    public static GenerationResult Generate(MiddlewareSpec spec, string outputDir)
        => Generate(spec, outputDir, null);

    public static GenerationResult Generate(MiddlewareSpec spec, string outputDir, GenerateOptions? options)
    {
        var result = new GenerationResult();

        // ── 스펙 품질 검사(생성 전 경고) ──
        var allPaths = spec.Endpoints.Select(e => e.Path)
            .Concat(spec.Callbacks.Select(c => c.Path));
        foreach (var g in allPaths.GroupBy(p => p).Where(g => g.Count() > 1))
            result.Warnings.Add($"중복 경로: {g.Key} ({g.Count()}회)");

        // ── Network.Json 바인딩 데이터 ──
        var ch = spec.Channels;
        var net = new Dictionary<string, object?>
        {
            ["opcuaIP"]   = HostOf(ch?.Opcua?.Host),
            ["opcuaPort"] = PortOf(ch?.Opcua?.Port),
            ["modbusIP"]  = HostOf(ch?.Modbus?.Host),
            ["modbusPort"]= PortOf(ch?.Modbus?.Port),
            ["amrIP"]     = "",
            ["amrPort"]   = 0,
            ["amrServerPort"] = PortOf(ch?.RestListener?.Port),
            ["enterpriseClientIP"] = "",
            ["enterpriseClientPort"] = 0,
            ["enterpriseServerPort"] = 0,
            ["monitoringServerPort"] = 49000,
        };

        // ── 채널 게이팅 — 활성화된 채널의 Port/Adapter/Client만 생성 ──
        var templates = new List<(string ResourceSuffix, string OutPath)>(BaseTemplates);
        if (ch?.Mqtt?.Enabled == true)   templates.AddRange(MqttTemplates);
        if (ch?.Amqp?.Enabled == true)   templates.AddRange(AmqpTemplates);
        if (ch?.Opcua?.Enabled == true)  templates.AddRange(OpcuaTemplates);
        if (ch?.Modbus?.Enabled == true) templates.AddRange(ModbusTemplates);
        if (ch?.RestClient?.Enabled == true) templates.AddRange(RuntimeTemplates);
        if (options?.WithMock == true)
        {
            templates.AddRange(MockTemplates);
            result.Warnings.Add("MockHost가 생성되었습니다 — 실기 검증(specDocVerified)의 대체가 아니라 사전 시운전 도구입니다.");
        }

        if (ch?.RestClient?.Enabled == true
            && ch.RestListener?.Enabled == true
            && PortTextOf(ch.RestListener.Port) is string listenerPort
            && Regex.IsMatch(listenerPort, @"^\{.+\}$"))
        {
            result.Warnings.Add(
                $"restListener.port '{listenerPort}'는 런타임 바인딩입니다 — " +
                "RuntimeHostOptions.CallbackPort를 실제 포트로 설정하세요.");
        }

        var asm = Assembly.GetExecutingAssembly();
        var ctx = new TemplateContext { MemberRenamer = CamelCase };
        var globals = new ScriptObject { ["spec"] = spec, ["net"] = net };
        globals.Add("stateGroups", BuildStateSwitchGroups(spec));
        globals.Add("entryPoints", BuildEntryPoints(spec));
        globals.Add("mockLoginPath", MockLoginPath(spec));
        globals.Add("mockEndpoints", BuildMockDispatchers(spec));
        globals.Add("outputFiles", templates.Select(t => t.OutPath).ToList());
        globals.Import("cstype", new Func<PropertyDef, string>(CsType));
        globals.Import("csdefault", new Func<PropertyDef, string>(p => CsDefault(p, spec.Meta.RootNamespace ?? "Middleware")));
        ctx.PushGlobal(globals);

        foreach (var (suffix, outPath) in templates)
        {
            var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.Ordinal));
            if (name is null) { result.Warnings.Add($"템플릿 리소스 없음: {suffix}"); continue; }

            using var stream = asm.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var templateBytes = ms.ToArray();
            bool hasBom = templateBytes.Length >= 3
                          && templateBytes[0] == 0xEF && templateBytes[1] == 0xBB && templateBytes[2] == 0xBF;

            var source = Template.Parse(new StreamReader(new MemoryStream(templateBytes)).ReadToEnd(), suffix);
            if (source.HasErrors) throw new InvalidOperationException($"템플릿 오류 {suffix}: {source.Messages}");

            var fullPath = Path.Combine(outputDir, outPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            // 템플릿 원본의 BOM 유무를 그대로 재현 — 실제 브랜치 파일과 바이트 수준 일관 유지
            File.WriteAllText(fullPath, source.Render(ctx), new System.Text.UTF8Encoding(hasBom));
            result.WrittenFiles.Add(outPath);
        }

        return result;
    }

    /// <summary>stateMapping을 엔터티별 스위치 그룹으로 묶음 — ProcessLogic 템플릿용 (Scriban 그룹핑 대신 C#에서 수행).</summary>
    public sealed class StateSwitchGroup
    {
        public string Entity { get; init; } = "task";
        public List<StateMap> Named { get; init; } = [];
        public string? Fallback { get; init; }
    }

    /// <summary>요청 모델의 enum 프로퍼티 → 미션/결과 유형별 분기 뼈대 정보.</summary>
    public sealed class EnumBranchInfo
    {
        public string PropertyName { get; init; } = "";
        public List<string> Values { get; init; } = [];
    }

    /// <summary>ProcessLogic 시나리오 진입점 — callback(상대→MW) 또는 endpoint(MW→상대, 요청모델 있는 경우).</summary>
    public sealed class EntryPointInfo
    {
        public string Kind { get; init; } = "callback";   // callback | endpoint
        public string Id { get; init; } = "";
        public string Method { get; init; } = "";
        public string Path { get; init; } = "";
        public string? Description { get; init; }
        public string? RequestModel { get; init; }
        public string? SuccessLiteral { get; init; }
        public List<EnumBranchInfo> EnumBranches { get; init; } = [];
    }

    private static List<StateSwitchGroup> BuildStateSwitchGroups(MiddlewareSpec spec) =>
    [
        .. spec.StateMapping
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Entity) ? "task" : s.Entity)
            .Select(g => new StateSwitchGroup
            {
                Entity = g.Key,
                Named = [.. g.Where(s => s.From != "*")],
                Fallback = g.FirstOrDefault(s => s.From == "*")?.To,
            }),
    ];

    /// <summary>
    /// 시나리오 진입점 목록 — 콜백(항상) + 요청모델이 있는 엔드포인트.
    /// 요청 모델의 enum 프로퍼티를 유형별 분기 뼈대로 변환한다 (리포트 P2 "요청 기반 분기").
    /// </summary>
    private static List<EntryPointInfo> BuildEntryPoints(MiddlewareSpec spec)
    {
        var models = spec.Models.ToDictionary(m => m.Name, m => m);
        var enums = spec.Enums.ToDictionary(e => e.Name, e => e);

        List<EnumBranchInfo> BranchesOf(string? modelName)
        {
            if (modelName is null || !models.TryGetValue(modelName, out var model)) return [];
            return
            [
                .. model.Properties
                    .Where(p => p.Type == "enum" && p.EnumRef is not null && enums.ContainsKey(p.EnumRef))
                    .Select(p => new EnumBranchInfo
                    {
                        PropertyName = p.Name,
                        Values = [.. enums[p.EnumRef!].Values.Select(v => v.Name)],
                    }),
            ];
        }

        var result = new List<EntryPointInfo>();

        foreach (var cb in spec.Callbacks)
            result.Add(new EntryPointInfo
            {
                Kind = "callback",
                Id = cb.Id,
                Method = cb.Method,
                Path = cb.Path,
                Description = cb.Description,
                RequestModel = string.IsNullOrWhiteSpace(cb.RequestModel) ? "object" : cb.RequestModel,
                SuccessLiteral = cb.SuccessResponse is null ? null : ToCSharpLiteral(JsonSerializer.Serialize(cb.SuccessResponse)),
                EnumBranches = BranchesOf(cb.RequestModel),
            });

        foreach (var ep in spec.Endpoints)
        {
            if (string.IsNullOrWhiteSpace(ep.RequestModel)) continue; // 발신 전용 — 시나리오 진입점 아님
            result.Add(new EntryPointInfo
            {
                Kind = "endpoint",
                Id = ep.Id,
                Method = ep.Method,
                Path = ep.Path,
                Description = ep.Description,
                RequestModel = ep.RequestModel,
                EnumBranches = BranchesOf(ep.RequestModel),
            });
        }

        return result;
    }

    private static string ToCSharpLiteral(string s) =>
        "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>MockHost 로그인 라우트 경로 — loginSession 인증이면 loginPath, 아니면 null (라우트 미생성).</summary>
    private static string? MockLoginPath(MiddlewareSpec spec)
    {
        var auth = spec.Channels?.RestClient?.Auth;
        return auth?.Kind == "loginSession" && !string.IsNullOrWhiteSpace(auth.LoginPath)
            ? auth.LoginPath
            : null;
    }

    /// <summary>엔드포인트 명령 발송 트리거 정보 — HttpMethod의 Pascal-case 정적 속성명 포함.</summary>
    public sealed class MockDispatchEndpoint
    {
        public string Id { get; init; } = "";
        public string MethodPascal { get; init; } = "Post";
        public string Path { get; init; } = "/";
    }

    private static List<MockDispatchEndpoint> BuildMockDispatchers(MiddlewareSpec spec) =>
    [
        .. spec.Endpoints.Select(ep => new MockDispatchEndpoint
        {
            Id = ep.Id,
            MethodPascal = ep.Method switch
            {
                "GET"    => "Get",
                "POST"   => "Post",
                "PUT"    => "Put",
                "DELETE" => "Delete",
                _        => "Post",
            },
            Path = ep.Path,
        }),
    ];

    // ── {key} 참조 해석 — 포트 참조는 0, 호스트 참조는 "" (실행 시 Network.Json에서 읽음) ──
    private static object? HostOf(string? host) =>
        host is null ? "" : Regex.IsMatch(host, @"^\{.+\}$") ? "" : host;

    private static object? PortOf(object? port) => port switch
    {
        null or "" => 0,
        int i => i,
        long l => (int)l,
        JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var j) => j,
        JsonElement { ValueKind: JsonValueKind.String } je => PortOf(je.GetString()),
        string s when Regex.IsMatch(s, @"^\{.+\}$") => 0,      // {amrServerPort} → 런타임 바인딩
        string s => int.TryParse(s, out var p) ? p : 0,
        _ => 0,
    };

    private static string? PortTextOf(object? port) => port switch
    {
        null => null,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
        JsonElement { ValueKind: JsonValueKind.Number } je => je.ToString(),
        _ => port.ToString(),
    };

    // ── 스펙 property → C# 타입 ──
    private static string CsType(PropertyDef p)
    {
        var baseType = p.Type switch
        {
            "string"   => "string",
            "int"      => "int",
            "long"     => "long",
            "double"   => "double",
            "bool"     => "bool",
            "datetime" => "DateTime",
            // enum은 const-string 클래스로 생성하므로 프로퍼티 타입은 string (예: MissionType.MOVE.ToString())
            "enum"     => "string",
            "array"    => $"List<{ItemCsType(p)}>",
            "object"   => string.IsNullOrEmpty(p.ModelRef) ? "object" : p.ModelRef,
            _          => "object",
        };

        var isValueType = p.Type is "int" or "long" or "double" or "bool" or "datetime";
        return p.Nullable == true && isValueType ? baseType + "?" : baseType;
    }

    private static string ItemCsType(PropertyDef p) => p.ItemType switch
    {
        "string" => "string",
        "int"    => "int",
        "long"   => "long",
        "double" => "double",
        "bool"   => "bool",
        "enum"   => "string",
        "object" => string.IsNullOrEmpty(p.ModelRef) ? "object" : p.ModelRef,
        _        => "object",
    };

    // ── 스펙 property → C# 초기화 식 ──
    private static string CsDefault(PropertyDef p, string rootNamespace)
    {
        if (p.Default is not null)
        {
            // JSON에서 로드한 스펙은 기본값이 JsonElement로 들어옴 —
            // 언래핑하지 않으면 ToString()이 "True"/대소문자·따옴표 없는 값이
            // 그대로 C# 코드에 출력되어 컴파일 오류가 발생함 (완성도 리포트 치명 결함)
            var value = UnwrapJsonElement(p.Default);
            // 속성명과 enum 타입명이 같으면(예: MissionType 프로퍼티 + MissionType enum)
            // 인스턴스 컨텍스트에서 속성이 먼저 바인딩되어 CS0236이 발생한다.
            // 전역 한정자로 enum 타입을 고정한다.
            var literal = p.Type == "enum"
                ? $"global::{rootNamespace}.{p.EnumRef}.{value}.ToString()"
                : value switch
                {
                    string s => $"\"{s.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"",
                    bool b   => b ? "true" : "false",
                    long l   => l.ToString(CultureInfo.InvariantCulture),
                    double x => x.ToString(CultureInfo.InvariantCulture),
                    int i    => i.ToString(CultureInfo.InvariantCulture),
                    _        => value?.ToString() ?? "null",
                };
            return " = " + literal + ";";
        }

        return p.Type switch
        {
            "string" => " = string.Empty;",
            "array"  => " = new List<" + ItemCsType(p) + ">();",
            _        => "",
        };
    }

    /// <summary>JSON 역직렬화 산물(JsonElement)을 C# 원시 타입으로 풀어냄.</summary>
    private static object? UnwrapJsonElement(object? value) => value is JsonElement je ? je.ValueKind switch
    {
        JsonValueKind.String => je.GetString(),
        JsonValueKind.Number => je.TryGetInt64(out var l) ? l : je.GetDouble(),
        JsonValueKind.True   => true,
        JsonValueKind.False  => false,
        JsonValueKind.Null   => null,
        _                    => je.ToString(),
    } : value;

    // Scriban 템플릿이 camelCase 멤버명으로 접근하도록 (rootNamespace, pushChannels 등)
    private static string CamelCase(MemberInfo m) =>
        char.ToLowerInvariant(m.Name[0]) + m.Name[1..];
}
