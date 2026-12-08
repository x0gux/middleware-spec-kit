using System.Text.Json;
using Xunit;

namespace SpecGen.Core.Tests;

/// <summary>SpecService.Validate 규칙 표 검증 — 오류/경고 2단계 규칙을 표 형태로 테스트</summary>
public class SpecServiceValidationTests
{
    private static MiddlewareSpec ValidSpec() => new()
    {
        Meta = new MetaInfo
        {
            VendorName = "TestVendor",
            SystemName = "Test ACS",
            SpecDoc = "Test API v1.0",
            SpecDocVerified = true,
            ProjectName = "Test_MW",
            RootNamespace = "Test.MW",
        },
        Channels = new ChannelsConfig
        {
            RestClient = new RestClientConfig { Enabled = true, BaseUrl = "http://10.0.0.1" },
            RestListener = new RestListenerConfig { Enabled = true, Port = 8080 },
        },
        Endpoints =
        [
            new EndpointDef { Id = "CreateTask", Group = "task", Method = "POST", Path = "/rpc/task/create", ResponseModel = "TaskInfo" },
            new EndpointDef { Id = "GetTaskList", Group = "task", Method = "GET", Path = "/rpc/task/list", Paged = true, ResponseModel = "TaskInfoList" },
        ],
        PushChannels =
        [
            new PushChannelDef { Id = "TaskPush", Path = "/push/task", RequestPayload = "all_task", ResponseModel = "TaskInfo" },
        ],
        Callbacks =
        [
            new CallbackDef { Id = "FeedbackTask", Method = "POST", Path = "/callback/feedback", RequestModel = "FeedbackRequest" },
        ],
        Models =
        [
            new ModelDef
            {
                Name = "TaskInfo", Kind = "response",
                Properties =
                [
                    new PropertyDef { Name = "taskId", JsonName = "taskId", Type = "string" },
                    new PropertyDef { Name = "state", Type = "enum", EnumRef = "TaskState" },
                ],
            },
            new ModelDef { Name = "TaskInfoList", Kind = "response", Array = true, ModelRef = "TaskInfo" },
            new ModelDef { Name = "FeedbackRequest", Kind = "request" },
        ],
        Enums =
        [
            new EnumDef { Name = "TaskState", Values = [new EnumValue { Name = "RUN", WireValue = "RUN" }] },
        ],
        StateMapping = [new StateMap { Entity = "task", From = "*", To = "Unknown" }],
        Timing = new TimingConfig { PollIntervalMs = 2000, HeartbeatTimeoutCount = 3, IoPollIntervalMs = 100 },
    };

    // ── 정상 케이스 ──

    [Fact]
    public void ValidSpec_Passes()
    {
        var r = SpecService.Validate(ValidSpec());
        Assert.Empty(r.Errors);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void UnverifiedDoc_Warns_DeployGate()
    {
        var spec = ValidSpec();
        spec.Meta.SpecDocVerified = false;
        var r = SpecService.Validate(spec);
        Assert.Empty(r.Errors);
        Assert.Contains(r.Warnings, w => w.Contains("specDocVerified=false") && w.Contains("배포 금지"));
    }

    [Fact]
    public void PagedWithoutResponseModel_Warns()
    {
        var spec = ValidSpec();
        spec.Endpoints[1].ResponseModel = null;
        var r = SpecService.Validate(spec);
        Assert.Empty(r.Errors);
        Assert.Contains(r.Warnings, w => w.Contains("paged=true") && w.Contains("responseModel"));
    }

    // ── 오류 케이스: meta ──

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingVendorName_IsError(string? vendor)
    {
        var spec = ValidSpec();
        spec.Meta.VendorName = vendor!;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("meta.vendorName 누락"));
    }

