# 스펙 작성 가이드 — SampleBot 예제로 처음부터 끝까지

이 문서는 가상의 AGV 벤더 **SampleBot**의 정의서를 받았다고 가정하고,
미들웨어 스펙을 처음부터 끝까지 따라 만들어 보는 예시 문서입니다.

- 완성본(모든 필드 포함): [`examples/tutorial.middleware-spec.json`](../examples/tutorial.middleware-spec.json)
- 이 스펙은 **검증기 통과 + 코드 17개 파일 생성(런타임 연결 3종 포함) + 실측 프레임 대조 PASS**까지 확인된 상태입니다.

```
가정한 상황: "SampleBot ACS" API 정의서 v1.0 수령
  - REST API (작업 생성/조회/취소) + 콜백(결과 통보) + WebSocket 푸시
  - MQTT 상태 토픽, OPC-UA PLC 연동
  - 바이너리 하트비트/상태보고 프로토콜 (TCP)
  - 작업 로그를 SQLite에 기록
```

작성 도구는 WPF 편집기(`generator/SpecEditor`)를 기준으로 하고, 각 절의 표에
**필드 / 예시 값 / 설명**을 정리했습니다. 편집기가 편집하지 않는 섹션(채널·바이너리
프로토콜 등)은 JSON을 직접 편집합니다 — 저장 시 원본이 보존됩니다.

---

## 1. 기본정보 탭 (meta)

| 필드 | 예시 값 | 설명 |
|---|---|---|
| 벤더명 (vendorName) | `SampleBot` | Tusk/KUKA/Omron/Dambach를 드롭다운에서 고르면 프리셋 기본값이 채워짐. 신규 벤더는 직접 입력 |
| 시스템명 (systemName) | `SampleBot ACS` | 상대 시스템 제품명. 생성 주석에 사용 |
| 근거 문서 (specDoc) | `SampleBot API v1.0` | 생성된 Endpoints.cs 주석에 기록 — "이 스펙의 근거" 추적용 |
| 실기 검증 완료 (specDocVerified) | `☐ 체크 안 함` | **실측 대조 전 절대 체크 금지** — 미체크면 배포 금지 경고 (게이트) |
| 프로젝트명 (projectName) | `SampleBot_Middleware` | 생성될 솔루션명 |
| 루트 네임스페이스 (rootNamespace) | `Middleware` | 생성 코드 전체의 namespace |
| 로고 파일 (logoFile) | `SAMPLEBOT_Logo.png` | Desktop UI 로고. *편집기 밖 JSON에서 관리* |

---

## 2. Endpoints 탭 — MW가 상대 시스템으로 호출 (endpoints[])

| 필드 | 예시 1 | 예시 2 | 예시 3 | 설명 |
|---|---|---|---|---|
| ID (id) | `CreateTask` | `GetTaskList` | `CancelTask` | C# 상수명. 영문자 시작 영숫자만 |
| 그룹 (group) | `task` | `task` | `task` | 드롭다운: task/storage/map/robot/alarm/container/policy/system |
| 메서드 (method) | `POST` | `GET` | `POST` | 드롭다운: GET/POST/PUT/DELETE |
| 경로 (path) | `/rpc/task/create` | `/rpc/task/list` | `/rpc/task/cancel` | 반드시 `/`로 시작 |
| 요청모델 (requestModel) | `CreateTaskRequestBody` | *(비움)* | *(비움)* | 모델 탭에서 만든 이름 |
| 응답모델 (responseModel) | `AcsResponse` | `TaskInfoList` | `AcsResponse` | 모델 탭에서 만든 이름 |
| 페이징 (paged) | ☐ | ☑ | ☐ | 목록 조회면 체크 — pageQuerySize 누락 사고 방지 태그 |
| 설명 (description) | `AGV 작업 생성` | `작업 목록 조회 — paged=true이므로 timing.pageQuerySize 필수` | `작업 취소 — 요청 본문 없음` | 정의서 근거를 남기면 이력 추적에 유리 |

> 팁: 버전업(GET→POST 전환 등) 때 엔드포인트를 삭제하지 말고 설명에 이력을 남기세요.

---

## 3. Callbacks 탭 — 상대 시스템이 MW로 호출 (callbacks[])

MW가 HTTP **서버** 역할을 합니다. 상대가 기대하는 "성공 응답 형식"을 정의서에서 반드시 확인하세요.

