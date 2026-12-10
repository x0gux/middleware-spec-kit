using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpecGen.Core;

/// <summary>middleware-spec.json의 POCO 모델. 스키마(middleware-spec.schema.json)와 1:1 대응.</summary>
public sealed class MiddlewareSpec
{
    public string SpecVersion { get; set; } = "1.0";
    public MetaInfo Meta { get; set; } = new();
    public ChannelsConfig? Channels { get; set; }
    public List<EndpointDef> Endpoints { get; set; } = [];
    public List<PushChannelDef> PushChannels { get; set; } = [];
    public List<CallbackDef> Callbacks { get; set; } = [];
    public List<ModelDef> Models { get; set; } = [];
    public List<EnumDef> Enums { get; set; } = [];
    public List<StateMap> StateMapping { get; set; } = [];
    public TimingConfig? Timing { get; set; }
    public PersistenceConfig? Persistence { get; set; }
    public UiConfig? Ui { get; set; }

    /// <summary>편집기가 모델링하지 않은 섹션(binaryProtocol, identifierMapping 등) 보존용.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class MetaInfo
{
    public string VendorName { get; set; } = "";
    public string SystemName { get; set; } = "";
    public string? SpecDoc { get; set; }
    public bool SpecDocVerified { get; set; }
    public string? ProjectName { get; set; }
    public string? RootNamespace { get; set; } = "Middleware";
    public string? LogoFile { get; set; }
}

public sealed class ChannelsConfig
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public RestClientConfig? RestClient { get; set; }
    public RestListenerConfig? RestListener { get; set; }
    public WebSocketClientConfig? WebSocketClient { get; set; }
    public MqttConfig? Mqtt { get; set; }
    public AmqpConfig? Amqp { get; set; }
    public OpcuaConfig? Opcua { get; set; }
    public ModbusConfig? Modbus { get; set; }
}

public sealed class MqttConfig
{
    public bool Enabled { get; set; }
    public string? Broker { get; set; }
    public List<string>? Topics { get; set; }

    /// <summary>MQTT Client ID (예: SampleHMI)</summary>
    public string? ClientId { get; set; }

    /// <summary>기본 구독 토픽 (예: samplebot/example/signal)</summary>
    public string? DefaultSubscribeTopic { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class AmqpConfig
{
    public bool Enabled { get; set; }
    public string? Host { get; set; }
    public string? Queue { get; set; }

    /// <summary>AMQP 연결 이름 (예: SampleHMI)</summary>
    public string? ConnectionName { get; set; }

    /// <summary>기본 구독 큐 (예: samplebot.example.signal)</summary>
    public string? DefaultSubscribeQueue { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class RestClientConfig
{
    public bool Enabled { get; set; }
    public string? BaseUrl { get; set; }
    public AuthConfig? Auth { get; set; }
    public int? CommFailureThreshold { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class AuthConfig
{
    /// <summary>loginSession | apiKey | none</summary>
    public string? Kind { get; set; }
    public string? LoginPath { get; set; }
    public bool? ReloginOnRecover { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class RestListenerConfig
{
    public bool Enabled { get; set; }

    /// <summary>포트 번호 또는 {settingKey} 참조 문자열</summary>
    public object? Port { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class WebSocketClientConfig
{
    public bool Enabled { get; set; }
    public string? Url { get; set; }
    public int? ReconnectDelayMs { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class OpcuaConfig
{
    public bool Enabled { get; set; }
    public string? Host { get; set; }
    public object? Port { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ModbusConfig
{
    public bool Enabled { get; set; }
    public string? Host { get; set; }
    public object? Port { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class EndpointDef
{
    public string Id { get; set; } = "";
    public string? Group { get; set; }
    public string Method { get; set; } = "POST";
    public string Path { get; set; } = "/";
    public string? RequestModel { get; set; }
    public string? ResponseModel { get; set; }
    public bool? Paged { get; set; }
    public string? Description { get; set; }
}

public sealed class PushChannelDef
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "/";
    public string RequestPayload { get; set; } = "";
    public string? ResponseModel { get; set; }
    public string? Description { get; set; }
}

public sealed class CallbackDef
{
    public string Id { get; set; } = "";
    public string Method { get; set; } = "POST";
    public string Path { get; set; } = "/";
    public string RequestModel { get; set; } = "";
    public Dictionary<string, object?>? SuccessResponse { get; set; }
    public string? Description { get; set; }
}

public sealed class ModelDef
{
    public string Name { get; set; } = "";

    /// <summary>request | response | dto | webSocket</summary>
    public string Kind { get; set; } = "request";
    public string? Description { get; set; }
    public bool? Array { get; set; }
    public string? ModelRef { get; set; }
    public List<PropertyDef> Properties { get; set; } = [];
}

public sealed class PropertyDef
{
    public string Name { get; set; } = "";
    public string? JsonName { get; set; }

    /// <summary>string|int|long|double|bool|datetime|object|array|enum</summary>
    public string Type { get; set; } = "string";
    public string? ItemType { get; set; }
    public string? EnumRef { get; set; }
    public string? ModelRef { get; set; }
    public bool? Required { get; set; }
    public bool? Nullable { get; set; }
    public object? Default { get; set; }
    public bool? StringFromNumber { get; set; }
    public string? Description { get; set; }
}

public sealed class EnumDef
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<EnumValue> Values { get; set; } = [];
}

public sealed class EnumValue
{
    public string Name { get; set; } = "";
    public object? WireValue { get; set; }
    public string? Description { get; set; }
}

public sealed class StateMap
{
    public string? Entity { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public sealed class TimingConfig
{
    public int? HeartbeatIntervalMs { get; set; }
    public int? HeartbeatTimeoutCount { get; set; }
    public int? ReconnectDelayMs { get; set; }
    public int? HttpTimeoutSeconds { get; set; }
    public int? HttpConnectTimeoutSeconds { get; set; }
    public int? PooledConnectionLifetimeMinutes { get; set; }
    public int? PollIntervalMs { get; set; }
    public int? IoPollIntervalMs { get; set; }
    public int? PageQuerySize { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class PersistenceConfig
{
    public string? Provider { get; set; }
    public BackupConfig? Backup { get; set; }
    public List<TableDef>? Tables { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class BackupConfig
{
    public string? Method { get; set; }
    public string? ScheduleCron { get; set; }
}

public sealed class TableDef
{
    public string Name { get; set; } = "";
    public List<ColumnDef> Columns { get; set; } = [];
}

public sealed class ColumnDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "TEXT";
    public bool? PrimaryKey { get; set; }
    public bool? AutoIncrement { get; set; }
}

public sealed class UiConfig
{
    public string? Title { get; set; }
    public List<UiPage>? Pages { get; set; }
}

public sealed class UiPage
{
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
}