    [Fact]
    public void MissingSystemName_IsError()
    {
        var spec = ValidSpec();
        spec.Meta.SystemName = "";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("meta.systemName 누락"));
    }

    // ── 오류 케이스: 식별자/경로/메서드 ──

    [Theory]
    [InlineData("1BadName")]
    [InlineData("Has_Underscore")]
    [InlineData("Has-Dash")]
    public void InvalidIdentifier_IsError(string id)
    {
        var spec = ValidSpec();
        spec.Endpoints[0].Id = id;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains($"endpoints[{id}]") && e.Contains("식별자"));
    }

    [Fact]
    public void PathNotStartingWithSlash_IsError()
    {
        var spec = ValidSpec();
        spec.Endpoints[0].Path = "rpc/task/create";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("'/'로 시작"));
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("fetch")]
    [InlineData("")]
    public void UnsupportedHttpMethod_IsError(string method)
    {
        var spec = ValidSpec();
        spec.Endpoints[0].Method = method;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("HTTP 메서드"));
    }

    // ── 오류 케이스: 참조 무결성 ──

    [Fact]
    public void BrokenEnumRef_IsError()
    {
        var spec = ValidSpec();
        spec.Models[0].Properties[1].EnumRef = "NoSuchEnum";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("enumRef 'NoSuchEnum'"));
    }

    [Fact]
    public void BrokenModelRef_IsError()
    {
        var spec = ValidSpec();
        spec.Models[0].Properties[0].Type = "object";
        spec.Models[0].Properties[0].ModelRef = "NoSuchModel";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("modelRef 'NoSuchModel'"));
    }

    [Fact]
    public void ArrayWithoutModelRef_IsError()
    {
        var spec = ValidSpec();
        spec.Models[1].ModelRef = null;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("array=true인데 modelRef 없음"));
    }

    [Fact]
    public void CallbackWithoutRequestModel_IsError()
    {
        var spec = ValidSpec();
        spec.Callbacks[0].RequestModel = "";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("callbacks[FeedbackTask]") && e.Contains("requestModel 누락"));
    }

    [Fact]
    public void PushChannelWithoutPayload_IsError()
    {
        var spec = ValidSpec();
        spec.PushChannels[0].RequestPayload = "";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("pushChannels[TaskPush]") && e.Contains("requestPayload 누락"));
    }

    // ── 오류 케이스: 중복 ──

    [Fact]
    public void DuplicateEndpointId_IsError()
    {
        var spec = ValidSpec();
        spec.Endpoints[1].Id = "CreateTask";
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("중복 ID CreateTask"));
    }

    [Fact]
    public void DuplicatePathBetweenEndpointAndCallback_Warns()
    {
        var spec = ValidSpec();
        spec.Callbacks[0].Path = spec.Endpoints[0].Path;
        var r = SpecService.Validate(spec);
        Assert.Empty(r.Errors);
        Assert.Contains(r.Warnings, w => w.Contains("중복 경로") && w.Contains("/rpc/task/create"));
    }

    [Fact]
    public void MultipleFallbackStateMapping_IsError()
    {
        var spec = ValidSpec();
        spec.StateMapping.Add(new StateMap { Entity = "task", From = "*", To = "Other" });
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("stateMapping") && e.Contains("'*'"));
    }

    // ── 오류 케이스: 타이밍/포트 ──

    [Theory]
    [InlineData(50)]
    [InlineData(99)]
    public void PollIntervalBelow100_IsError(int ms)
    {
        var spec = ValidSpec();
        spec.Timing!.PollIntervalMs = ms;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("pollIntervalMs ≥ 100"));
    }

    [Theory]
    [InlineData("8080")]        // 숫자지만 문자열 — 허용 안 됨
    [InlineData("abc")]
    [InlineData("{bad key}")]
    public void InvalidListenerPortFormat_IsError(string port)
    {
        var spec = ValidSpec();
        spec.Channels!.RestListener!.Port = port;
        Assert.Contains(SpecService.Validate(spec).Errors, e => e.Contains("channels.restListener.port"));
    }

    [Theory]
    [InlineData(8080)]           // 정수 포트 — 허용
    [InlineData("{amrServerPort}")] // 설정 키 참조 — 허용
    public void ValidListenerPortFormat_Passes(object port)
    {
        var spec = ValidSpec();
        spec.Channels!.RestListener!.Port = port;
        var r = SpecService.Validate(spec);
        Assert.DoesNotContain(r.Errors, e => e.Contains("channels.restListener.port"));
    }

    // ── 라운드트립 (JsonExtensionData로 미편집 섹션 보존) ──

    [Fact]
    public void Save_PreservesUnmodeledSections()
    {
        var json = """
        {
          "specVersion": "1.0",
          "meta": { "vendorName": "V", "systemName": "S" },
          "channels": {},
          "binaryProtocol": { "framing": { "stx": 2, "etx": 3 } },
          "identifierMapping": { "nodeCode": { "mode": "basePlusNumber", "base": 10 } }
        }
        """;
        var path = Path.Combine(Path.GetTempPath(), $"spec-rt-{Guid.NewGuid():N}.json");
        try
        {
            var spec = JsonSerializer.Deserialize<MiddlewareSpec>(json);
            SpecService.Save(spec!, path);
            var roundTripped = File.ReadAllText(path);

            Assert.Contains("binaryProtocol", roundTripped);
            Assert.Contains("basePlusNumber", roundTripped);
            // camelCase 직렬화 확인
            Assert.Contains("vendorName", roundTripped);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