| 필드 | 예시 값 | 설명 |
|---|---|---|
| ID (id) | `FeedbackTask` | C# 상수명 |
| 메서드 (method) | `POST` | 드롭다운: GET/POST/PUT |
| 경로 (path) | `/callback/feedback` | `/`로 시작. Endpoints와 겹치면 "중복 경로" 경고 |
| 요청모델 (requestModel) | `FeedbackRequest` | 필수 — 콜백 본문을 파싱할 모델 |
| 성공 응답 (successResponse) | `{"code": 200, "msg": "success"}` | 상대가 정상으로 인정하는 응답 본문 (기록용) |
| 미정의 경로 응답 (unknownPathResponse) | `"404"` | 정의되지 않은 경로에 404/200 중 응답 선택 |
| 설명 (description) | `작업 결과 콜백 — 응답을 닫지 않으면 상대가 타임아웃까지 대기` | alwaysCloseResponse 패턴과 연결 |

---

## 4. 푸시채널 탭 — WebSocket 구독 (pushChannels[])

| 필드 | 예시 값 | 설명 |
|---|---|---|
| ID (id) | `TaskPush` | C# 상수명 |
| 경로 (path) | `/ws/task` | 구독 요청을 보낼 WebSocket 경로 |
| 페이로드 (requestPayload) | `all_task` | **정의서의 원문 payload 문자열** — 변경 없이 그대로 |
| 응답모델 (responseModel) | `TaskInfoList` | 푸시되는 데이터의 모델 |
| 설명 (description) | `작업 목록 실시간 푸시 — 재연결 시 자동 재구독` | |

---

## 5. 모델 탭 (models[]) — 요청/응답 DTO

왼쪽에서 모델을 만들고, 오른쪽에서 프로퍼티를 편집합니다.

### 모델 목록

| 이름 (name) | 종류 (kind) | 설명 |
|---|---|---|
| `CreateTaskRequestBody` | `request` | 작업 생성 요청 본문 |
| `TaskOption` | `dto` | 부가 옵션 (중첩 구조) |
| `TaskItem` | `dto` | 운반 항목 |
| `AcsResponse` | `response` | 공통 응답 래퍼 (code/msg) |
| `TaskInfo` | `response` | 작업 정보 |
| `TaskInfoList` | `response` | **배열 래퍼** — array=true, modelRef=`TaskInfo` → `List<TaskInfo>` 생성 |
| `FeedbackRequest` | `request` | 콜백 본문 |

### 프로퍼티 — 타입별 예시를 전부 담은 `CreateTaskRequestBody`

| 이름 | JSON키 | 타입 | 항목타입 | enum참조 | 모델참조 | Nullable | 기본값 | 기타 | 설명 |
|---|---|---|---|---|---|---|---|---|---|
| `TaskId` | `task_id` | `string` | | | | | | required=☑ | 정의서 원문 키는 task_id |
| `MissionType` | | `enum` | | `MissionType` | | | `MOVE` | | enum 기본값은 `MissionType.MOVE.ToString()` 형태로 생성 |
| `Priority` | | `int` | | | | | `50` | | |
| `CarryCount` | | `long` | | | | ☑ | | | 장기 카운터는 long |
| `WeightKg` | | `double` | | | | ☑ | | | |
| `AutoStart` | | `bool` | | | | | `true` | | |
| `DueTime` | | `datetime` | | | | ☑ | | | |
| `StationId` | | `string` | | | | | | stringFromNumber=☑ | 상대가 숫자를 문자열로 보내는 경우 대응 |
| `Option` | | `object` | | | `TaskOption` | | | | 중첩 모델 참조 |
| `Tags` | | `array` | `string` | | | | | | 문자열 배열 |
| `Items` | | `array` | `object` | | `TaskItem` | | | | 모델 배열 |

### 다른 모델의 프로퍼티

- `AcsResponse`: `Code` (int, 응답 코드), `Msg` (string, 응답 메시지)
- `TaskInfo`: `TaskId` (jsonName `task_id`, string), `State` (enum → `TaskState`), `CreatedAt` (jsonName `created_at`, datetime, Nullable)
- `TaskItem`: `Barcode` (jsonName `barcode`), `Quantity` (int, 기본값 1)
- `TaskOption`: `Key`, `Value` (string)
- `FeedbackRequest`: `TaskId` (task_id, required), `ResultType` (enum → `FeedbackType`), `Message`

> 참조 무결성이 검사됩니다: enumRef/modelRef는 실제 존재하는 이름이어야 하며,
> 어긋나면 검증 오류로 **생성이 차단**됩니다.

