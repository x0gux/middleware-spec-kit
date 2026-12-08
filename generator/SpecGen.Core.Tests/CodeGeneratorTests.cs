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
                ? new MqttConfig { Enabled = true, Broker = "10.0.0.5", ClientId = "TestHMI", DefaultSubscribeTopic = "tusk/test/signal" }
                : null,
            Amqp = amqpEnabled
                ? new AmqpConfig { Enabled = true, Host = "10.0.0.6", ConnectionName = "TestAmqp" }
                : null,
        },
        Endpoints =
        [
            new EndpointDef { Id = "CreateTask", Group = "task", Method = "POST", Path = "/rpc/task/create", ResponseModel = "TaskInfo" },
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
                ],
            },
        ],
        Enums =
        [
            new EnumDef { Name = "Strategy", Values = [new EnumValue { Name = "FAST", WireValue = "1" }] },
        ],
        Persistence = new PersistenceConfig { Provider = "sqlite", Tables = [new TableDef { Name = "tasks", Columns = [new ColumnDef { Name = "task_id", Type = "TEXT", PrimaryKey = true }] }] },
    };

    [Fact]
    public void Generates_BaseTemplates_And_NamespaceInjected()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        Assert.Equal(6, result.FilesWritten); // 기본 6종
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Shared/Contracts/Endpoints.cs");

        var endpoints = File.ReadAllText(Path.Combine(_outDir, "Middleware/Shared/Contracts/Endpoints.cs"));
        Assert.Contains("Acme.TestMW", endpoints);      // 루트 네임스페이스 주입
        Assert.Contains("CreateTask", endpoints);        // 상수명
        Assert.Contains("/rpc/task/create", endpoints);  // 경로
    }

    [Fact]
    public void Generates_ModelDto_WithDefaults()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        var response = File.ReadAllText(Path.Combine(_outDir, "Middleware/Shared/Contracts/ApiResponseModels.cs"));
        Assert.Contains("priority", response);
        Assert.Contains(" = 50;", response);                    // 기본값 주입
        Assert.Contains("Strategy.FAST.ToString()", response); // enum 기본값 패턴
        Assert.Contains("JsonProperty(\"task_id\")", response); // JSON키 원문 보존
    }

    [Fact]
    public void Generates_PersistenceSchema()
    {
        CodeGenerator.Generate(Spec(mqttEnabled: false), _outDir);

        var schema = File.ReadAllText(Path.Combine(_outDir, "Database/schema.sql"));
        Assert.Contains("tasks", schema);
        Assert.Contains("task_id", schema);
    }

    [Fact]
    public void EnabledMqtt_Generates_ChannelTrio()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: true), _outDir);

        Assert.Equal(9, result.FilesWritten); // 기본 6 + MQTT 3
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Application/Ports/IOT/IMQTTPort.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Communication/Adapters/IOT/MQTTAdapter.cs");
        Assert.Contains(result.WrittenFiles, f => f == "Middleware/Communication/Infrastructure/IOT/MQTTClient.cs");

        var client = File.ReadAllText(Path.Combine(_outDir, "Middleware/Communication/Infrastructure/IOT/MQTTClient.cs"));
        Assert.Contains("TestHMI", client);           // 스펙의 clientId 주입
        Assert.Contains("tusk/test/signal", client);  // 구독 토픽 주입
    }

    [Fact]
    public void DisabledChannels_AreNotGenerated()
    {
        var result = CodeGenerator.Generate(Spec(mqttEnabled: false, amqpEnabled: false), _outDir);

        Assert.Equal(6, result.FilesWritten); // 채널 템플릿 미생성
        Assert.DoesNotContain(result.WrittenFiles, f => f.Contains("MQTT"));
        Assert.DoesNotContain(result.WrittenFiles, f => f.Contains("AMQP"));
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
