# Changelog

이 프로젝트의 주요 변경 사항. 형식은 [Keep a Changelog](https://keepachangelog.com/ko/1.1.0/)를 따르고,
버전은 [SemVer](https://semver.org/lang/ko/)를 따릅니다.

## [Unreleased]

## [0.0.1] - 2026-12-17

### 추가

- **MockHost 시뮬레이터 (`--with-mock`, update_1.md §1)** — 상위 ACS/MES 없이 시운전:
  Mock 로그인/세션 인증(loginSession일 때 라우트 생성), 콜백 수신기(X-Idempotency-Key 기록),
  엔드포인트 명령 발송 트리거(repeat로 중복 발송 → 멱등 검증), 고장 주입(지연·500)·이력 조회 API.
  net8.0 독립 실행 프로젝트로 출력, host smoke에 컴파일·부트·헬스체크 단계 추가
- **바이너리 프레임 코덱 + Raw TCP 채널 (update_1.md §2)** — `BinaryFrameCodec`
  (STX/ETX/LEN/CHK xor·sum·crc16, 엔디언, fixed/computed — frame-check.mjs와 동일 규칙,
  실측 프레임 바이트 일치 검증), `TcpBinaryChannel`(스티키패킷 pending 재조립,
  동기화 손실 복구, 자동 재연결, 프레임 단위 오류 격리)
- **ICD 자동 변환기 (`tools/icd-importer.mjs`, update_1.md §3)** — 정의서(CSV/TSV) → 스펙 JSON.
  행 type 판별(endpoint/callback/push/model/enum), 같은 이름 모델·열거형 병합, 기본값 타입
  자동 변환, 변환 직후 자가 검증 루프(오류 시 초안 저장 + 재수정 유지). 엑셀은 "CSV UTF-8로 저장" 경로
- **스키마 구동 구조 검증기 (`SpecSchemaValidator`)** — validate.mjs와 동일한 스키마 하위집합을
  C#에서 수행. 검증 규칙 SSOT: 실패 예제 6건이 JS·C# 양쪽에서 동일하게 거절됨을 테스트로 단정.
  SpecGen CLI `--schema <경로>`로 의미+구조 이중 검증

### 추가

- **HTTP callback 호스트 (`HttpCallbackHost`)** — 스펙 callback `method/path`를 Kestrel에 자동 매핑.
  `Idempotency-Key` 중복 요청은 `X-Idempotent-Replay: true`로 재응답하고, 핸들러 예외·본문 크기 초과·
  파싱 실패에서도 HTTP 응답을 닫는다(스펙 `alwaysCloseResponse` 패턴 구현)
- **SQLite 멱등 저장소 (`SqliteIdempotencyStore<T>`)** — outbound `RuntimeResponse`/callback
  `CallbackOutcome`을 파일에 보존. in-flight lease(기본 2분)로 비정상 종료 후 인수 가능,
  retention(기본 1일)으로 완료 행 정리. `IIdempotencyStore<T>` 계약 유지
- **생성 미들웨어 런타임 연결 3종** — `channels.restClient.enabled=true`인 스펙에
  `Middleware/Hosting/RuntimeHost.cs`(조립/시작/종료), `GeneratedApiClient.cs`(endpoint별 런타임 호출),
  `ProcessLogicCallbackHandler.cs`(callback → `ProcessLogic.OnXxxAsync`)를 생성.
  `persistence.provider=sqlite`면 `schema.sql`에 `specgen_idempotency` 테이블도 함께 생성
- **생성물 E2E 게이트 (`tools/generated-host-smoke.sh`)** — 최소 스펙을 생성 → 임시 .csproj로
  컴파일 → 생성된 `RuntimeHost`를 실제 실행해 HTTP callback 수신 + SQLite 멱등 중복 억제 확인.
  CI에 포함
- **`SpecGen.Runtime` 런타임 코어** — 스펙을 실행 계약으로 사용하는 공통 계층:
  `SpecContract`(endpoint/callback/stateMapping 조회), `MiddlewareRuntime`(outbound/inbound/생명주기),
  `RetryPolicy`(지수 백오프·실패 분류), `InMemoryIdempotencyStore`(동일 키 1회 처리·in-flight 차단),
  `RuntimeMetrics`(성공/실패/재시도/타임아웃/중복), `IRuntimeTransport` 어댑터 경계
- **`HttpRestTransport`** — JSON REST 전송 어댑터 (요청별 타임아웃, HTTP 오류 분류)
- **REST 인증 어댑터** — `RestTransportFactory`가 스펙 `baseUrl` 변수와 `auth.kind`를 읽어
  `none`/`apiKey`/`loginSession` transport를 조립. `LoginSessionAuthenticator`는 Set-Cookie 세션 쿠키와
  bearer 토큰을 지원하고 401 시 재로그인 후 1회 재전송. `ApiKeyAuthenticator`는 고정 헤더 주입
- **SampleBot end-to-end 테스트** — `{amrIP}:{amrPort}` 해석 → `/login` 세션 획득 → `CreateTask` 호출까지 검증
- **`SpecGen.Runtime.Conformance`** — 전송 구현에 독립적인 재사용 적합성 키트.
  `InMemoryTransport` + 13개 검사(라우팅·성공/재시도/영구실패/타임아웃·멱등·콜백 중복·상태 매핑·생명주기)
- **`SpecGen.Runtime.Tests`** — xUnit 41건 (재시도 정책, 메모리/SQLite 멱등 저장소, HTTP callback 호스트, 콜백 핸들러, HTTP 전송, 인증, SampleBot end-to-end, 적합성 키트)
- Node 도구 테스트 35건 (`node:test` — 검증기·프레임 디코드·CHK·CLI 종료코드 게이트)
- C# 테스트 83건 (SpecGen 42 + Runtime 41, xUnit — SpecService 규칙 표, 템플릿 렌더, 라운드트립)
- GitHub Actions CI (Node 20/22 매트릭스 + .NET 빌드/테스트 + 런타임 적합성 13검사 +
  CLI 스모크 + 생성 `RuntimeHost` 실행 E2E)
- `docs/runtime-conformance.md` — 런타임 코어·어댑터·적합성 키트 사용 가이드
- 실패 예제 6건 (`examples/invalid/`) — 식별자·enum·필수·타입·additionalProperties·포트 형식 위반
- `validate.mjs` — 미지원 키워드 경고(조용한 검증 누락 방지) + anyOf/oneOf/allOf/minLength/maxLength/const 등 지원 확장
- `frame-check.mjs` — crc16(CCITT-FALSE) CHK 검증 지원
- MIT 라이선스, CONTRIBUTING.md, CHANGELOG.md, .editorconfig
- SpecEditor: 개요(대시보드) 탭, 단계별 워크플로 표시, 상태 표시줄·수정 표시, 단축키(Ctrl+S/O, F5), 테마 정비
- SpecEditor: 벤더 프리셋 — SampleBot/Tusk/KUKA/Omron/Dambach 선택 시 검증된 기본값(시스템명·프로젝트명·타이밍 등)을 자동 채움.
  벤더를 바꾸면 프리셋이 채운 값도 함께 갱신되고 사용자가 직접 수정한 값만 유지.
  프리셋은 확장 가능 — 새 제조사는 `VendorPresets.cs`에 항목 하나만 추가하면 드롭다운에 반영
- SpecEditor: 고정값 필드 드롭다운 편집 — 엔드포인트 그룹/메서드, 콜백 메서드, 모델 종류, 프로퍼티 타입/항목타입
- 스펙 작성 가이드 (`docs/spec-writing-guide.md`) — 가상 벤더 SampleBot을 탭별로 따라 만드는 예시 문서
- 튜토리얼 완전 예제 (`examples/tutorial.middleware-spec.json`) — 스키마의 모든 필드를 포함,
  검증기 통과 + 코드 17개 파일 생성(런타임 연결 3종 포함) + 실측 프레임 대조 PASS 확인,
  캡처 샘플(`samplebot-tutorial.hex`) 동반
- `Application/ProcessLogic.cs` 스캐폴딩 생성 (기본 템플릿 6종 → 8종) —
  stateMapping을 엔터티별 `MapXxxState()` 스위치로 생성, 콜백은 `OnXxxAsync()` 진입점,
  요청모델 있는 엔드포인트는 `RunXxxAsync()` 발신 진입점으로 생성.
  요청 모델의 enum 프로퍼티를 **유형별 분기 뼈대**(MissionType → MOVE/ROTATE/DOCK,
  ResultType → SUCCESS/FAIL case)로 변환 — 완성도 리포트 P2 "요청 기반 분기" 대응.
  흐름 본문은 수작업 영역
- `README.generated.md` 출력 신설 — 생성 파일 목록, 어셈블리 전 외부 의존성 체크리스트
  (Vendor.Network·MiddlewareData/Store·엔트리포인트), 미완(TODO) 위치, 실측 검증 커맨드.
  완성도 리포트 "엔트리포인트/의존성 문서화" 항목 대응
- MQTTClient 설정 주입 생성자 오버로드 추가 — `MQTTClient(clientId, defaultSubscribeTopic)`.
  완성도 리포트 "하드코딩 설정값" 항목: Network.Json 로더 연동 경로 마련
- Properties/(AssemblyInfo·launchSettings)는 의도적으로 미생성 — SDK 프로젝트
  AssemblyInfo 자동 생성과의 중복 충돌 방지 (가이드에 사유 기록)

### 수정

- OPCUAClient/MODBUSClient 연결감시·쓰기예약 루프 4곳 — `Task.Delay`가 try 밖이어서
  지연 실패 시 미관측 fault가 되던 것을 루프 전체 예외 관측 범위로 편입 (동작 변화 없음)

- **생성 코드 컴파일 오류 수정 2건** — JSON에서 로드한 스펙의 bool 기본값이 `= True;`로
  (C#은 소문자), string 기본값에 따옴표가 없는 채 출력되던 문제. 원인: SpecService.Load가
  기본값을 JsonElement로 역직렬화하는데 CodeGenerator가 언래핑하지 않았음.
  SpecService.Load 경로를 검증하는 회귀 테스트 추가 (완성도 리포트 치명 결함)
- enum 프로퍼티 기본값이 `MissionType.MOVE.ToString()`처럼 속성명과 enum 타입명이 같은 경우
  속성을 참조해 CS0236이 나던 문제를 `global::<namespace>.MissionType.MOVE.ToString()` 전역
  한정자로 수정. JSON 로드 경로의 enum 기본값이 `JsonElement`일 때도 정상 해석
- ProcessLogic 콜백 스텁이 스펙의 successResponse를 실제 기본 반환 JSON 리터럴로 생성
  (기존: string.Empty + 주석만)
- OPCUAAdapter `GetEndpointUrl` 플레이스홀더(`":"` 반환) → 실제 IP:PORT 조립으로 수정,
  빈 `if(e=="Line")` 블록·MQTTAdapter 수신 핸들러에 실행 가능한 TODO 주석 추가
- OPCUAClient `IsPLCHeartbeatAlive` 미연결(dead code) 지점에 연결 방법 주석 추가
- MQTTClient 스펙 주입 상수(ClientId/토픽)에 출처·대체 방법 주석 추가

- **frame-check.mjs u32 little-endian 디코드 버그** — `slice[3]` 중복 사용으로 LE u32 값이 항상 틀리던 문제
  ([01 02 03 04]가 0x04040404로 디코드됨 → 0x04030201로 수정, 회귀 테스트 추가)
- README 불일치 2건 — `MiddlewareSpecKit.sln` → `slnx`, 템플릿 경로 → `generator/SpecGen.Core/Templates/`
- SpecService 포트 형식 규칙을 스키마(portOrRef anyOf)와 정렬 — 숫자 문자열 "8080" 더 이상 허용 안 함

### 변경

- SpecGen.Core를 `net8.0;net10.0` 멀티타깃으로 전환 (구형 SDK 접근성, SpecEditor는 net10.0-windows 유지)

## [0.1.0] - 2026-12-07

### 추가

- 1단계 — 미들웨어 스펙 스키마 (JSON Schema draft 2020-12, $defs 16개) + 유효 예제 2건 + 의존성 0 검증기
- 2단계 — 템플릿 정규화 분석 (브랜치 분석기는 공개 샘플 정리 과정에서 제거)
- 3단계 — SpecGen.Core 공유 라이브러리 (스펙 POCO·검증·Scriban 렌더) + CLI 생성기
- 4단계 — WPF 스펙 편집기 (SpecEditor)
- 5단계 — 채널 계열 템플릿 12종 (MQTT/AMQP/OPC-UA/Modbus Port/Adapter/Client)
- 5단계 — 실측 프레임 검증 도구 (`tools/frame-check.mjs`) + 실측 캡처 샘플
- 편집기 도움말 (F1 / ❓ 버튼 — 탭별 주제)