---

## 6. 열거형 탭 (enums[])

const-string 클래스로 생성됩니다 (사용 예: `MissionType.MOVE.ToString()`).

| 이름 | 값 (이름 = 원문값) | 설명 |
|---|---|---|
| `MissionType` | `MOVE` = `"MOVE"` · `ROTATE` = `"ROTATE"` · `DOCK` = `"DOCK"` | wireValue는 **정의서 원문 그대로** (여기선 문자열) |
| `TaskState` | `RUNNING` = `1` · `PAUSED` = `2` · `DONE` = `3` · `ERROR` = `-1` | 상대가 숫자 코드로 전송 — wireValue에 숫자도 허용 |
| `FeedbackType` | `SUCCESS` = `"success"` · `FAIL` = `"fail"` | 콜백 처리 결과 |

---

## 7. 통신 파라미터 탭 (timing)

| 필드 | 예시 값 | 설명 |
|---|---|---|
| 하트비트 주기 (heartbeatIntervalMs) | `3000` | 3초마다 하트비트 |
| 타임아웃 횟수 (heartbeatTimeoutCount) | `3` | 연속 3회 미응답 → 끊김 판정 (로그 폭탄 방지) |
| 재연결 지연 (reconnectDelayMs) | `3000` | 끊긴 뒤 재시도 대기 |
| HTTP 타임아웃 (httpTimeoutSeconds) | `5` | 요청 1개 최대 대기 |
| *(HTTP 연결 타임아웃)* httpConnectTimeoutSeconds | `3` | *편집기 밖 JSON* |
| *(풀 생존시간)* pooledConnectionLifetimeMinutes | `1` | *편집기 밖 JSON* |
| 폴링 주기 (pollIntervalMs) | `2000` | 최소 100 — 장비 부하 주의 |
| *(IO 폴링)* ioPollIntervalMs | `100` | *편집기 밖 JSON* |
| 페이지 크기 (pageQuerySize) | `200` | **paged=true인 조회 API에 필수** — 누락 시 목록이 잘리는 사고 방지 |

---

## 8. 편집기 밖 섹션 — JSON 직접 편집

편집기는 위 탭만 편집합니다. 아래 섹션은 `middleware-spec.json`을 에디터로 직접
편집하세요. **저장 시 편집기가 이 섹션들을 원본 그대로 보존**합니다.
완성본은 [tutorial 스펙](../examples/tutorial.middleware-spec.json)을 참고하세요.

### channels — 통신 채널 (disabled 채널은 코드 미생성)

| 경로 | 예시 값 | 설명 |
|---|---|---|
| `restClient.enabled / baseUrl` | `true` / `http://{amrIP}:{amrPort}` | `{키}`는 Network.Json 런타임 바인딩. **enabled=true면 `RuntimeHost`/런타임 연결 3종도 생성** |
| `restClient.auth.kind` | `loginSession` | loginSession / apiKey / none. 자격 증명은 스펙에 넣지 않고 `RuntimeHostOptions.Transport`로 주입 |
| `restClient.auth.loginPath` | `/login` | 로그인 엔드포인트 |
| `restClient.auth.reloginOnRecover` | `true` | ACS 재시작 후 세션 소실 → 재로그인 |
| `restClient.commFailureThreshold` | `3` | 연속 실패 N회 → 끊김 판정 |
| `restListener.enabled / port` | `true` / `"{amrServerPort}"` | 포트는 정수 또는 `{설정키}` 문자열. enabled=true면 `HttpCallbackHost`가 callback 경로를 수신 |
| `restListener.alwaysCloseResponse` | `true` | 예외 시에도 resp.Close() — 상대 타임아웃 방지 |
| `websocketClient.enabled / url / reconnectDelayMs` | `true` / `ws://{amrIP}:{amrPort}/ws` / `3000` | |
| `tcpBinary.enabled / role / port` | `true` / `"server"` / `9100` | role: server(Listen) / client(Connect) |
| `tcpBinary.zombieDetection.noBytesTimeoutMs` | `30000` | 이 시간 동안 바이트 0 → 반개방 소켓(좀비) 판정, 0=비활성 |
| `mqtt.*` | enabled=true, clientId=`SampleHMI`, topics=`["samplebot/+/status"]`, defaultSubscribeTopic=`samplebot/example/signal` | MQTTClient.cs의 상수로 생성 |
| `amqp.*` | enabled=false, connectionName=`SampleAmqp`, defaultSubscribeQueue=`samplebot.example.signal` | 비활성 → 관련 파일 미생성 |
| `opcua.*` | enabled=true, host=`10.10.0.50`, port=`4840`, nodeIds=`["ns=2;s=SampleBot.Status"]` | |
| `modbus.*` | enabled=false, registers: `statusWord`@100(holdingRegister) 등 | kind: coil/discreteInput/holdingRegister/inputRegister |

