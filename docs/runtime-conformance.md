# 런타임 코어와 적합성 테스트

`SpecGen.Runtime`은 `middleware-spec.json`을 **실행 계약**으로 사용하는 미들웨어 런타임 코어입니다.
생성기가 만든 골격 코드가 프로토콜을 구현할 때, 재시도·멱등·타임아웃·콜백 응답 보장 같은
운영 규칙을 매번 다시 작성하지 않도록 공통 계층을 제공합니다.

```
middleware-spec.json
        │
        ▼
   SpecGen.Core  ── 스펙 로드/검증/코드 생성
        │
        ▼
   SpecGen.Runtime
   ├── SpecContract      endpoint/callback/stateMapping 조회
   ├── MiddlewareRuntime outbound 호출 + inbound 콜백
   ├── RetryPolicy       지수 백오프, 실패 분류
   ├── IdempotencyStore  동일 키 1회 처리 (메모리/SQLite)
   ├── RuntimeMetrics    성공/실패/재시도/중복 계측
   ├── HttpCallbackHost  Kestrel HTTP callback 수신
   ├── RestTransportFactory baseUrl 변수 + auth kind 조립
   ├── LoginSessionAuthenticator 세션 쿠키/토큰 + 401 재로그인
   └── IRuntimeTransport REST/WebSocket/MQTT/… 어댑터 경계
        │
        ▼
   SpecGen.Runtime.Conformance
   └── 13개 적합성 검사 + InMemoryTransport
```

## 빠른 시작

```csharp
using SpecGen.Core;
using SpecGen.Runtime;

var spec = SpecService.Load("examples/tutorial.middleware-spec.json");

await using var runtime = new RuntimeBuilder(spec)
    .UseTransport(new HttpRestTransport("http://10.10.0.10:8080"))
    .UseOptions(new RuntimeOptions
    {
        RetryPolicy = new RetryPolicy
        {
            MaxAttempts = 3,
            BaseDelay = TimeSpan.FromMilliseconds(200),
            MaxDelay = TimeSpan.FromSeconds(2),
        },
        DefaultTimeout = TimeSpan.FromSeconds(5),
        // 운영 배포 시 true — 실기 검증 전 배포 금지 게이트
        RequireSpecVerified = false,
    })
    .UseCallbackHandler((context, ct) =>
    {
        // context.CallbackId / Body / CorrelationId / IdempotencyKey
        return Task.FromResult(new CallbackResponse(200, new { code = 200, msg = "success" }));
    })
    .Build();

await runtime.StartAsync();

var response = await runtime.InvokeAsync(
    "CreateTask",
    new { task_id = "T-001", missionType = "MOVE" },
    new RuntimeCallOptions { IdempotencyKey = "task-T-001" });

var callback = await runtime.HandleCallbackAsync(
    "FeedbackTask",
    new { task_id = "T-001", resultType = "SUCCESS" },
    new CallbackCallOptions { IdempotencyKey = "feedback-T-001" });

Console.WriteLine($"{response.StatusCode} / {callback.Completed} / {runtime.Health.IsHealthy}");
```

## 런타임이 보장하는 것

| 규칙 | 동작 |
|---|---|
| 스펙 우선 | endpoint/callback/stateMapping은 `SpecContract`로만 조회한다. 문자열 경로를 코드에 복사하지 않는다. |
| 재시도 | 네트워크 오류, 408/425/429/5xx만 재시도한다. 4xx와 계약 위반은 재시도하지 않는다. |
| 타임아웃 | `RuntimeCallOptions.Timeout` 또는 스펙 `timing.httpTimeoutSeconds`를 사용한다. |
| 멱등 | `IdempotencyKey`가 같으면 성공 응답을 재사용하고, 동시 실행은 `IdempotencyConflictException`으로 차단한다. 키를 생략하면 호출별 새 키를 헤더로 보내되 응답 캐시는 하지 않는다. |
| 콜백 응답 보장 | 핸들러 예외가 발생해도 `CallbackOutcome(500)`을 반환한다 (`alwaysCloseResponse` 패턴). |
| 중복 콜백 | 콜백 멱등 키가 같으면 두 번째 호출을 `Duplicate=true`로 반환한다. |
| 상태 매핑 | 정확한 `from` → `'*'` 폴백 → 원문 유지 순서로 해석한다. |
| 관측성 | 호출/성공/실패/재시도/타임아웃/멱등 적중/콜백 중복을 누적한다. |
| 생명주기 | `Created → Starting → Running → Stopping → Stopped`; 시작 실패는 `Faulted`로 남긴다. |

## 적합성 테스트

