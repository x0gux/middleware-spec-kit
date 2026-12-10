# Middleware Spec Kit

벤더 ACS/ECS 문서를 **구조화된 스펙(JSON)** 으로 입력받아, 미들웨어 코드 생성의 기준이 되는
스키마 + 예제 + 검증기 모음.

> 기반: `AxbisRobotics/Middleware_Library` 4개 벤더 브랜치(Dambach/Kuka/Omron/Tusk) 역분석.
> 브랜치 간 공통 구조(헥사고날 아키텍처)가 템플릿 후보, 차이 부분이 스펙 항목이 됨.

[![CI](https://github.com/x0gux/middleware-spec-kit/actions/workflows/ci.yml/badge.svg)](https://github.com/x0gux/middleware-spec-kit/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> 📖 **처음이신가요?** [스펙 작성 가이드](docs/spec-writing-guide.md) — 가상 벤더 SampleBot을
> 처음부터 끝까지 따라 만드는 예시 문서 (모든 필드 예시값 포함)

---

## 품질 보증 (자동화)

```bash
# Node 도구 테스트 35건 — 의존성 0 (node:test)
node --test tools/tests/*.test.mjs

# 유효 예제 통과 + 실패 예제 6건이 반드시 거절되는지
node tools/validate.mjs schema/middleware-spec.schema.json examples/tusk.middleware-spec.json examples/kuka.partial.middleware-spec.json

# C# 테스트 83건 (SpecGen 42 + Runtime 41, xUnit — net8.0/net10.0)
cd generator && dotnet test MiddlewareSpecKit.slnx

# 런타임 적합성 13검사만 실행
cd generator && dotnet test SpecGen.Runtime.Tests/SpecGen.Runtime.Tests.csproj \
  --filter "FullyQualifiedName~RuntimeConformanceTests"
```

푸시·PR마다 GitHub Actions가 전부 실행합니다 (`.github/workflows/ci.yml`):
Node 20/22 매트릭스 테스트, 유효/실패 예제 게이트, 실측 프레임 대조,
.NET 빌드 + xUnit + 런타임 적합성 13검사 + CLI 스모크(Tusk 스펙 → 20개 파일) +
**생성된 `RuntimeHost` 실제 실행 E2E**(HTTP callback 수신 + SQLite 멱등 중복 억제).

---

## 디렉터리 구조

```
middleware-spec-kit/
├── schema/
│   └── middleware-spec.schema.json   ← 스펙 정의 (JSON Schema draft 2020-12)
├── examples/
│   ├── tusk.middleware-spec.json     ← Tusk ACS 전체 예제 (실제 코드에서 추출)
│   ├── kuka.partial.middleware-spec.json ← KUKA K-MReS 부분 예제 (mission 기반, 구조가 다른 벤더)
│   ├── tutorial.middleware-spec.json ← 튜토리얼 완전 예제 — 스키마의 모든 필드 포함 (가이드용)
│   ├── invalid/                      ← 실패 예제 6건 (CI에서 "반드시 거절" 단정)
│   └── captures/                     ← 실측 캡처 샘플 (MachineStatus LEN 사례 + 튜토리얼 프레임)
├── docs/
│   ├── spec-writing-guide.md         ← 스펙 작성 가이드 (SampleBot 예제 따라 만들기)
│   └── runtime-conformance.md        ← 런타임 코어·적합성 테스트 사용 가이드
├── tools/
│   ├── validate.mjs                  ← 의존성 없는 JSON 검증기 (Node 내장만 사용)
│   ├── frame-check.mjs               ← 실측 캡처 프레임 vs 스펙 대조 검증기
│   ├── analyze-branches.mjs          ← 4벤더 브랜치 정규화 분석기
│   ├── generated-host-smoke.sh       ← 생성 RuntimeHost 실제 실행 E2E (콜백+SQLite 멱등)
│   └── tests/                        ← node:test 테스트 (검증기·디코드·CHK·종료코드 게이트)
├── generator/
│   ├── MiddlewareSpecKit.slnx
│   ├── SpecGen.Core/                 ← 공유 라이브러리 (스펙 POCO·검증·Scriban 생성, net8.0/net10.0)
│   ├── SpecGen.Core.Tests/           ← xUnit 테스트 (검증 규칙 표 + 템플릿 렌더)
│   ├── SpecGen.Runtime/              ← 스펙 기반 런타임 코어 (재시도·멱등·콜백·관측성)
│   ├── SpecGen.Runtime.Conformance/  ← 13개 적합성 검사 + InMemoryTransport
│   ├── SpecGen.Runtime.Tests/        ← xUnit 테스트 (런타임·전송·적합성)
│   ├── SpecGen/                      ← CLI 생성기
│   └── SpecEditor/                   ← WPF 스펙 편집기 (Windows)
└── README.md
```

---

## 스펙 섹션 ↔ 생성 대상 매핑

| 스펙 섹션 | 생성 대상 (Middleware_Library 기준) | 자동화율 |
|---|---|---|
| `meta` | 솔루션명, 네임스페이스, Desktop 로고 | 100% |
| `channels.*` | App.config, Network.Json, DI 등록, 인프라 클라이언트 골격, `restClient` → `RestTransportFactory` 연결 | ~70% |
| `endpoints[]` | `Shared/Contracts/Endpoints.cs` 상수 | 100% |
| `models[]` | `Shared/Contracts/ApiRequestModels.cs` 등 DTO | ~90% |
| `enums[]` | `Shared/Contracts/ApiEnums.cs` | 100% |
| `pushChannels[]` | WebSocket 구독 요청 페이로드 상수 | 100% |
| `callbacks[]` | `ProcessLogicCallbackHandler` 라우팅 + `HttpCallbackHost` HTTP 수신 (REST client 스펙 기준) | ~90% |
| `binaryProtocol` | 파서/빌더 프레임 코드 (ECS 스타일) | ~70% |
| `stateMapping[]` | `Application/ProcessLogic.cs` — MapXxxState 스위치 + 콜백 진입점 스텁 | 100% (시나리오 본문 수작업) |
| `identifierMapping` | NodeCodeResolver / 매핑 테이블 | ~80% |
| `timing` | 하트비트/재연결/폴링 파라미터 기본값 | 100% |
| `persistence` | `Database/schema.sql` + `provider=sqlite`면 멱등 테이블/`SqliteIdempotencyStore` 연결 | ~90% |
| `ui` | Desktop 프로젝트 (페이지 템플릿 선택) | ~95% |
| (스펙 밖) | `Application/ProcessLogic.cs` 시나리오 본문 | **수작업** (뼈대·스위치·런타임 연결은 자동) |

---

## 사용법

```bash
# 스펙 검증
node tools/validate.mjs schema/middleware-spec.schema.json examples/tusk.middleware-spec.json

# 결과
# ✅ examples/tusk.middleware-spec.json — 스펙 유효
```

### 검증기가 잡는 오류 예시

- 필수 섹션/속성 누락 (`meta.systemName` 등)
- enum 위반 (HTTP 메서드, auth.kind, 채널 종류)
- C# 식별자 규칙 위반 (`1BadName` → `^[A-Za-z][A-Za-z0-9]*$`)
- API 경로 형식 위반 (`/`로 시작해야 함)
- 수치 범위 위반 (pollIntervalMs ≥ 100 등)
- 스펙에 없는 속성 (additionalProperties=false — 오타 방지)

---

## 스펙 설계 시 반영된 실전 규칙 (Tusk_MW에서 배운 것)

스키마의 설명 필드와 기본값에 운영 교훈이 녹아 있음:

1. **`paged: true`** — pageSize 미지정 시 목록 누락되던 사고 → 조회 API 태깅
2. **`stringFromNumber`** — 상대가 숫자를 문자열로 보내는 경우 (agvExc)
3. **`lengthMode: fixed` + `lengthIncludesChk`** — 스펙 문서 LEN이 틀렸던 MachineStatus 사례
4. **`reloginOnRecover`** — ACS 재시작 후 세션 소실 → 복구 감지 시 재로그인
5. **`commFailureThreshold`** — 연속 3회 실패 → 끊김 판정 (로그 폭탄 방지)
6. **`alwaysCloseResponse`** — 콜백 핸들러 예외 시에도 resp.Close() 보장 (ACS 타임아웃 방지)
7. **`zombieDetection.noBytesTimeoutMs`** — 반개방 소켓 감지 (무응답 = 좀비)
8. **`identifierMapping.nodeCode.mode: basePlusNumber`** — 노드명 물리 번호 파싱 (배열 순번 버그 방지)
9. **`priorityBands`** — 구간 폭 > 세부조정 범위 원칙 (우선순위 역전 방지)
10. **`specDocVerified`** — 문서를 실기 트래픽으로 검증했는지 표시 (검증 전 배포 금지 게이트)

---

## 다음 단계 (로드맵)

1. ✅ **1단계 — 스펙 스키마 설계** (완료: 이 문서)
2. ✅ **2단계 — 템플릿 추출 + 생성기** (완료: `generator/SpecGen.Core` + CLI)
3. ✅ **3단계 — 스펙 편집기 폼** (완료: `generator/SpecEditor` — WPF)
4. ✅ **4단계 — 확장 템플릿 (채널 계열)** (완료: MQTT/AMQP/OPC-UA/Modbus 12종)
5. ✅ **5단계 — 실측 검증 도구** (완료: `tools/frame-check.mjs`)
6. ✅ **6단계 — 런타임 코어 + 적합성 테스트** (완료: `SpecGen.Runtime` + `SpecGen.Runtime.Conformance`)
7. **7단계(후보)** — Enterprise(Client/Server) 계열 템플릿, Desktop UI 템플릿, Orchestrator 부분 생성

---

## 6단계 결과: 런타임 코어 + 적합성 테스트

> 스펙을 문서/코드 생성 입력으로만 쓰면 실행 시 재시도·멱등·콜백 응답 규칙이 다시 흩어집니다.
> `SpecGen.Runtime`은 스펙을 **실행 계약**으로 사용해 이 규칙을 한 곳에 고정합니다.

```
SpecGen.Runtime
├── SpecContract          endpoint/callback/stateMapping 조회 (문자열 하드코딩 금지)
├── MiddlewareRuntime     outbound 호출 + inbound 콜백 + 생명주기
├── RetryPolicy           지수 백오프, transient/permanent/timeout 분류
├── IdempotencyStore      동일 키 1회 처리 + in-flight 충돌 차단 (메모리/SQLite)
├── RuntimeMetrics        성공/실패/재시도/타임아웃/중복 계측
├── HttpCallbackHost      Kestrel HTTP callback 수신 + 중복 재응답
├── RestTransportFactory  baseUrl 변수 해석 + auth kind → transport 조립
├── LoginSessionAuthenticator 로그인 세션 쿠키/토큰 + 401 재로그인
└── IRuntimeTransport     REST/WebSocket/MQTT/AMQP/OPC-UA/Modbus 어댑터 경계
```

- `HttpRestTransport` — JSON REST 어댑터 (요청별 타임아웃, 실패 분류)
- `RestTransportFactory` — `none`/`apiKey`/`loginSession` 자동 조립, `{amrIP}` 변수 해석
- `LoginSessionAuthenticator` — `Set-Cookie`/bearer 토큰, 401 시 재로그인 후 1회 재전송
- `HttpCallbackHost` — 스펙 callback 경로 자동 매핑, `X-Idempotent-Replay` 중복 표시
- `SqliteIdempotencyStore` — 프로세스 재시작 후에도 성공 응답 재사용, lease 기반 인수
- `SpecGen.Runtime.Conformance` — `InMemoryTransport` + **13개 적합성 검사**
- `SpecGen.Runtime.Tests` — xUnit **41건** (재시도·멱등·콜백·HTTP 호스트·인증·Tusk end-to-end·적합성)

```csharp
var transport = RestTransportFactory.Create(spec, new RestTransportOptions
{
    Variables = new Dictionary<string, string>
    {
        ["amrIP"] = "10.10.0.10",
        ["amrPort"] = "7777",
    },
    UserName = "operator",
    Password = Environment.GetEnvironmentVariable("TUSK_PASSWORD")!,
});

await using var runtime = new RuntimeBuilder(spec)
    .UseTransport(transport)
    .UseOptions(new RuntimeOptions
    {
        RetryPolicy = new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.FromMilliseconds(200) },
        // 운영 배포 시 true — 실기 검증 전 배포 금지 게이트
        RequireSpecVerified = false,
    })
    .UseCallbackHandler((ctx, ct) => Task.FromResult(new CallbackResponse(200, new { code = 200 })))
    .Build();

await runtime.StartAsync();
var response = await runtime.InvokeAsync("CreateTask", new { task_id = "T-001" },
    new RuntimeCallOptions { IdempotencyKey = "task-T-001" });
```

적합성 검사는 특정 전송 구현에 묶이지 않습니다. `ConformanceHarness` 팩토리만 제공하면
새 런타임/어댑터 구현도 동일한 13개 규칙으로 검증할 수 있습니다.
자세한 사용법은 [런타임·적합성 가이드](docs/runtime-conformance.md)를 참고하세요.

---

## 5단계 결과: 실측 프레임 검증 도구 (tools/frame-check.mjs)

> 근거: "문서를 맹신하지 말고 실장비 캡처(hex)로 검증하라" — MachineStatus LEN 사례
> (스펙 문서 LEN=0x0C, 실측 필드 합계 0x0B → 문서 자체가 1바이트 어긋남)

### 사용법

```bash
# 캡처 파일(줄당 1프레임) 검증
node tools/frame-check.mjs examples/tusk.middleware-spec.json examples/captures/machinestatus-actual.hex

# hex 문자열 직접 입력
node tools/frame-check.mjs examples/tusk.middleware-spec.json "02 4D 0B 01 03 ED ..."
```

### 검증 항목

| 항목 | 내용 |
|---|---|
| STX/ETX | 스펙 framing 값과 일치 |
| 메시지 인식 | MSG_ID(msgIdOffset 기준) → 스펙 messages 매핑, 미정의 시 경고 |
| 길이 (fixed) | 실측 총 길이 vs totalLength — 불일치 시 FAIL |
| 길이 (computed) | LEN 기준 총 길이 일치 + **LEN vs 필드 정의 합계 교차 검증** |
| CHK | xor/sum 검증 + crc16(CCITT-FALSE) 2바이트 대조 |
| 필드 디코드 | 각 필드의 오프셋/타입으로 디코드 미리보기 (u8/u16/u32/ascii/bcd) |

### MachineStatus 사례 재현 — 도구가 잡아내는 것

```
⚠ LEN 바이트 0x0C ≠ 필드 합계 0x0B — 문서 오류 패턴(MachineStatus LEN 사례).
  fixed 모드라 처리에는 영향 없음
```

- 실측(LEN=0x0B) → **PASS** → `specDocVerified=true` 갱신 근거
- 문서값(LEN=0x0C) → **WARN** — 문서와 필드 정의의 어긋남을 정확히 지목
- CHK 손상 → **FAIL** (종료코드 1 — CI 게이트로 사용 가능)

### 개발 중 자기 검증 사례

테스트 데이터를 잘못 만들어(CHK 계산에 LEN 누락) 도구가 즉시 `CHK 불일치`를 보고 —
도구 자체가 테스트 데이터의 오류를 잡아내는 것으로 정합성 입증.

---

## 3단계 결과: WPF 스펙 편집기 (generator/SpecEditor)

### 구조

```
generator/
├── MiddlewareSpecKit.sln
├── SpecGen.Core/            ← 공유 라이브러리 (스펙 POCO + 검증 + Scriban 생성, 템플릿 임베디드)
│   ├── Spec.cs              ← 스펙 POCO (JsonExtensionData로 미편집 섹션 보존)
│   ├── SpecService.cs       ← Load/Save/Validate (오류+경고 2단계)
│   └── CodeGenerator.cs     ← 템플릿 렌더 + Network.Json 바인딩 + 중복 검사
├── SpecGen/                 ← CLI (검증 실패 시 생성 차단, --skip-validate로 강제)
└── SpecEditor/              ← WPF 편집기 (Windows에서 실행, macOS에서도 빌드 가능)
```

### 편집기 기능

- **열기/저장** — middleware-spec.json (camelCase, 원본 라운드트립 보존)
- 탭: 기본정보 · Endpoints 그리드 · Callbacks 그리드 · 푸시채널 그리드 · 모델+프로퍼티 마스터-디테일 · 열거형+값 · 통신 파라미터
- **[검증]** — 오류(식별자 규칙/경로 형식/참조 무결성/중복 ID/최소값) + 경고(중복 경로, 미검증 문서)를 하단 목록 표시
- **[생성...]** — 검증 통과 시에만 폴더 선택 → SpecGen.Core로 코드 생성, 파일별 결과 표시
- 미편집 섹션(binaryProtocol, identifierMapping, stateMapping, persistence 등)은 JSON 원본 그대로 보존

### 실행 방법 (Windows)

```bash
cd generator/SpecEditor
dotnet run
```

> 개발은 macOS에서 `dotnet build`로 검증(EnableWindowsTargeting)했으며, 실행은 Windows 필요.

### 검증기 규칙 (SpecService.Validate)

| 종류 | 규칙 |
|---|---|
| 오류 | meta 필수, C# 식별자 패턴, 경로 `/` 시작, HTTP 메서드, kind/타입 화이트리스트, enumRef/modelRef 참조 무결성, 중복 ID/이름, stateMapping `*` 1개, 타이밍 최소값, 포트 형식 |
| 경고 | specDocVerified=false(배포 금지 게이트), 중복 경로(endpoint↔callback), paged인데 응답모델 없음 |

---

## 2단계 결과: Scriban 생성기 (generator/SpecGen)

### 브랜치 정규화 분석 (tools/analyze-branches.mjs)

벤더 토큰(이름/로고) 치환 후 남는 차이로 측정한 4브랜치 비교:

| 판정 | 파일 수 | 의미 |
|---|---|---|
| 완전동일 | 9 | 무변경 복사 템플릿 |
| 고템플릿(≤20% 차이) | 20 | 소량 치환만으로 생성 가능 (Ports, MQTT/AMQP/PLC/Enterprise 클라이언트 등) |
| 부분(21~60%) | 18 | 골격 생성 + 부분 수작업 (Orchestrator, MainWindow, AMR 어댑터) |
| 벤더전용(>60%) | 12 | 수작업 영역 (Contracts 모델 전부, ProcessLogic, map_Default.json) |

### 생성기 사용법

```bash
cd generator/SpecGen
dotnet run -- ../../examples/tusk.middleware-spec.json <출력디렉터리>
```

템플릿 23종 — 기본 8종 + 채널 계열 12종 + 런타임 연결 3종, `generator/SpecGen.Core/Templates/`에 있으며
어셈블리 임베디드 리소스로 로드됩니다:
`Endpoints.cs` · `ApiEnums.cs` · `ApiRequestModels.cs` · `ApiResponseModels.cs` · `ProcessLogic.cs` · `Network.Json` · `schema.sql` · `README.generated.md` + MQTT/AMQP/OPC-UA/Modbus Port·Adapter·Client 12종 +
`GeneratedApiClient.cs` · `ProcessLogicCallbackHandler.cs` · `RuntimeHost.cs`(REST client 스펙 전용)

### 검증 결과 (tusk.middleware-spec.json 기준)

- **실제 Tusk 브랜치 API 경로 커버리지: 17/17 (100%)**
- Endpoints.cs 코드 구조 일치율: 76% (차이 = WebSocketRequestPayloads 클래스 등 보조 요소)
- KUKA 스펙으로도 동일 파이프라인 동작 (크로스벤더 재사용 입증) —
  생성된 `SubmitMissionRequestBody`는 실제 KUKA 브랜치와 필드·기본값("KUKA", 50, MissionType.MOVE)까지 일치
- 생성기 내장 품질 검사: 중복 경로/ID 경고 (예: endpoint와 callback에 같은 path 등록 시)

### 생성기 개발 중 발견한 스키마 개선사항 (검증 사이클이 작동한 사례)

1. `portOrRef` 타입 — `{amrServerPort}` 형태의 설정 키 참조 허용
2. `modelRef` — 배열 래퍼 모델(TaskInfoList → TaskInfo) 참조
3. Scriban `||`는 boolean 반환 — JSON 키 coalescing은 if/else로 구현
4. enum 프로퍼티는 const-string 클래스 매칭을 위해 C# `string` 타입으로 생성
5. 속성명과 enum 타입명이 같으면(MissionType 프로퍼티 + MissionType enum) 전역 한정자로
   `global::<namespace>.<Enum>.VALUE.ToString()` 생성 — 인스턴스 컨텍스트 충돌(CS0236) 방지

---

## 생성 미들웨어가 SpecGen.Runtime에 실제로 붙는 구조

`channels.restClient.enabled=true`인 스펙은 뼈대 코드만 남지 않습니다.
생성기가 다음 3종을 추가로 만들고, 미들웨어에서 `SpecGen.Runtime`을 실제로 사용합니다:

| 생성 파일 | 역할 |
|---|---|
| `Middleware/Hosting/RuntimeHost.cs` | 조립 지점. `RestTransportFactory` → `RuntimeBuilder` → `MiddlewareRuntime` → `HttpCallbackHost`/멱등 저장소 연결 |
| `Middleware/Hosting/GeneratedApiClient.cs` | 스펙 endpoint별 메서드 생성. `host.Api.CreateTaskAsync(request)`처럼 런타임 경유로 호출 |
| `Middleware/Hosting/ProcessLogicCallbackHandler.cs` | HTTP callback 본문을 모델로 역직렬화해 생성된 `ProcessLogic.OnXxxAsync`로 라우팅 |

호스트 실행 코드는 이제 `Program.cs`/Orchestrator에서 3줄이면 됩니다:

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
        CallbackPort = 49001,              // 스펙이 {placeholder}면 실제 포트 주입
        SqliteDatabasePath = "Database/middleware.db",
    });