### binaryProtocol — 바이너리 프로토콜 (REST-only면 생략)

프레임 구조: `[STX][TYPE][LEN][SEQ][MSG_ID...][DATA...][CHK][ETX]`

| 경로 | 예시 값 | 설명 |
|---|---|---|
| `framing.stx / etx` | `2` / `3` | 프레임 시작/종료 바이트 |
| `framing.chkAlgorithm` | `xor` | xor / sum / crc16(CCITT-FALSE) / none |
| `framing.chkRange` | `TYPE..DATA` | CHK 계산 범위 |
| `framing.endianness` | `big` | big / little |
| `framing.maxFrameSize` | `255` | |
| `framing.lengthOffset / msgIdOffset` | `2` / `4` | LEN·MSG_ID 위치 (기본 4: STX/TYPE/LEN/SEQ 다음) |
| `framing.lengthIncludesChk` | `false` | **Tusk 사례**: CHK 포함 여부를 스펙과 실기가 달랐던 항목 |
| `messages[].id / name / direction` | `257` / `HeartBeat` / `both` | direction: mw->peer / peer->mw / both |
| `messages[].ack` | `required` 또는 `none` | StatusReport는 required, HeartBeat는 none |
| `messages[].lengthMode` | `computed` / `fixed` | fixed면 LEN 무시하고 totalLength 고정 처리 (MachineStatus 사례) |
| `messages[].totalLength` | `17` | lengthMode=fixed일 때 전체 프레임 길이 |
| `messages[].fields[]` | 아래 표 | |

HeartBeat 필드 (computed): `seq` @6 len1 u8 · `timestamp` @7 len4 u32
StatusReport 필드 (fixed, totalLength 17): `state` @6 u8 · `unitId` @7 len4 ascii `"SB-1"` · `cycleCount` @11 len4 u32

이에 맞춘 캡처(`examples/captures/samplebot-tutorial.hex`)로 실측 대조를 하면:

```
✅ PASS  HeartBeat — STX/ETX/LEN/CHK 일치, seq=1, timestamp=100 디코드
✅ PASS  StatusReport — lengthMode=fixed 17바이트 일치, CHK 0x0B 일치
결과: 2개 프레임 — PASS 2 / FAIL 0 → specDocVerified=true 갱신 근거 충족
```

> 실습 팁: 캡처의 CHK 바이트를 하나만 바꿔보세요. 도구가 즉시
> `CHK 불일치 — FAIL(종료코드 1)`로 잡아냅니다. 이 검증 예제를 만드는 과정에서도
> 실제로 CHK를 잘못 계산했다가 도구가 잡아줬습니다.

### stateMapping — 상태 번역 (MapTaskState)

| entity | from (상대 값) | to (내부 코드) |
|---|---|---|
| task | `RUNNING` | `Running` |
| task | `PAUSED` | `Paused` |
| task | `DONE` | `Completed` |
| task | `*` | `Unknown` — 폴백은 **최대 1개** |

### identifierMapping — 식별자 번역

| 경로 | 예시 값 | 설명 |
|---|---|---|
| `nodeCode.mode` | `basePlusNumber` | explicit(테이블) / basePlusNumber(`"N-7"`→base+7-1 패턴) / function |
| `nodeCode.base` | `100` | 배열 순번 버그 대신 물리 번호 파싱 |
| `priorityBands[]` | `{"name": "emergency", "value": 1, "note": "긴급 주문"}` 등 | 구간 폭 > 세부조정 범위 원칙 |

### persistence — 로그 DB (schema.sql 생성)

| 경로 | 예시 값 | 설명 |
|---|---|---|
| `provider` | `sqlite` | sqlite / sqlserver / postgresql. **`sqlite`면 `specgen_idempotency` 멱등 테이블이 schema.sql에 추가되고 `SqliteIdempotencyStore`가 연결됨** |
| `backup.method / scheduleCron` | `vacuumInto` / `"0 3 * * *"` | 매일 03시 백업 |
| `tables[].columns[]` | `task_logs`: id(INTEGER, PK, AUTOINCREMENT), task_id/state(TEXT), created_at(DATETIME) | |