`SpecGen.Runtime.Conformance`는 특정 전송 구현에 묶이지 않는 재사용 키트입니다.
`ConformanceHarness` 팩토리를 넘기면 새 런타임으로 13개 검사를 실행합니다.

```csharp
var report = await RuntimeConformanceSuite.RunAsync(() =>
{
    var spec = SpecService.Load("examples/tutorial.middleware-spec.json");
    var transport = new InMemoryTransport();
    var options = new RuntimeOptions
    {
        RetryPolicy = new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(1) },
        DefaultTimeout = TimeSpan.FromMilliseconds(100),
    };

    var runtime = new RuntimeBuilder(spec)
        .UseTransport(transport)
        .UseOptions(options)
        .Build();

    return new ConformanceHarness(runtime, transport, spec, options);
});

Console.WriteLine(report); // Runtime conformance v1.0: 13/13 passed
```

검사 항목:

1. 모든 스펙 endpoint/callback 라우팅
2. 모든 endpoint 호출 성공
3. 성공 호출은 1회 전송
4. 일시 실패는 재시도 후 성공
5. 영구 실패는 재시도하지 않음
6. 타임아웃은 최대 시도 후 실패
7. 동일 멱등 키는 1회만 전송
8. 모든 callback 기본 응답
9. 핸들러 미등록 시 스펙 `successResponse` 사용
10. 동일 콜백 멱등 키 중복 억제
11. 미정의 콜백 거부
12. stateMapping과 `'*'` 폴백
13. 중지 후 호출 거부

## 전송 어댑터

첫 실제 어댑터는 `HttpRestTransport`입니다.

- 스펙 endpoint의 `Method`/`Path`를 그대로 사용
- JSON 본문 직렬화, 비 JSON 응답은 JSON 문자열로 보존
- 요청별 타임아웃 취소
- `HttpRequestException` → `Transient`, 타임아웃 → `Timeout`으로 분류

TLS 클라이언트 인증서, OAuth2/refresh token, 벤더별 서명/헤더는
`IRuntimeTransport` 또는 `IRestAuthenticator`를 감싼 어댑터에서 처리합니다.
WebSocket/MQTT/AMQP/OPC-UA/Modbus도 같은 인터페이스로 추가할 수 있습니다.

## 인증 어댑터

`RestTransportFactory`는 스펙의 `channels.restClient`와 실행 환경의 자격 증명을 조합해
transport를 만듭니다.

```csharp
var spec = SpecService.Load("examples/tutorial.middleware-spec.json");

var transport = RestTransportFactory.Create(spec, new RestTransportOptions
{
    Variables = new Dictionary<string, string>
    {
        ["amrIP"] = "10.10.0.10",
        ["amrPort"] = "7777",
    },
    UserName = "operator",
    Password = Environment.GetEnvironmentVariable("ACS_PASSWORD")!,
});

await using var runtime = new RuntimeBuilder(spec)
    .UseTransport(transport)
    .UseOptions(new RuntimeOptions { RequireSpecVerified = false })
    .Build();
```

- `baseUrl`의 `{amrIP}`, `{amrPort}` 같은 변수는 `Variables`로 해석합니다.
  남아 있는 변수가 있으면 `InvalidOperationException`으로 실패합니다.
- `auth.kind = none` → `HttpRestTransport`
- `auth.kind = apiKey` → `ApiKeyAuthenticator`가 `ApiKeyHeader`(기본 `X-API-Key`)를 주입
- `auth.kind = loginSession` → `LoginSessionAuthenticator`가 `auth.loginPath`로 로그인합니다.
  - `Set-Cookie` 세션 쿠키를 보관해 `Cookie` 헤더로 주입
  - `TokenJsonPath`(예: `data.token`)를 지정하면 bearer 토큰으로 주입
  - 응답이 401이면 세션을 무효화하고 **한 번만** 재로그인·재전송
- 자격 증명은 스펙에 저장하지 않습니다. `RestTransportOptions`·환경변수·시크릿 저장소로 주입합니다.
- 팩토리가 만드는 `HttpClient`는 `UseCookies=false`입니다. 세션 쿠키는 인증 어댑터가 직접
  `Cookie` 헤더로 넣으므로, 외부 `HttpClient`를 주입할 때도 자동 쿠키 처리를 끄는 편이 중복을 피합니다.
- 팩토리가 만든 transport는 `MiddlewareRuntime.DisposeAsync`에서 함께 정리됩니다.
  외부에서 주입한 `HttpClient`는 기본적으로 dispose하지 않으며, 필요하면 `DisposeClient=true`를 사용합니다.

SampleBot 스펙 기준 `{amrIP}:{amrPort}` 해석 → `/login` 세션 획득 → `CreateTask` 호출까지
`RestTransportFactoryTests.Create_SampleBotSpec_WiresLoginSession_EndToEnd`에서 검증합니다.

