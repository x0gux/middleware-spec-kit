using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

// UseWindowsForms와의 타입 충돌 해소 — WPF 계열로 고정
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Orientation = System.Windows.Controls.Orientation;
using FontFamily = System.Windows.Media.FontFamily;

namespace SpecEditor;

/// <summary>
/// 스펙 편집기 도움말. 왼쪽 목차에서 주제를 고르면 오른쪽에 설명이 표시된다.
/// 생성자에 현재 편집 탭 인덱스를 넘기면 해당 주제가 자동 선택된다(F1/❓버튼).
/// </summary>
public partial class HelpWindow : Window
{
    // 주제 목록 — MainWindow의 TabItem.Tag(주제 키)와 1:1 대응
    private readonly List<string> _topics =
    [
        "start", "overview", "basic", "endpoints", "callbacks", "push",
        "models", "enums", "timing", "troubleshoot", "cli",
    ];

    private readonly Dictionary<string, List<UIElement>> _content = new();

    /// <param name="topicKey">MainWindow TabItem의 Tag 값 ("basic", "endpoints" 등). null이면 '시작하기'</param>
    public HelpWindow(string? topicKey = null)
    {
        InitializeComponent();
        BuildContent();

        foreach (var key in _topics)
            TopicList.Items.Add(TitleOf(key));

        var initial = topicKey is not null && _topics.Contains(topicKey) ? topicKey : "start";
        TopicList.SelectedIndex = _topics.IndexOf(initial);
    }

    private static string TitleOf(string key) => key switch
    {
        "start"        => "시작하기 (전체 흐름)",
        "overview"     => "개요 탭 (대시보드)",
        "basic"        => "기본정보 탭",
        "endpoints"    => "→ Endpoints 탭",
        "callbacks"    => "← Callbacks 탭",
        "push"         => "푸시채널 탭",
        "models"       => "모델 탭",
        "enums"        => "열거형 탭",
        "timing"       => "통신 파라미터 탭",
        "troubleshoot" => "오류 해결",
        "cli"          => "CLI 도구 (고급)",
        _              => key,
    };