### ui — Desktop 화면

| 경로 | 예시 값 | 설명 |
|---|---|---|
| `ui.title` | `SampleBot Monitor` | |
| `ui.pages[]` | `Dashboard(monitor)` · `Control(control)` · `Settings(settings)` | kind: monitor/control/settings 템플릿 선택 |

---

## 9. 검증 → 생성 → 실측 → 배포 (체크리스트)

```
① 스펙 작성       ← 이 가이드 + 편집기 (탭별로 문서 내용을 옮겨 적기)
② [검증] F5      ← 오류(✗)를 모두 제거. 경고(⚠)는 확인 권장
③ [⚙ 코드 생성]  ← 검증 통과 시에만 가능. SampleBot 예제는 17개 파일 생성(런타임 연결 3종 포함)
④ 실측 대조      ← node tools/frame-check.mjs <스펙> <캡처.hex> — FAIL 없어야
⑤ 실기 검증 체크  ← 기본정보 탭 '실기 검증 완료' 체크 → 배포 허용
```

CLI로 하는 검증/생성:

```bash
# 스키마 검증 (실패 시 종료코드 1)
node tools/validate.mjs schema/middleware-spec.schema.json examples/tutorial.middleware-spec.json

# 코드 생성 (검증 실패 시 차단)
cd generator/SpecGen && dotnet run -- ../../examples/tutorial.middleware-spec.json <출력폴더>

# 실측 프레임 대조 (CHK 손상 시 종료코드 1 — CI 게이트)
node tools/frame-check.mjs examples/tutorial.middleware-spec.json examples/captures/samplebot-tutorial.hex
```

### ③ 코드 생성 — 무엇이 어디에 생기나

생성기는 **스펙에 정의된 것만** 만듭니다. 튜토리얼 스펙(mqtt+opcua 활성)의 출력 트리:

```
출력폴더/
├── README.generated.md                              ← 항상 (조립 가이드·외부 의존성 체크리스트)
├── Database/schema.sql                              ← 항상 (persistence)
├── Desktop/Files/Network.Json                       ← 항상 (channels/timing 바인딩)
└── Middleware/
    ├── Shared/Contracts/                            ← 항상 (endpoints/models/enums)
    │   ├── Endpoints.cs · ApiEnums.cs
    │   └── ApiRequestModels.cs · ApiResponseModels.cs
    ├── Application/ProcessLogic.cs                  ← 항상 (상태 스위치 + 진입점·유형별 분기 뼈대)
    ├── Application/Ports/IOT/IMQTTPort.cs           ← mqtt 활성 → 3종
    ├── Application/Ports/Plc/IOpcuaPort.cs          ← opcua 활성 → 3종
    ├── Communication/Adapters/.../MQTTAdapter.cs · OPCUAAdapter.cs
    ├── Communication/Infrastructure/.../MQTTClient.cs · OPCUAClient.cs
    └── Hosting/
        ├── GeneratedApiClient.cs                    ← restClient 활성 → endpoint별 런타임 호출 메서드
        ├── ProcessLogicCallbackHandler.cs           ← restClient 활성 → callback을 ProcessLogic으로 라우팅
        └── RuntimeHost.cs                           ← restClient 활성 → SpecGen.Runtime 조립/시작/종료
```

| 생성물 | 조건 |
|---|---|
| `README.generated.md` + `Shared/Contracts/` 4종 + `Application/ProcessLogic.cs` + `Network.Json` + `schema.sql` | **항상 생성 (기본 8종)** |
| 채널 3종 (Port/Adapter/Client) | `channels.mqtt/amqp/opcua/modbus`의 `enabled: true`일 때만 |
| 런타임 연결 3종 (`Hosting/`) | `channels.restClient.enabled: true`일 때만 |

ProcessLogic.cs에는:
- stateMapping이 엔터티별 `MapXxxState()` 스위치로 생성
- 콜백이 `OnXxxAsync()` 진입점 + **요청 모델의 enum 프로퍼티 기준 유형별 분기 뼈대**
  (예: `FeedbackRequest.ResultType` → SUCCESS/FAIL case) + 스펙 기록 성공 응답을
  기본 반환 JSON 리터럴로 생성
- 요청모델이 있는 엔드포인트가 `RunXxxAsync()` 발신 시나리오 진입점으로 생성
  (예: `CreateTaskRequestBody.MissionType` → MOVE/ROTATE/DOCK case)
- 흐름 본문은 TODO — 수작업 영역