## HTTP callback 호스트

`HttpCallbackHost`는 스펙 callback 경로를 Kestrel에 매핑하고, 수신 본문을
`MiddlewareRuntime.HandleCallbackAsync`로 전달합니다.

```csharp
await using var runtime = new RuntimeBuilder(spec)
    .UseTransport(transport)
    .UseCallbackHandler((context, _) => Task.FromResult(
        new CallbackResponse(200, new { code = 200, msg = "success" })))
    .Build();

await runtime.StartAsync();
await using var host = new HttpCallbackHost(runtime, new HttpCallbackOptions
{
    Host = "127.0.0.1",   // 0.0.0.0으로 열면 외부 인터페이스 수신
    Port = 0,             // 0이면 OS가 빈 포트를 배정
});
await host.StartAsync();

Console.WriteLine(host.BaseUrl); // 실제 바인딩 주소
```

- callback `method`/`path`는 `SpecContract`에서 읽어 자동 매핑합니다.
- `Idempotency-Key` 헤더(기본값, `HttpCallbackOptions.IdempotencyHeader`로 변경 가능)가 같은
  재요청은 런타임 멱등 저장소가 중복 억제하고, HTTP 응답에 `X-Idempotent-Replay: true`를 추가합니다.
- `X-Correlation-Id`는 `CallbackCallOptions.CorrelationId`로 전달됩니다.
- 핸들러 예외/본문 초과/JSON 파싱 실패도 HTTP 응답을 닫는 것을 목표로 하며,
  처리되지 않은 예외는 500 JSON으로 반환합니다.
- `MaxBodyBytes`(기본 1MB)를 초과한 요청은 실패 처리합니다.

## SQLite 멱등 저장소

`SqliteIdempotencyStore<T>`는 outbound `RuntimeResponse`와 callback `CallbackOutcome`을
SQLite 파일에 보존합니다.

```csharp
using var store = new SqliteIdempotencyStore<RuntimeResponse>("Database/middleware.db");

await using var runtime = new RuntimeBuilder(spec)
    .UseTransport(transport)
    .UseOutboundStore(store)
    .UseCallbackStore(new SqliteIdempotencyStore<CallbackOutcome>("Database/middleware.db"))
    .Build();
```

- 동일 멱등 키의 성공 응답은 프로세스 재시작 후에도 재사용됩니다.
- in-flight 행은 lease(기본 2분)를 가지며, 프로세스 비정상 종료 후 lease가 만료되면 다른 실행이 인수합니다.
- 완료 응답은 retention(기본 1일) 후 정리됩니다.
- 테이블/인덱스는 첫 사용 시 자동 생성되며, 배포 초기화를 위해 `schema.sql`에도 동일 DDL이
  기록됩니다(`specgen_idempotency`).
- `IIdempotencyStore<T>` 계약만 지키면 Redis/PostgreSQL 등으로 교체할 수 있습니다.

## 생성 코드와의 연결

`channels.restClient.enabled=true`인 스펙을 생성하면 `Middleware/Hosting/RuntimeHost.cs`가
위 구성을 한 번에 조립합니다. `Program.cs`/Orchestrator는 다음만 호출하면 됩니다:

```csharp
await using var host = RuntimeHost.Create(
    "middleware-spec.json",
    new RuntimeHostOptions
    {
        Transport = new RestTransportOptions
        {
            Variables = new Dictionary<string, string> { ["amrIP"] = "10.10.0.10", ["amrPort"] = "7777" },
            UserName = Environment.GetEnvironmentVariable("AMR_USER"),
            Password = Environment.GetEnvironmentVariable("AMR_PASSWORD"),
        },
        CallbackHost = "0.0.0.0",
        CallbackPort = 49001,
        SqliteDatabasePath = "Database/middleware.db",
    });

await host.StartAsync();
```

`host.Api`는 스펙 endpoint별 호출 메서드를, `host.CallbackBaseUrl`은 callback 호스트 실제
주소를 제공합니다. 생성물 전체가 컴파일되고 callback 수신/중복 억제까지 동작하는지는
`tools/generated-host-smoke.sh`가 CI에서 확인합니다.

## 아직 하지 않은 것

- OAuth2/refresh token, mTLS 클라이언트 인증서, 벤더별 서명
- WebSocket/MQTT/AMQP/OPC-UA/Modbus 실제 전송 구현
- Redis/PostgreSQL 기반 멱등 저장소
- OpenTelemetry/Prometheus exporter

이 항목들은 런타임 계약을 바꾸지 않고 어댑터/호스팅 계층으로 확장할 수 있습니다.
