using Xunit;

namespace SpecGen.Core.Tests;

/// <summary>CodeGenerator 템플릿 렌더 검증 — 채널 게이팅, 네임스페이스 주입, DTO 생성</summary>
public class CodeGeneratorTests : IDisposable
{
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), $"specgen-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_outDir)) Directory.Delete(_outDir, recursive: true);
    }

    private static MiddlewareSpec RestSpec()
    {
        var spec = Spec(mqttEnabled: false);
        spec.Channels!.RestClient = new RestClientConfig
        {
            Enabled = true,
            BaseUrl = "http://{amrIP}:{amrPort}",
            Auth = new AuthConfig { Kind = "none" },
            CommFailureThreshold = 3,
        };
        spec.Channels.RestListener = new RestListenerConfig
        {
            Enabled = true,
            Port = 49001,
        };
        return spec;
    }

    private static MiddlewareSpec Spec(bool mqttEnabled = true, bool amqpEnabled = false) => new()
    {
        Meta = new MetaInfo
        {
            VendorName = "TestVendor",
            SystemName = "Test ACS",
            SpecDocVerified = true,
            ProjectName = "Test_MW",
            RootNamespace = "Acme.TestMW",
        },
        Channels = new ChannelsConfig
        {
            Mqtt = mqttEnabled
                ? new MqttConfig { Enabled = true, Broker = "10.0.0.5", ClientId = "TestHMI", DefaultSubscribeTopic = "samplebot/test/signal" }
                : null,
            Amqp = amqpEnabled
                ? new AmqpConfig { Enabled = true, Host = "10.0.0.6", ConnectionName = "TestAmqp" }
                : null,
        },
        Endpoints =
        [
            new EndpointDef { Id = "CreateTask", Group = "task", Method = "POST", Path = "/rpc/task/create", RequestModel = "TaskInfo", ResponseModel = "TaskInfo" },
        ],
        Callbacks =
        [
            new CallbackDef
            {
                Id = "FeedbackTask", Method = "POST", Path = "/callback/feedback",
                RequestModel = "TaskInfo", Description = "작업 결과 콜백",
                SuccessResponse = new Dictionary<string, object?> { ["code"] = 200, ["msg"] = "success" },
            },
        ],
        StateMapping =
        [
            new StateMap { Entity = "task", From = "RUNNING", To = "Running" },
            new StateMap { Entity = "task", From = "DONE", To = "Completed" },
            new StateMap { Entity = "task", From = "*", To = "Unknown" },
        ],
        Models =
        [
            new ModelDef
            {
                Name = "TaskInfo", Kind = "response",
                Properties =
                [
                    new PropertyDef { Name = "taskId", JsonName = "task_id", Type = "string" },
                    new PropertyDef { Name = "priority", Type = "int", Default = 50 },
                    new PropertyDef { Name = "strategy", Type = "enum", EnumRef = "Strategy", Default = "FAST" },
                    new PropertyDef { Name = "state", Type = "enum", EnumRef = "TaskState" },
                ],
            },
        ],
        Enums =
        [
            new EnumDef { Name = "Strategy", Values = [new EnumValue { Name = "FAST", WireValue = "1" }] },
            new EnumDef
            {
                Name = "TaskState",
                Values =
                [
                    new EnumValue { Name = "RUNNING", WireValue = 1 },
                    new EnumValue { Name = "PAUSED", WireValue = 2 },
                    new EnumValue { Name = "DONE", WireValue = 3 },
                    new EnumValue { Name = "ERROR", WireValue = -1 },
                ],
            },
        ],
        Persistence = new PersistenceConfig { Provider = "sqlite", Tables = [new TableDef { Name = "tasks", Columns = [new ColumnDef { Name = "task_id", Type = "TEXT", PrimaryKey = true }] }] },
    };

    [Fact]
    public void Generates_BaseTemplates_And_NamespaceInjected()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        Assert.Equal(8, result.FilesWritten); // 기본 8종 (Contracts 4 + ProcessLogic + Network.Json + schema.sql + README.generated)
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Shared/Contracts/Endpoints.cs");

        var endpoints = File.ReadAllText(Path.Combine(_outDir, "Middleware/Shared/Contracts/Endpoints.cs"));
        Assert.Contains("Acme.TestMW", endpoints);      // 루트 네임스페이스 주입
        Assert.Contains("CreateTask", endpoints);        // 상수명
        Assert.Contains("/rpc/task/create", endpoints);  // 경로
    }

    [Fact]
    public void RestClient_Generates_RuntimeHost_ApiClient_AndCallbackDispatcher()
    {
        var result = CodeGenerator.Generate(RestSpec(), _outDir);

        Assert.Equal(11, result.FilesWritten); // 기본 8 + RuntimeHost/API/콜백 3
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Hosting/RuntimeHost.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Hosting/GeneratedApiClient.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Hosting/ProcessLogicCallbackHandler.cs");

        var host = File.ReadAllText(Path.Combine(_outDir, "Middleware/Hosting/RuntimeHost.cs"));
        Assert.Contains("using SpecGen.Runtime;", host);
        Assert.Contains("RestTransportFactory.Create", host);
        Assert.Contains("new ProcessLogicCallbackHandler", host);
        Assert.Contains("UseOutboundStore", host);
        Assert.Contains("UseCallbackStore", host);
        Assert.Contains("new SqliteIdempotencyStore<RuntimeResponse>", host);
        Assert.Contains("new SqliteIdempotencyStore<CallbackOutcome>", host);
        Assert.Contains("\"Database/middleware.db\"", host);
        Assert.Contains("public bool EnableCallbackHost { get; init; } = true;", host);
        Assert.Contains("public int CallbackPort { get; init; } = 49001;", host);
        Assert.Contains("public GeneratedApiClient Api", host);

        var api = File.ReadAllText(Path.Combine(_outDir, "Middleware/Hosting/GeneratedApiClient.cs"));
        Assert.Contains("CreateTaskAsync(TaskInfo request", api);
        Assert.Contains("Endpoints.CreateTask", api);
        Assert.Contains("_runtime.InvokeAsync", api);

        var dispatcher = File.ReadAllText(Path.Combine(_outDir, "Middleware/Hosting/ProcessLogicCallbackHandler.cs"));
        Assert.Contains("\"FeedbackTask\" => HandleFeedbackTaskAsync", dispatcher);
        Assert.Contains("_logic.OnFeedbackTaskAsync(request)", dispatcher);
        Assert.Contains("TaskInfo", dispatcher);
    }

    [Fact]
    public void RestClientDisabled_DoesNotGenerateRuntimeHost()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        Assert.DoesNotContain(result.WrittenFiles, f => f == "Middleware/Hosting/RuntimeHost.cs");
        Assert.DoesNotContain(result.WrittenFiles, f => f == "Middleware/Hosting/GeneratedApiClient.cs");
        Assert.DoesNotContain(result.WrittenFiles, f => f == "Middleware/Hosting/ProcessLogicCallbackHandler.cs");
    }

    [Fact]
    public void RestClientListenerPlaceholder_AddsCallbackPortWarning()
    {
        var spec = RestSpec();
        spec.Channels!.RestListener!.Port = "{amrServerPort}";

        var result = CodeGenerator.Generate(spec, _outDir);

        Assert.Contains(result.Warnings, w => w.Contains("restListener.port"));
        Assert.Contains(result.Warnings, w => w.Contains("RuntimeHostOptions.CallbackPort"));
    }

    [Fact]
    public void Generates_ProcessLogic_WithStateSwitch_AndCallbackStub()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        var logic = File.ReadAllText(Path.Combine(_outDir, "Middleware/Application/ProcessLogic.cs"));

        // stateMapping → 상태 스위치 (폴백 '*'는 default arm으로)
        Assert.Contains("public static string MapTaskState(string from) => from switch", logic);
        Assert.Contains("\"RUNNING\" => \"Running\"", logic);
        Assert.Contains("\"DONE\" => \"Completed\"", logic);
        Assert.Contains("_ => \"Unknown\"", logic);

        // callbacks → 진입점 스텁 + 스펙에 기록된 성공 응답을 기본 반환값으로 (C# 이스케이프 리터럴)
        Assert.Contains("public async Task<string> OnFeedbackTaskAsync(TaskInfo request)", logic);
        Assert.Contains("{\"code\":200,\"msg\":\"success\"}", logic.Replace("\\\"", "\""));
        Assert.Contains("TODO: 공정 시나리오 구현", logic);

        // 요청 모델의 enum 프로퍼티 → 유형별 분기 뼈대 (리포트 P2 "요청 기반 분기")
        Assert.Contains("switch (request.state)", logic);
        Assert.Contains("case \"RUNNING\":", logic);
        Assert.Contains("case \"ERROR\":", logic);
        Assert.Contains("// TODO: RUNNING 흐름 구현", logic);

        // 요청모델 있는 엔드포인트 → 발신 시나리오 진입점
        Assert.Contains("public async Task RunCreateTaskAsync(TaskInfo request)", logic);
        Assert.Contains("switch (request.strategy)", logic);
        Assert.Contains("case \"FAST\":", logic);

    }

    [Fact]
    public void JsonLoaded_Defaults_Generate_Valid_CSharp_Literals()
    {
        // 완성도 리포트 치명 결함 회귀: JSON에서 로드한 스펙의 기본값은 JsonElement로
        // 들어온다 — 언래핑 없으면 bool이 "= True;"(컴파일 오류), 문자열에 따옴표가
        // 없는 채 출력되었다. 반드시 SpecService.Load 경로로 검증한다.
        var json = """
        {
          "specVersion": "1.0",
          "meta": { "vendorName": "V", "systemName": "S", "specDocVerified": true, "projectName": "P", "rootNamespace": "T" },
          "channels": {},
          "models": [
            {
              "name": "M", "kind": "request",
              "properties": [
                { "name": "Flag", "type": "bool", "default": true },
                { "name": "FlagOff", "type": "bool", "default": false },
                { "name": "Label", "type": "string", "default": "hello" },
                { "name": "Count", "type": "int", "default": 7 },
                { "name": "Ratio", "type": "double", "default": 1.5 }
              ]
            }
          ]
        }
        """;
        var path = Path.Combine(Path.GetTempPath(), $"spec-jsondef-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            var spec = SpecService.Load(path);
            CodeGenerator.Generate(spec, _outDir);

            var models = File.ReadAllText(Path.Combine(_outDir, "Middleware/Shared/Contracts/ApiRequestModels.cs"));
            Assert.Contains("= true;", models);
            Assert.Contains("= false;", models);
            Assert.DoesNotContain("= True;", models);   // 리포트 치명 결함 재발 방지
            Assert.DoesNotContain("= False;", models);
            Assert.Contains("= \"hello\";", models);
            Assert.Contains("= 7;", models);
            Assert.Contains("= 1.5;", models);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Generates_ModelDto_WithDefaults()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        var response = File.ReadAllText(Path.Combine(_outDir, "Middleware/Shared/Contracts/ApiResponseModels.cs"));
        Assert.Contains("priority", response);
        Assert.Contains(" = 50;", response);                    // 기본값 주입
        Assert.Contains("global::Acme.TestMW.Strategy.FAST.ToString()", response); // enum 기본값 — 속성명과 타입명 충돌 방지
        Assert.Contains("JsonProperty(\"task_id\")", response); // JSON키 원문 보존
    }

    [Fact]
    public void Generates_PersistenceSchema()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        var schema = File.ReadAllText(Path.Combine(_outDir, "Database/schema.sql"));
        Assert.Contains("tasks", schema);
        Assert.Contains("task_id", schema);
        Assert.Contains("specgen_idempotency", schema);
        Assert.Contains("lease_until", schema);
    }

    [Fact]
    public void EnabledMqtt_Generates_ChannelTrio()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: true), _outDir);

        Assert.Equal(11, result.FilesWritten); // 기본 8 + MQTT 3
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Application/Ports/IOT/IMQTTPort.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Communication/Adapters/IOT/MQTTAdapter.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Communication/Infrastructure/IOT/MQTTClient.cs");

        var client = File.ReadAllText(Path.Combine(_outDir, "Middleware/Communication/Infrastructure/IOT/MQTTClient.cs"));
        Assert.Contains("TestHMI", client);           // 스펙의 clientId 주입
        Assert.Contains("samplebot/test/signal", client);  // 구독 토픽 주입
    }

    [Fact]
    public void DisabledChannels_AreNotGenerated()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false, amqpEnabled: false), _outDir);

        Assert.Equal(8, result.FilesWritten); // 기본 8종 — 채널 템플릿 미생성
        Assert.DoesNotContain(result.WrittenFiles, f => f.Contains("MQTT"));
        Assert.DoesNotContain(result.WrittenFiles, f => f.Contains("AMQP"));
    }

    [Fact]
    public void Generates_MockHost_WhenRequested()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir, new CodeGenerator.GenerateOptions { WithMock = true });

        Assert.Contains(result.WrittenFiles, f => f == "MockHost/Program.cs");
        Assert.Contains(result.WrittenFiles, f => f == "MockHost/MockHost.csproj");

        var program = File.ReadAllText(Path.Combine(_outDir, "MockHost/Program.cs"));
        // 콜백 수신 라우트 — 스펙 callbacks[]에서 자동 생성
        Assert.Contains("MapMethods(\"/callback/feedback\"", program);
        // 엔드포인트 발송 트리거 + HttpMethod Pascal 매핑
        Assert.Contains("/_mock/dispatch/CreateTask", program);
        Assert.Contains("HttpMethod.Post", program);
        // 고장 주입·이력 제어 API
        Assert.Contains("/_mock/fault", program);
        Assert.Contains("/_mock/history", program);

        // Spec()은 auth 미설정 → 로그인 라우트 미생성
        Assert.DoesNotContain("AUTH_LOGIN", program);
    }

    [Fact]
    public void MockHost_LoginRoute_WhenLoginSessionAuth()
    {
        var spec = Spec(mqttEnabled: false);
        spec.Channels!.RestClient = new RestClientConfig
        {
            Enabled = true,
            BaseUrl = "http://peer",
            Auth = new AuthConfig { Kind = "loginSession", LoginPath = "/login" },
        };

        CodeGenerator.Generate(spec, _outDir, new CodeGenerator.GenerateOptions { WithMock = true });

        var program = File.ReadAllText(Path.Combine(_outDir, "MockHost/Program.cs"));
        Assert.Contains("MapPost(\"/login\"", program);
        Assert.Contains("AUTH_LOGIN", program);
        Assert.Contains("mock-session-", program);
    }

    [Fact]
    public void MockHost_NotGenerated_WithoutOption()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        Assert.DoesNotContain(result.WrittenFiles, f => f.StartsWith("MockHost/"));
    }

    [Fact]
    public void Generates_OutputReadme_WithAssemblyChecklist()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: true), _outDir);

        var readme = File.ReadAllText(Path.Combine(_outDir, "README.generated.md"));
        Assert.Contains("어셈블리 전 체크리스트", readme);
        Assert.Contains("Vendor.Network", readme);                       // 외부 의존성 안내
        Assert.Contains("Middleware/Application/ProcessLogic.cs", readme); // 생성 파일 목록
        Assert.Contains("MQTT 브로커 — clientId `TestHMI`", readme);   // 채널 조건부 정보
        Assert.Contains("수작업 구현 필요", readme);                    // TODO 위치 안내
    }

    [Fact]
    public void DuplicatePath_AcrossEndpointsAndCallbacks_Warns()
    {
        var spec = Spec();
        spec.Callbacks =
        [
            new CallbackDef { Id = "Dup", Method = "POST", Path = "/rpc/task/create", RequestModel = "TaskInfo" },
        ];
        var result = CodeGenerator.Generate(spec, _outDir);
        Assert.Contains(result.Warnings, w => w.Contains("중복 경로"));
    }
}