await host.StartAsync();
```

- **인바운드**: `channels.restListener.enabled=true`면 Kestrel `HttpCallbackHost`가 callback 경로를
  자동 매핑하고, 스펙 `successResponse`를 담은 HTTP 응답을 항상 닫습니다.
- **중복 억제**: HTTP `Idempotency-Key`가 같은 callback은 `X-Idempotent-Replay: true`로 재응답합니다.
- **SQLite 멱등 저장소**: `persistence.provider=sqlite`면 `Database/schema.sql`에 `specgen_idempotency`
  테이블이 함께 생성되고, outbound/callback 응답이 파일에 보존됩니다(프로세스 재시작 후에도 재사용).
  `SqliteDatabasePath = null`로 바꾸면 메모리 저장소로 폴백합니다.
- **옵트인 게이트**: callback 호스트는 `channels.restListener.enabled`, SQLite 저장소는
  `persistence.provider=sqlite`를 기본값으로 사용합니다. 강제로 모든 벤더에 붙지 않습니다.
- 검증: `tools/generated-host-smoke.sh`가 최소 스펙을 생성 → 임시 프로젝트로 컴파일 →
  생성된 `RuntimeHost`를 실제 실행해 callback 수신 + 중복 억제까지 확인합니다.

---

## 4단계 결과: 채널 계열 템플릿 12종 (Port/Adapter/Client)

### 정규화 분석이 밝힌 사실

고템플릿 20종의 실제 차이는 **주석 표현·공백·상수 2~4개** 수준이었음:

| 파일 | 브랜치 간 실제 차이 |
|---|---|
| IMQTTPort/IModbusPort | 주석 문구만 (구독↔토픽 구독 등) — 코드 100% 동일 |
| OPCUAClient | 공백 1개 |
| MQTTClient/AMQPClient | **상수 2개씩** (DefaultClientId "HMI"↔"KukaHMI", 구독 토픽/큐) |
| 나머지 Adapter들 | 주석·빈 줄 |

→ **Tusk 브랜치를 표준 템플릿으로 채택**, 유일한 파라미터는 MQTT/AMQP 식별 상수.

### 추가된 템플릿 (채널 게이팅 — spec.channels.X.enabled가 true일 때만 생성)

| 채널 | 생성 파일 (3종씩) |
|---|---|
| mqtt | Ports/IOT/IMQTTPort.cs · Adapters/IOT/MQTTAdapter.cs · Infrastructure/IOT/MQTTClient.cs |
| amqp | Ports/IOT/IAMQPPort.cs · Adapters/IOT/AMQPAdapter.cs · Infrastructure/IOT/AMQPClient.cs |
| opcua | Ports/Plc/IOpcuaPort.cs · Adapters/Plc/OPCUAAdapter.cs · Infrastructure/Plc/OPCUAClient.cs |
| modbus | Ports/Plc/IModbusPort.cs · Adapters/Plc/MODBUSAdapter.cs · Infrastructure/Plc/MODBUSClient.cs |

### 검증 결과

- Tusk 스펙 생성 20개 파일 (기본 8 + MQTT/OPC-UA/Modbus 9 + 런타임 연결 3, AMQP 비활성→미생성 ✓)
- **실제 Tusk 브랜치와 채널 템플릿 8/9 바이트 수준 완전일치**
  - MQTTClient 1개만 의도된 차이: 스펙의 clientId("TuskHMI")/토픽 주입
- BOM 유무도 템플릿 원본 그대로 재현 (OPCUAAdapter만 BOM 보유 — 감지 후 재현)
- 네임스페이스는 `{{ spec.meta.rootNamespace }}`로 파라미터화

> 생성된 채널 파일은 Axbis의 `Core.Network` NuGet 패키지(이벤트 인자 타입 등)를 참조하므로
> 그 환경에서 컴파일됨 — 스펙 킷 자체 빌드에는 불필요.

---

## 라이선스

[MIT](LICENSE) — 벤더 실무 적용·수정·재배포에 제약이 없습니다.
기여 방법은 [CONTRIBUTING.md](CONTRIBUTING.md), 변경 이력은 [CHANGELOG.md](CHANGELOG.md)를 참고하세요.