    private void OnTopicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TopicList.SelectedIndex < 0) return;
        var key = _topics[TopicList.SelectedIndex];
        ContentPanel.Children.Clear();
        foreach (var el in _content[key]) ContentPanel.Children.Add(el);
    }

    // ── 내용 구성 ────────────────────────────────────────────

    private void BuildContent()
    {
        _content["start"] =
        [
            H("전체 워크플로우"),
            P("클라이언트가 준 ACS/ECS 문서를 이 편집기로 '스펙'으로 옮기고, " +
              "검증을 통과하면 미들웨어 골격 코드를 생성합니다."),
            Code("""
                 ① 클라이언트 문서 수령  (API 정의서, 프로토콜 명세서)
                 ② 스펙 작성       ← 이 편집기 (탭별로 문서 내용을 옮겨 적기)
                 ③ [검증]         ← 규칙 위반·참조 오류·중복을 자동 확인
                 ④ [생성...]       ← 검증 통과 시에만 가능. 골격 코드 출력
                 ⑤ 실측 대조       ← tools/frame-check.mjs로 실장비 캡처(hex)와 대조
                 ⑥ 실기 검증 체크  ← 기본정보 탭의 '실기 검증 완료' 체크 → 배포 허용
                 """),
            Warn("실기 검증 전에는 '실기 검증 완료'를 체크하지 마세요. " +
                 "체크 전에는 생성기가 배포 금지 경고를 냅니다. (문서가 틀릴 수 있음 — MachineStatus LEN 사례)"),
            H("화면 구성"),
            Bullet("상단 툴바: 새로 만들기 / 열기 / 저장 / 검증 / 생성 / 도움말 + 검증 결과 칩"),
            Bullet("개요 탭: 워크플로 6단계 진행 상황과 배포 게이트가 상시 표시됨"),
            Bullet("가운데 탭: 문서의 섹션별 편집 화면 (각 탭 상단에 안내 문구)"),
            Bullet("하단 목록: 검증 결과와 생성 결과가 표시됨 (✗ 오류, ⚠ 경고, ✓ 완료)"),
            Bullet("상태 표시줄: 파일 경로와 안내, 단축키 힌트"),
            H("저장 형식"),
            P("middleware-spec.json (camelCase). 편집하지 않은 섹션(binaryProtocol, " +
              "identifierMapping 등)은 원본 그대로 보존됩니다."),
            P("키보드: F1 = 현재 탭의 도움말 · F5 = 검증 · Ctrl+S = 저장 · Ctrl+O = 열기"),
        ];

        _content["overview"] =
        [
            H("개요 탭 — 스펙 상태 대시보드"),
            P("전체 작업 흐름을 왼쪽 '워크플로우 6단계'로 표시하고, 오른쪽에 배포 게이트와 " +
              "스펙 구성 현황(엔드포인트/콜백/푸시/모델/열거형 개수)을 요약합니다. " +
              "편집·검증·생성·저장 때마다 자동 갱신됩니다."),
            H("워크플로 6단계"),
            Bullet("① 문서 수령 — 기본정보 탭의 '근거 문서' 등록 여부"),
            Bullet("② 스펙 작성 — 각 탭에 내용이 있는지 (엔드포인트/모델 등 개수)"),
            Bullet("③ 검증 — [✓ 검증](F5) 실행 결과. 오류가 있으면 빨간 안내"),
            Bullet("④ 코드 생성 — [코드 생성...] 실행 이력과 파일 수"),
            Bullet("⑤ 실측 대조 — tools/frame-check.mjs로 실장비 캡처(hex) 대조"),
            Bullet("⑥ 배포 허용 — '실기 검증 완료' 체크 상태"),
            H("배포 게이트 카드"),
            Bullet("주황색 = 미검증 (실기 트래픽 검증 전 배포 금지), 초록색 = 검증 완료"),
            Warn("검증 전 체크는 금지입니다. 문서는 틀릴 수 있습니다 — MachineStatus LEN 사례."),
            H("스펙 구성 현황"),
            Bullet("섹션별 개수 + 모델 프로퍼티 총합. 채널 카드는 MQTT/AMQP/OPC-UA/Modbus 활성 상태"),
        ];

        _content["basic"] =
        [
            H("기본정보 탭"),
            Bullet("벤더명 — 드롭다운에서 SampleBot/Tusk/KUKA/Omron/Dambach를 고르면 " +
                   "검증된 기본값(시스템명·근거 문서·프로젝트명·타이밍 등)이 자동 채워집니다. " +
                   "직접 입력도 가능합니다."),
            Bullet("프리셋은 확장 가능 — 새 제조사는 generator/SpecEditor/VendorPresets.cs에 " +
                   "항목 하나만 추가하면 드롭다운에 자동 반영됩니다."),
            Bullet("시스템명 — 생성 코드의 주석과 프로젝트 메타에 사용"),
            Bullet("근거 문서 — 예: 'SampleBot API v1.0'. 생성된 Endpoints.cs 주석에 기록됨"),
            Bullet("실기 검증 완료 — 실장비 캡처와 스펙 대조(frame-check)를 마쳤으면 체크. " +
                   "배포 허용 게이트 역할"),
            Bullet("프로젝트명 / 루트 네임스페이스 — 생성될 솔루션·네임스페이스 결정 " +
                   "(프리셋이 예: SampleBot_Middleware 형태로 채움)"),
            P("팁: 프로젝트명은 실제 납품 명칭(예: SampleBot_Middleware)과 일치시키면 " +
              "생성 후 파일/폴더 이름만 맞추면 됩니다."),
        ];

        _content["endpoints"] =
        [
            H("Endpoints 탭 — MW가 상대 시스템으로 호출하는 REST API"),
            Bullet("ID — C# 상수명이 됩니다. 영문자로 시작하는 영숫자만 (예: CreateTask)"),
            Bullet("그룹 — 드롭다운 선택: task/storage/map/robot/alarm/container/policy/system. " +
                   "생성 코드에서 그룹 주석으로 묶임"),
            Bullet("메서드 — 드롭다운 선택: GET/POST/PUT/DELETE"),
            Bullet("경로 — 반드시 / 로 시작 (예: /rpc/task/create)"),
            Bullet("요청모델/응답모델 — 모델 탭에서 만든 이름을 참조"),
            Bullet("페이징 — 목록 조회 API면 체크. pageSize 미지정 시 목록이 누락되는 " +
                   "사고 방지용 태그 (경고로 표시됨)"),
            Warn("버전업 시(GET→POST 전환 등) 엔드포인트를 삭제하지 말고 설명에 이력을 남기세요. " +
                 "호환성 추적에 필요합니다."),
        ];

        _content["callbacks"] =
        [
            H("Callbacks 탭 — 상대 시스템이 MW로 보내는 HTTP 콜백"),
            P("MW가 HTTP 서버 역할을 합니다. 상대가 기대하는 '성공 응답 형식'을 반드시 문서에서 확인하세요 " +
              "(예: {\"code\":200,\"msg\":\"success\"}). 응답을 닫지 않으면 상대는 타임아웃까지 대기합니다."),
            Bullet("요청모델 — 콜백 본문을 파싱할 모델 (모델 탭에서 정의)"),
            Bullet("successResponse — 상대가 정상으로 인정하는 응답 본문 (스펙 기록용)"),
            Warn("콜백 경로는 Endpoints와 겹치지 않게 하세요. 같은 경로를 등록하면 '중복 경로' 경고가 뜹니다."),
        ];

        _content["push"] =
        [
            H("푸시채널 탭 — WebSocket 구독 (실시간 푸시 수신)"),
            Bullet("ID / 경로 — 구독 요청을 보낼 WebSocket 경로"),
            Bullet("페이로드 — 정의서의 '원문 payload' 문자열 (예: all_task, all_device_info). " +
                   "변경 없이 그대로 적는 것이 안전합니다."),
            Bullet("응답모델 — 푸시되는 데이터의 모델"),
            P("푸시 채널은 재연결 시 자동 재구독되어야 하므로, 생성된 클라이언트의 " +
              "재구독 로직과 함께 검증하세요."),
        ];

        _content["models"] =
        [
            H("모델 탭 — 요청/응답 DTO 정의"),
            Bullet("왼쪽 그리드: 모델 목록. 오른쪽 그리드: 선택한 모델의 프로퍼티"),
            Bullet("종류(kind) — 드롭다운 선택: request(보내는 본문) / response(받는 응답) / " +
                   "dto(중첩 구조) / webSocket"),
            Bullet("JSON키 — 정의서의 '원문 키'. 비우면 이름과 동일하게 처리됨. " +
                   "카멜케이스가 아니어도 정의서 그대로 적어야 함"),
            Bullet("타입 — 드롭다운 선택: string|int|long|double|bool|datetime|object|array|enum"),
            Bullet("항목타입 — 타입이 array일 때 요소 타입 (드롭다운 선택)"),
            Bullet("enum참조 — 타입이 enum일 때 열거형 탭의 이름"),
            Bullet("모델참조 — 타입이 object(또는 array+object)일 때 다른 모델 이름"),
            Bullet("Nullable — 값 타입(int 등)에만 C# '?'가 붙음. string은 원래 nullable 취급"),
            Bullet("기본값 — 생성 코드의 초기화 식 (예: 50, \"SampleBot\", true)"),
            Warn("참조 무결성이 검증됩니다: enumRef/modelRef는 실제 존재하는 이름이어야 하며, " +
                 "없으면 검증 오류로 생성이 막힙니다."),
        ];

        _content["enums"] =
        [
            H("열거형 탭 — 정의서의 코드 값 목록"),
            Bullet("const-string 클래스로 생성됩니다 (사용 예: MissionType.MOVE.ToString())"),
            Bullet("원문값(wireValue) — 상대 시스템에 실제로 보내는 문자열. 정의서 원문 그대로"),
            Bullet("프로퍼티의 타입을 enum으로 두면 생성 코드에서는 string 타입 + " +
                   "기본값이 EnumName.VALUE.ToString() 형태가 됩니다."),
        ];

        _content["timing"] =
        [
            H("통신 파라미터 탭"),
            Bullet("하트비트 주기(ms) / 타임아웃 횟수 — 연속 N회 미응답 시 끊김 판정"),
            Bullet("재연결 지연(ms) — 끊긴 뒤 재시도까지 대기 시간"),
            Bullet("HTTP 타임아웃(초) — 요청 하나의 최대 대기"),
            Bullet("폴링 주기(ms) — 상태 폴링 간격 (최소 100)"),
            Bullet("페이지 크기 — 목록 조회 시 pageSize 미지정으로 누락되는 사고 방지용. " +
                   "여유 있게 (예: 200)"),
            P("값을 비우면 스펙에서 생략되며, 생성 코드의 기본값이 적용됩니다."),
        ];

        _content["troubleshoot"] =
        [
            H("자주 나는 오류와 해결"),
            Bullet("\"ID가 C# 식별자 규칙 미일치\" → 영문자로 시작하는 영숫자만 사용 (1BadName ✗, CreateTask ○)"),
            Bullet("\"경로는 '/'로 시작해야 함\" → /rpc/task/create 처럼 슬래시로 시작"),
            Bullet("\"enumRef 'X'가 enums에 없음\" → 열거형 탭에 먼저 추가하거나 이름 맞추기"),
            Bullet("\"modelRef 'X'가 models에 없음\" → 모델 탭에 해당 모델 추가"),
            Bullet("\"중복 경로\" 경고 → 같은 경로가 endpoint와 callback 양쪽에 있음. " +
                   "역할이 다르면 그대로 둬도 되지만 의도인지 확인"),
            Bullet("\"specDocVerified=false\" 경고 → 실측 대조(frame-check) 후 기본정보 탭에서 체크"),
            Bullet("\"pollIntervalMs ≥ 100 필요\" → 폴링 주기가 너무 짧음. 장비 부하 주의"),
            H("검증은 통과했는데 생성이 안 될 때"),
            P("[검증] 버튼을 눌러 하단 목록의 ✗(오류)를 모두 없애야 [생성...]이 활성화됩니다. " +
              "⚠(경고)는 막지 않지만 확인 권장."),
        ];

        _content["cli"] =
        [
            H("CLI 도구 — 편집기 없이 쓰는 고급 기능"),
            H2("1) 스펙 JSON 검증"),
            Code("node tools/validate.mjs schema/middleware-spec.schema.json examples/tutorial.middleware-spec.json"),
            H2("2) 코드 생성 (CLI)"),
            Code("cd generator/SpecGen\ndotnet run -- <spec.json> <출력폴더>          # 검증 포함\ndotnet run -- <spec.json> <출력폴더> --skip-validate # 강제"),
            H2("3) 실측 프레임 대조 — 배포 게이트"),
            Code("""
                 node tools/frame-check.mjs <spec.json> <capture.hex>
                 node tools/frame-check.mjs <spec.json> "02 4D 0B 01 03 ED ..."
                 """),
            P("실장비에서 캡처한 hex 프레임을 스펙과 대조해 STX/ETX/LEN/CHK와 " +
              "필드 정의가 실제와 일치하는지 확인합니다. 전부 통과하면 " +
              "specDocVerified=true로 갱신하세요. CHK 불일치는 종료코드 1이라 CI 게이트로 쓸 수 있습니다."),
        ];
    }

    // ── 요소 팩토리 ──────────────────────────────────────────

    private static TextBlock H(string t) => new()
    {
        Text = t,
        FontSize = 20,
        FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16)),
        Margin = new Thickness(0, 4, 0, 10),
    };

    private static TextBlock H2(string t) => new()
    {
        Text = t,
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 14, 0, 6),
    };

    private static TextBlock P(string t) => new()
    {
        Text = t,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 13.5,
        Margin = new Thickness(0, 0, 0, 10),
        LineHeight = 22,
    };

    private static StackPanel Bullet(string t) => new()
    {
        Orientation = Orientation.Horizontal,
        Margin = new Thickness(0, 0, 0, 7),
        Children =
        {
            new TextBlock { Text = "•  ", Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x62, 0xFE)), FontSize = 13.5 },
            new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Width = 620 },
        },
    };

    private static Border Warn(string t) => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0xFC, 0xF4, 0xD6)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xF1, 0xC2, 0x1B)),
        BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(0, 4, 0, 12),
        CornerRadius = new CornerRadius(0),
        Child = new TextBlock
        {
            Text = "⚠ " + t,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16)),
        },
    };

    private static Border Code(string t) => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16)),
        Padding = new Thickness(12, 10, 12, 10),
        Margin = new Thickness(0, 2, 0, 12),
        CornerRadius = new CornerRadius(0),
        Child = new TextBlock
        {
            Text = t,
            FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4)),
            TextWrapping = TextWrapping.Wrap,
        },
    };
}
