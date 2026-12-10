# 기여 가이드

Middleware Spec Kit에 기여해 주셔서 감사합니다. 스키마·도구·템플릿 모두
"검증-생성-실측 3단계 품질 사이클"을 유지하는 것이 핵심 원칙입니다.

## 개발 환경

| 도구 | 버전 | 비고 |
|---|---|---|
| Node.js | 20+ | 도구 3종 — 내장 모듈만 사용, `npm install` 불필요 |
| .NET SDK | 10.0 (또는 8.0+) | SpecGen.Core는 net8.0/net10.0 멀티타깃, SpecEditor는 net10.0-windows |

## 작업 전 필수 확인

```bash
# 1) Node 테스트 (의존성 0)
node --test tools/tests/*.test.mjs

# 2) 기존 예제가 여전히 유효한지
node tools/validate.mjs schema/middleware-spec.schema.json examples/tusk.middleware-spec.json examples/kuka.partial.middleware-spec.json

# 3) C# 테스트 + 빌드 (SpecGen 39 + Runtime 36)
cd generator
dotnet test MiddlewareSpecKit.slnx
dotnet build MiddlewareSpecKit.slnx

# 4) 런타임 적합성 13검사만
dotnet test SpecGen.Runtime.Tests/SpecGen.Runtime.Tests.csproj \
  --filter "FullyQualifiedName~RuntimeConformanceTests"
```

## 변경 유형별 규칙

### 스키마 (`schema/middleware-spec.schema.json`)

- 속성을 추가할 때는 반드시 `description`을 작성하세요 (스키마의 문서화 밀도가 품질 기준입니다).
- `additionalProperties: false`를 유지하세요 — 오타 방지 설계입니다.
- 새 필드가 운영에서 배운 규칙이라면 README의 "실전 규칙" 목록에도 추가하세요.
- 검증기(validate.mjs, SpecService)가 지원하는 키워드 범위 안에서 설계하세요.
  지원 목록: `tools/validate.mjs` 상단 주석. 범위 밖 키워드는 실행 시 경고가 뜹니다.

### 검증기 (`tools/*.mjs`)

- **모든 동작 변경은 테스트와 함께** 제출하세요 (`tools/tests/`).
- CLI 출력 형식과 종료코드(0=통과, 1=FAIL, 2=사용법 오류)는 CI 게이트이므로
  호환성 있게 유지하세요.
- 의존성 0 원칙: Node 내장 모듈만 import할 수 있습니다. `package.json`은 도입하지 않습니다.

### C# 검증 규칙 (`SpecService.Validate`)

- 스키마가 단일 출처(SSOT)입니다. C# 규칙은 스키마와 정렬되어야 합니다
  (포트 형식 등 불일치 사례는 `SpecServiceValidationTests`로 잠겨 있습니다).
- 규칙 추가 시 테스트 표(`SpecServiceValidationTests.cs`)에 행을 추가하세요.

### 템플릿 (`SpecGen.Core/Templates`)

- 스크리반 템플릿 파싱 오류는 생성 전에 차단됩니다. `CodeGeneratorTests`처럼
  실제 렌더 결과를 단언하는 테스트를 추가하세요.

### 런타임 (`SpecGen.Runtime`)

- endpoint/callback/stateMapping 조회는 반드시 `SpecContract`를 통해야 합니다.
  경로·상태 문자열을 런타임 코드에 하드코딩하지 마세요.
- 재시도·멱등·콜백 응답 규칙을 바꾸면 `SpecGen.Runtime.Conformance`의 검사 또는
  `SpecGen.Runtime.Tests`에 회귀 테스트를 함께 추가하세요.
- 새 프로토콜은 `IRuntimeTransport` 구현으로 추가하고, `SpecContract`/`MiddlewareRuntime`은
  전송 구현을 알지 않게 유지하세요.
- 인증 자격 증명은 스펙이나 소스에 저장하지 말고 `RestTransportOptions`·환경변수·시크릿 저장소로
  주입하세요. 새 인증 방식은 `IRestAuthenticator` 구현으로 추가합니다.
- 콜백 핸들러 예외 시에도 반드시 `CallbackOutcome`을 반환해야 합니다 (`alwaysCloseResponse`).

## 커밋 메시지

단계·영역이 드러나게 작성합니다 (기존 이력 참고):

```
도구: frame-check crc16 지원 추가
편집기: 개요 탭 추가
테스트: SpecService 포트 형식 규칙
```

## PR 체크리스트

- [ ] `node --test tools/tests/*.test.mjs` 통과
- [ ] `dotnet test generator/MiddlewareSpecKit.slnx` 통과 (net8.0 + net10.0)
- [ ] 런타임 규칙을 바꿨다면 적합성 13검사 통과
- [ ] 스키마를 바꿨다면 유효/실패 예제 쌍을 함께 갱신
- [ ] README의 수치·경로·커맨드가 실제와 일치