`restClient.enabled=true`이면 런타임 연결도 함께 생성됩니다:

- `RuntimeHost.Create(...)`가 `RestTransportFactory` → `RuntimeBuilder` → `MiddlewareRuntime`을 조립
- `host.Api.XxxAsync(request)`가 endpoint를 런타임 경유로 호출(재시도·타임아웃·멱등 공통 처리)
- callback은 `ProcessLogicCallbackHandler` → `ProcessLogic.OnXxxAsync`로 라우팅
- `restListener.enabled=true`면 `HttpCallbackHost`가 callback 경로를 HTTP로 수신
- `persistence.provider=sqlite`면 SQLite 멱등 저장소가 outbound/callback 응답을 보존

`README.generated.md`는 생성물 조립 절차·외부 의존성 체크리스트·런타임 호스트 사용법·
미완(TODO) 위치·실측 검증 커맨드를 담고 있어, 생성 폴더만 전달받은 사람도 다음 단계를 알 수 있습니다.

> 💡 **Middleware 아래에 Shared만 생겼다면?** 채널이 전부 비활성이라는 뜻입니다.
> 편집기로 새로 만든 스펙은 `channels` 섹션이 없어 기본 7종만 생성됩니다.
> 채널 파일이 필요하면 스펙 JSON의 `channels`에서 `enabled: true`로 설정하세요
> (튜토리얼 스펙을 복사해서 시작하는 것이 가장 빠릅니다).
>
> 💡 **Properties/ 폴더는 생성하지 않습니다** — AssemblyInfo·launchSettings 같은
> 프로젝트 인프라는 스펙과 무관하며, SDK 스타일 프로젝트는 AssemblyInfo를 자동
> 생성하므로 직접 넣으면 중복 속성 빌드 오류가 납니다. 템플릿 솔루션의 소유 영역입니다.
>
> ⚠️ 생성물은 빌드 가능한 완전한 솔루션은 아니지만, `restClient` 스펙은 런타임 조립 계층
> (`RuntimeHost`/`GeneratedApiClient`/콜백 디스패처)까지 생성됩니다. 남은 영역은
> csproj/템플릿 솔루션 조립과 `Program.cs`에서 `RuntimeHost.StartAsync()` 호출입니다.
> README의 "스펙 섹션 ↔ 생성 대상 매핑" 표의 자동화율을 참고하세요.
>
> 📦 **생성 코드가 참조하는 외부 요소** (템플릿 솔루션/패키지에서 제공 — 폴더만 던지면 컴파일 안 됨):
> 이 목록은 매 생성마다 출력폴더의 `README.generated.md`에도 자동 포함됩니다.
> - `SpecGen.Runtime` — 런타임 연결 3종이 사용(ASP.NET Core HTTP 호스트 + SQLite 어댑터 포함)
> - `Core.Network` 패키지 — 이벤트 인자 타입(ConnectEventArgs 등), MQTT/OPC-UA 전송 엔진
> - `MiddlewareData` / `MiddlewareDataStore` — 연결 상태 플래그·데이터 저장소 (템플릿 프로젝트)
> - 엔트리포인트/호스트 — DI 배선·`RuntimeHost.StartAsync()` 호출 (Program.cs 등, 템플릿 프로젝트)
> - `Properties/`(AssemblyInfo·launchSettings) — SDK 프로젝트가 자동 생성하므로 생성 대상에서 제외

## 10. 자주 나는 오류와 해결

| 오류 메시지 | 해결 |
|---|---|
| `ID가 C# 식별자 규칙 미일치` | 영문자 시작 영숫자만 (`1BadName` ✗ → `CreateTask` ○) |
| `경로는 '/'로 시작해야 함` | `/rpc/task/create`처럼 슬래시로 시작 |
| `enumRef 'X'가 enums에 없음` | 열거형 탭에 먼저 추가하거나 이름 맞추기 |
| `modelRef 'X'가 models에 없음` | 모델 탭에 해당 모델 추가 |
| `paged=true인데 responseModel 없음` | 목록 조회면 응답모델 지정 + pageQuerySize 설정 |
| `pollIntervalMs ≥ 100 필요` | 폴링 주기가 너무 짧음 — 장비 부하 주의 |
| `specDocVerified=false` 경고 | 실측 대조(frame-check) 후 기본정보 탭에서 체크 |
| `중복 경로` 경고 | 같은 경로가 endpoint와 callback 양쪽에 있음 — 의도인지 확인 |
