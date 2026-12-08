using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SpecGen.Core;

// UseWindowsForms와의 타입 충돌 해소 — UI는 WPF 계열로 고정
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using MessageBox = System.Windows.MessageBox;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace SpecEditor;

/// <summary>
/// middleware-spec 편집기. 편집 대상: meta/endpoints/callbacks/pushChannels/models/enums/timing.
/// 나머지 섹션(binaryProtocol, identifierMapping 등)은 저장 시 원본 보존(JsonExtensionData).
///
/// UI 구조: 개요 탭이 워크플로 6단계(문서→스펙→검증→생성→실측→배포)를 상시 표시하고,
/// 검증/생성 결과는 툴바 칩 + 하단 목록으로 요약된다.
/// </summary>
public partial class MainWindow : Window
{
    private MiddlewareSpec _spec = new();
    private string? _specPath;
    private bool _dirty;
    private bool _validatedOnce;
    private bool _lastValidationPassed;
    private ModelDef? _currentModel;
    private EnumDef? _currentEnum;
    private int _lastGeneratedFiles;

    /// <summary>벤더 프리셋이 채운 필드 — 벤더를 바꾸면 이 필드들은 새 프리셋 값으로 갱신됨.
    /// 사용자가 직접 수정하면 여기서 제거되어 이후 프리셋이 덮지 않음.</summary>
    private readonly HashSet<string> _presetOwnedFields = [];
    private bool _presetOwnedLogoFile;

    /// <summary>프리셋 대상 입력창 → 필드 라벨 (사용자 직접 수정 감지용).</summary>
    private readonly Dictionary<TextBox, string> _presetFieldLabels = [];

    private readonly ObservableCollection<EndpointDef> _endpoints = [];
    private readonly ObservableCollection<CallbackDef> _callbacks = [];
    private readonly ObservableCollection<PushChannelDef> _pushes = [];
    private readonly ObservableCollection<ModelDef> _models = [];
    private readonly ObservableCollection<PropertyDef> _properties = [];
    private readonly ObservableCollection<EnumDef> _enums = [];
    private readonly ObservableCollection<EnumValue> _enumValues = [];

    // ── 스키마가 정한 고정값 목록 — 그리드 드롭다운에서 선택 ──
    private static readonly string[] EndpointGroups = ["task", "storage", "map", "robot", "alarm", "container", "policy", "system"];
    private static readonly string[] HttpMethods = ["GET", "POST", "PUT", "DELETE"];
    private static readonly string[] ModelKinds = ["request", "response", "dto", "webSocket"];
    private static readonly string[] PropertyTypes = ["string", "int", "long", "double", "bool", "datetime", "object", "array", "enum"];
    private static readonly string[] PropertyItemTypes = ["string", "int", "long", "double", "bool", "enum", "object"];

    public MainWindow()
    {
        InitializeComponent();
        EndpointsGrid.ItemsSource = _endpoints;
        CallbacksGrid.ItemsSource = _callbacks;
        PushGrid.ItemsSource = _pushes;
        ModelsGrid.ItemsSource = _models;
        PropertiesGrid.ItemsSource = _properties;
        EnumsGrid.ItemsSource = _enums;
        EnumValuesGrid.ItemsSource = _enumValues;

        // 드롭다운 선택지 (스키마 enum과 동일)
        EndpointGroupColumn.ItemsSource = EndpointGroups;
        EndpointMethodColumn.ItemsSource = HttpMethods;
        CallbackMethodColumn.ItemsSource = HttpMethods;
        ModelKindColumn.ItemsSource = ModelKinds;
        PropertyTypeColumn.ItemsSource = PropertyTypes;
        PropertyItemTypeColumn.ItemsSource = PropertyItemTypes;

        // 벤더 프리셋 드롭다운 (직접 입력도 허용)
        MetaVendor.ItemsSource = VendorPresets.KnownVendors;

        // 프리셋 대상 필드 등록 — 사용자가 직접 고치면 프리셋 소유권 해제
        _presetFieldLabels.Add(MetaSystem, "시스템명");
        _presetFieldLabels.Add(MetaSpecDoc, "근거 문서");
        _presetFieldLabels.Add(MetaProject, "프로젝트명");
        _presetFieldLabels.Add(MetaNamespace, "루트 네임스페이스");
        _presetFieldLabels.Add(TimingHeartbeat, "하트비트 주기");
        _presetFieldLabels.Add(TimingHbTimeout, "타임아웃 횟수");
        _presetFieldLabels.Add(TimingReconnect, "재연결 지연");
        _presetFieldLabels.Add(TimingHttpTimeout, "HTTP 타임아웃");
        _presetFieldLabels.Add(TimingPoll, "폴링 주기");
        _presetFieldLabels.Add(TimingPageSize, "페이지 크기");

        HookDirtyTracking();
        UpdateOverview();
    }

    // ── 수정 상태(dirty) 추적 ────────────────────────────────

    private void HookDirtyTracking()
    {
        // 텍스트/체크 입력 — 논리 트리 순회(탭 미표시 콘텐츠 포함)
        foreach (var tb in FindLogicalChildren<TextBox>(this))
        {
            if (_presetFieldLabels.TryGetValue(tb, out var label))
            {
                // 프리셋 대상 필드 — 사용자가 직접 수정하면 프리셋 소유권 해제
                tb.TextChanged += (_, _) => { _presetOwnedFields.Remove(label); MarkDirty(); };
            }
            else
            {
                tb.TextChanged += (_, _) => MarkDirty();
            }
        }
        foreach (var cb in FindLogicalChildren<CheckBox>(this)) cb.Click += (_, _) => MarkDirty();
        foreach (var combo in FindLogicalChildren<ComboBox>(this)) combo.SelectionChanged += (_, _) => MarkDirty();

        // 편집 가능한 벤더 콤보박스 — 직접 타이핑도 더티로 감지
        MetaVendor.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => MarkDirty()));

        // 그리드: 셀 편집 완료 (행 추가/삭제는 ObservableCollection 구독으로 감지)
        foreach (var grid in new[] { EndpointsGrid, CallbacksGrid, PushGrid, ModelsGrid, PropertiesGrid, EnumsGrid, EnumValuesGrid })
        {
            grid.CellEditEnding += (_, _) => MarkDirty();
        }
        void Observe<T>(ObservableCollection<T> col) => col.CollectionChanged += (_, _) => MarkDirty();
        Observe(_endpoints); Observe(_callbacks); Observe(_pushes);
        Observe(_models); Observe(_properties); Observe(_enums); Observe(_enumValues);
    }

    private static IEnumerable<T> FindLogicalChildren<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T typed) yield return typed;
            foreach (var sub in FindLogicalChildren<T>(child)) yield return sub;
        }
    }

    private void MarkDirty()
    {
        if (_dirty) return;
        _dirty = true;
        UpdateTitle();
    }

    private void ClearDirty()
    {
        _dirty = false;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        var fileName = _specPath is null ? "새 스펙" : Path.GetFileName(_specPath);
        FileStatusText.Text = _dirty ? $"● {fileName} (수정됨)" : fileName;
        Title = _dirty
            ? $"● {fileName} — Middleware Spec Editor"
            : $"{fileName} — Middleware Spec Editor";
    }

    // ── 단축키 ───────────────────────────────────────────────

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        bool ctrl = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        switch (e.Key)
        {
            case System.Windows.Input.Key.F1: OpenHelp(); e.Handled = true; break;
            case System.Windows.Input.Key.F5: OnValidate(this, new RoutedEventArgs()); e.Handled = true; break;
            case System.Windows.Input.Key.S when ctrl: OnSave(this, new RoutedEventArgs()); e.Handled = true; break;
            case System.Windows.Input.Key.O when ctrl: OnOpen(this, new RoutedEventArgs()); e.Handled = true; break;
        }
    }

    private void OnHelp(object sender, RoutedEventArgs e) => OpenHelp();

    private void OpenHelp()
    {
        // 현재 탭의 Tag(주제 키)를 그대로 넘기면 HelpWindow에서 해당 주제가 자동 선택된다
        var topicKey = TabControlHost.SelectedItem is TabItem { Tag: string key } ? key : "start";
        var help = new HelpWindow(topicKey);
        help.Owner = this;
        help.ShowDialog();
    }

    // ── 새로 만들기 ──────────────────────────────────────────

    private void OnNew(object sender, RoutedEventArgs e)
    {
        if (_dirty && MessageBox.Show("수정 내용이 저장되지 않았습니다. 새로 만들까요?",
                "새로 만들기", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        _spec = new MiddlewareSpec();
        _specPath = null;
        _lastGeneratedFiles = 0;
        _validatedOnce = false;
        _lastValidationPassed = false;
        LoadToUi();
        IssuesList.Items.Clear();
        ShowCounts(0, 0, false);
        StatusText.Text = "새 스펙 — 기본정보부터 작성하세요. (F1 = 도움말)";
        StatusText.Foreground = FindResource("MutedBrush") as Brush ?? Brushes.Gray;
        ClearDirty();
        UpdateOverview();
    }

    // ── 벤더 프리셋 — 4개 로봇 벤더의 검증된 기본값 자동 채움 ──

    private void OnVendorPresetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (MetaVendor.SelectedItem is not string vendor || !VendorPresets.Map.TryGetValue(vendor, out var preset))
            return; // 직접 입력한 벤더 — 프리셋 없음

        ApplyVendorPreset(vendor, preset);
    }

    private void ApplyVendorPreset(string vendor, VendorPresets.Preset p)
    {
        var updated = new List<string>();
        var kept = new List<string>();

        // 빈 칸 또는 "이전 프리셋이 채운 값"은 새 프리셋 값으로 갱신.
        // 사용자가 직접 수정한 값(소유권 없음)은 절대 덮지 않음.
        void Fill(TextBox box, string? value, string label)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            bool owned = _presetOwnedFields.Contains(label);
            if (!string.IsNullOrWhiteSpace(box.Text) && !owned)
            {
                if (box.Text != value) kept.Add(label);
                return;
            }
            bool changed = box.Text != value;
            box.Text = value;
            _presetOwnedFields.Add(label);
            if (changed && !updated.Contains(label)) updated.Add(label);
        }

        Fill(MetaSystem, p.SystemName, "시스템명");
        Fill(MetaSpecDoc, p.SpecDoc, "근거 문서");
        Fill(MetaProject, p.ProjectName, "프로젝트명");
        Fill(MetaNamespace, p.RootNamespace, "루트 네임스페이스");
        Fill(TimingHeartbeat, p.HeartbeatIntervalMs?.ToString(), "하트비트 주기");
        Fill(TimingHbTimeout, p.HeartbeatTimeoutCount?.ToString(), "타임아웃 횟수");
        Fill(TimingReconnect, p.ReconnectDelayMs?.ToString(), "재연결 지연");
        Fill(TimingHttpTimeout, p.HttpTimeoutSeconds?.ToString(), "HTTP 타임아웃");
        Fill(TimingPoll, p.PollIntervalMs?.ToString(), "폴링 주기");
        Fill(TimingPageSize, p.PageQuerySize?.ToString(), "페이지 크기");

        // 로고 파일 — 프리셋 소유 필드는 벤더 변경 시 함께 갱신
        if (string.IsNullOrWhiteSpace(_spec.Meta.LogoFile) || _presetOwnedLogoFile)
        {
            if (_spec.Meta.LogoFile != p.LogoFile)
            {
                _spec.Meta.LogoFile = p.LogoFile;
                updated.Add("로고 파일");
            }
            _presetOwnedLogoFile = true;
        }

        MarkDirty();
        UpdateOverview();

        StatusText.Text = (updated.Count, kept.Count) switch
        {
            (0, 0) => $"{vendor} 프리셋 — 이미 모든 값이 최신입니다.",
            (_, 0) => $"✅ {vendor} 프리셋 적용 — 채움/갱신: {string.Join(", ", updated)}",
            (0, _) => $"{vendor} 프리셋 — 직접 수정한 값은 유지함: {string.Join(", ", kept)}",
            _      => $"✅ {vendor} 프리셋 적용 — 채움/갱신: {string.Join(", ", updated)} · 유지(직접 수정): {string.Join(", ", kept)}",
        };
        StatusText.Foreground = FindResource("SuccessBrush") as Brush ?? Brushes.Green;
    }

    // ── 열기/저장 ────────────────────────────────────────────

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Middleware Spec (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;

        try
        {
            _spec = SpecService.Load(dlg.FileName);
            _specPath = dlg.FileName;
            LoadToUi();
            ClearDirty();
            StatusText.Text = $"로드됨: {_specPath}";
            UpdateOverview();
            RunValidation(silent: true); // 로드 직후 자동 검증 — 한눈에 상태 파악
        }
        catch (Exception ex)
        {
            MessageBox.Show($"로드 실패:\n{ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        CollectFromUi();
        if (_specPath is null)
        {
            var dlg = new SaveFileDialog { Filter = "Middleware Spec (*.json)|*.json", FileName = "middleware-spec.json" };
            if (dlg.ShowDialog() != true) return;
            _specPath = dlg.FileName;
        }

        try
        {
            SpecService.Save(_spec, _specPath);
            ClearDirty();
            StatusText.Text = $"저장됨: {_specPath}";
            UpdateOverview();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"저장 실패:\n{ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ── 검증/생성 ────────────────────────────────────────────

    private void OnValidate(object sender, RoutedEventArgs e)
    {
        CollectFromUi();
        RunValidation(silent: false);
        UpdateOverview();
    }

    private void RunValidation(bool silent)
    {
        var vr = SpecService.Validate(_spec);

        IssuesList.Items.Clear();
        foreach (var err in vr.Errors) IssuesList.Items.Add(MakeIssueItem($"✗ {err}", FindResource("ErrorBrush") as Brush));
        foreach (var warn in vr.Warnings) IssuesList.Items.Add(MakeIssueItem($"⚠ {warn}", FindResource("WarnBrush") as Brush));

        _validatedOnce = true;
        _lastValidationPassed = vr.IsValid;
        ShowCounts(vr.Errors.Count, vr.Warnings.Count, vr.IsValid);

        if (vr.IsValid)
        {
            StatusText.Text = vr.Warnings.Count == 0
                ? "✅ 검증 통과 (오류 0 / 경고 0) — 코드 생성 가능"
                : $"✅ 검증 통과 (오류 0 / 경고 {vr.Warnings.Count}) — 경고 확인 권장";
            StatusText.Foreground = FindResource("SuccessBrush") as Brush ?? Brushes.Green;
            if (!silent && vr.Warnings.Count == 0)
                IssuesList.Items.Add(MakeIssueItem("✓ 스펙 유효 — [⚙ 코드 생성...]으로 골격 코드를 만들 수 있습니다.", FindResource("SuccessBrush") as Brush));
        }
        else
        {
            StatusText.Text = $"❌ 검증 실패 — 오류 {vr.Errors.Count}개 (하단 목록 참고)";
            StatusText.Foreground = FindResource("ErrorBrush") as Brush ?? Brushes.Red;
        }
    }

    private void ShowCounts(int errors, int warnings, bool valid)
    {
        ErrorChip.Visibility = errors > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarnChip.Visibility = warnings > 0 ? Visibility.Visible : Visibility.Collapsed;
        OkChip.Visibility = valid && errors == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (errors > 0) ErrorChipText.Text = $"✗ 오류 {errors}";
        if (warnings > 0) WarnChipText.Text = $"⚠ 경고 {warnings}";
        if (valid) OkChipText.Text = warnings > 0 ? "✓ 생성 가능 (경고 있음)" : "✓ 정상";
    }

    private static TextBlock MakeIssueItem(string text, Brush? brush) => new()
    {
        Text = text,
        Foreground = brush ?? Brushes.DimGray,
        Margin = new Thickness(0, 3, 0, 3),
    };

    private void OnGenerate(object sender, RoutedEventArgs e)
    {
        CollectFromUi();
        var vr = SpecService.Validate(_spec);
        if (!vr.IsValid)
        {
            MessageBox.Show($"검증 오류 {vr.Errors.Count}개를 먼저 해결하세요.\n[✔ 검증] 버튼(F5)으로 확인.",
                "생성 중단", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "생성된 프로젝트가 출력될 폴더 선택",
            ShowNewFolderButton = true,
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            var result = CodeGenerator.Generate(_spec, dlg.SelectedPath);
            _lastGeneratedFiles = result.FilesWritten;

            IssuesList.Items.Clear();
            foreach (var w in result.Warnings) IssuesList.Items.Add(MakeIssueItem($"⚠ {w}", FindResource("WarnBrush") as Brush));
            foreach (var f in result.WrittenFiles) IssuesList.Items.Add(MakeIssueItem($"✓ {f}", FindResource("SuccessBrush") as Brush));

            StatusText.Text = $"✅ 생성 완료: {result.FilesWritten}개 파일 → {dlg.SelectedPath}";
            StatusText.Foreground = FindResource("SuccessBrush") as Brush ?? Brushes.Green;
            ShowCounts(0, result.Warnings.Count, true);
            WarnChip.Visibility = result.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (result.Warnings.Count > 0) WarnChipText.Text = $"⚠ 경고 {result.Warnings.Count}";
            UpdateOverview();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"생성 실패:\n{ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ── 개요 탭 갱신 — "한눈에 이해"의 핵심 ──────────────────

    private void UpdateOverview()
    {
        var vr = SpecService.Validate(_spec);
        bool hasContent = _spec.Endpoints.Count + _spec.Callbacks.Count + _spec.PushChannels.Count + _spec.Models.Count > 0;

        SetStep(1, !string.IsNullOrWhiteSpace(_spec.Meta.SpecDoc),
            _spec.Meta.SpecDoc is { Length: > 0 } doc ? $"근거 문서: {doc}" : "기본정보 탭에서 근거 문서를 등록하세요");
        SetStep(2, hasContent,
            $"엔드포인트 {_spec.Endpoints.Count} · 콜백 {_spec.Callbacks.Count} · 푸시 {_spec.PushChannels.Count} · 모델 {_spec.Models.Count} · 열거형 {_spec.Enums.Count}");
        SetStep(3, _validatedOnce && _lastValidationPassed,
            vr.Errors.Count > 0 ? $"❌ 오류 {vr.Errors.Count}개 — 수정 필요"
            : _validatedOnce && vr.Warnings.Count > 0 ? $"⚠ 통과 (경고 {vr.Warnings.Count}개)"
            : _validatedOnce ? "✅ 통과 (오류 0 / 경고 0)"
            : "아직 검증하지 않음 — [✔ 검증] 또는 F5");
        SetStep(4, _lastGeneratedFiles > 0,
            _lastGeneratedFiles > 0 ? $"마지막 생성: {_lastGeneratedFiles}개 파일" : "생성 이력 없음 — [⚙ 코드 생성...]");
        SetStep(5, _spec.Meta.SpecDocVerified,
            _spec.Meta.SpecDocVerified ? "실측 대조 완료" : "tools/frame-check.mjs — CHK 불일치는 FAIL (종료코드 1)");
        SetStep(6, _spec.Meta.SpecDocVerified,
            _spec.Meta.SpecDocVerified ? "✅ 배포 허용 — specDocVerified=true" : "미체크 — 검증 전에는 배포 금지");

        // 배포 게이트 카드
        if (_spec.Meta.SpecDocVerified)
        {
            OvGateCard.Background = FindResource("SuccessSoftBrush") as Brush;
            OvGateCard.BorderBrush = FindResource("SuccessBorderBrush") as Brush;
            OvGateTitle.Text = "✅ 배포 게이트: 검증 완료";
            OvGateTitle.Foreground = FindResource("SuccessBrush") as Brush;
            OvGateDetail.Text = "실기 트래픽으로 문서를 검증했습니다 — 배포 가능 상태입니다.";
        }
        else
        {
            OvGateCard.Background = FindResource("WarnSoftBrush") as Brush;
            OvGateCard.BorderBrush = FindResource("WarnBorderBrush") as Brush;
            OvGateTitle.Text = "🚧 배포 게이트: 미검증";
            OvGateTitle.Foreground = FindResource("WarnBrush") as Brush;
            OvGateDetail.Text = "실기 트래픽 검증 전에는 배포 금지 — MachineStatus LEN 사례처럼 문서가 틀릴 수 있습니다.";
        }

        // 통계
        OvStatEndpoints.Text = _spec.Endpoints.Count.ToString();
        OvStatCallbacks.Text = _spec.Callbacks.Count.ToString();
        OvStatPush.Text = _spec.PushChannels.Count.ToString();
        OvStatModels.Text = _spec.Models.Count.ToString();
        OvStatEnums.Text = _spec.Enums.Count.ToString();
        OvStatProps.Text = _spec.Models.Sum(m => m.Properties.Count).ToString();

        // 채널
        var ch = _spec.Channels;
        var channels = new List<string>();
        if (ch?.Mqtt?.Enabled == true) channels.Add("MQTT ✓");
        if (ch?.Amqp?.Enabled == true) channels.Add("AMQP ✓");
        if (ch?.Opcua?.Enabled == true) channels.Add("OPC-UA ✓");
        if (ch?.Modbus?.Enabled == true) channels.Add("Modbus ✓");
        OvChannelText.Text = channels.Count > 0
            ? "활성: " + string.Join(" · ", channels) + " — 채널당 Port/Adapter/Client 3종 생성"
            : "활성 채널 없음 — MQTT/AMQP/OPC-UA/Modbus는 스펙 channels 섹션에서 활성화";

        // 스펙 정보
        var metaLines = new List<string>
        {
            $"벤더: {(string.IsNullOrWhiteSpace(_spec.Meta.VendorName) ? "—" : _spec.Meta.VendorName)}",
            $"시스템: {(string.IsNullOrWhiteSpace(_spec.Meta.SystemName) ? "—" : _spec.Meta.SystemName)}",
        };
        if (!string.IsNullOrWhiteSpace(_spec.Meta.ProjectName)) metaLines.Add($"프로젝트: {_spec.Meta.ProjectName}");
        if (!string.IsNullOrWhiteSpace(_spec.Meta.RootNamespace)) metaLines.Add($"네임스페이스: {_spec.Meta.RootNamespace}");
        OvMetaText.Text = string.Join("   ·   ", metaLines);
    }

    private void SetStep(int n, bool done, string detail)
    {
        var icon = (TextBlock?)FindName($"OvStepIcon{n}");
        var card = (Border?)FindName($"OvStep{n}");
        var sub = (TextBlock?)FindName($"OvStepSub{n}");
        if (icon is null || card is null || sub is null) return;

        icon.Text = done ? "✔" : n switch { 1 => "①", 2 => "②", 3 => "③", 4 => "④", 5 => "⑤", _ => "⑥" };
        icon.Foreground = FindResource(done ? "SuccessBrush" : "MutedBrush") as Brush;
        card.Background = FindResource(done ? "SuccessSoftBrush" : "PageBrush") as Brush;
        sub.Text = detail;
    }

    // ── UI ↔ 스펙 동기화 ─────────────────────────────────────

    private void LoadToUi()
    {
        // 새 스펙 상태 — 프리셋 소유권 초기화 (기존 필드 값은 "사용자 값" 취급)
        _presetOwnedFields.Clear();
        _presetOwnedLogoFile = false;

        MetaVendor.Text = _spec.Meta.VendorName;
        MetaSystem.Text = _spec.Meta.SystemName;
        MetaSpecDoc.Text = _spec.Meta.SpecDoc ?? "";
        MetaVerified.IsChecked = _spec.Meta.SpecDocVerified;
        MetaProject.Text = _spec.Meta.ProjectName ?? "";
        MetaNamespace.Text = _spec.Meta.RootNamespace ?? "Middleware";

        Refresh(_endpoints, _spec.Endpoints);
        Refresh(_callbacks, _spec.Callbacks);
        Refresh(_pushes, _spec.PushChannels);
        Refresh(_models, _spec.Models);
        _currentModel = null;
        _properties.Clear();
        Refresh(_enums, _spec.Enums);
        _currentEnum = null;
        _enumValues.Clear();

        if (_spec.Timing is { } t)
        {
            TimingHeartbeat.Text = t.HeartbeatIntervalMs?.ToString() ?? "";
            TimingHbTimeout.Text = t.HeartbeatTimeoutCount?.ToString() ?? "";
            TimingReconnect.Text = t.ReconnectDelayMs?.ToString() ?? "";
            TimingHttpTimeout.Text = t.HttpTimeoutSeconds?.ToString() ?? "";
            TimingPoll.Text = t.PollIntervalMs?.ToString() ?? "";
            TimingPageSize.Text = t.PageQuerySize?.ToString() ?? "";
        }
        UpdateTitle();
        UpdateOverview();
    }

    private void CollectFromUi()
    {
        _spec.Meta.VendorName = MetaVendor.Text;
        _spec.Meta.SystemName = MetaSystem.Text;
        _spec.Meta.SpecDoc = string.IsNullOrWhiteSpace(MetaSpecDoc.Text) ? null : MetaSpecDoc.Text;
        _spec.Meta.SpecDocVerified = MetaVerified.IsChecked == true;
        _spec.Meta.ProjectName = NullIfEmpty(MetaProject.Text);
        _spec.Meta.RootNamespace = string.IsNullOrWhiteSpace(MetaNamespace.Text) ? "Middleware" : MetaNamespace.Text;

        _spec.Endpoints = [.. _endpoints];
        _spec.Callbacks = [.. _callbacks];
        _spec.PushChannels = [.. _pushes];
        _spec.Models = [.. _models];
        if (_currentModel is not null) _currentModel.Properties = [.. _properties];
        _spec.Enums = [.. _enums];
        if (_currentEnum is not null) _currentEnum.Values = [.. _enumValues];

        int? ParseInt(string s) => int.TryParse(s, out var v) ? v : null;
        _spec.Timing = new TimingConfig
        {
            HeartbeatIntervalMs = ParseInt(TimingHeartbeat.Text),
            HeartbeatTimeoutCount = ParseInt(TimingHbTimeout.Text),
            ReconnectDelayMs = ParseInt(TimingReconnect.Text),
            HttpTimeoutSeconds = ParseInt(TimingHttpTimeout.Text),
            PollIntervalMs = ParseInt(TimingPoll.Text),
            PageQuerySize = ParseInt(TimingPageSize.Text),
        };
    }

    private static void Refresh<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source) target.Add(item);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // ── Endpoints ────────────────────────────────────────────

    private void OnAddEndpoint(object sender, RoutedEventArgs e)
    {
        var ep = new EndpointDef { Id = "NewEndpoint", Group = "task", Method = "POST", Path = "/rpc/new" };
        _endpoints.Add(ep);
        EndpointsGrid.SelectedItem = ep;
        UpdateOverview();
    }

    private void OnRemoveEndpoint(object sender, RoutedEventArgs e)
    {
        if (EndpointsGrid.SelectedItem is EndpointDef ep) { _endpoints.Remove(ep); UpdateOverview(); }
    }

    // ── Callbacks ────────────────────────────────────────────

    private void OnAddCallback(object sender, RoutedEventArgs e)
    {
        var cb = new CallbackDef { Id = "NewCallback", Method = "POST", Path = "/callback/new", RequestModel = "" };
        _callbacks.Add(cb);
        CallbacksGrid.SelectedItem = cb;
        UpdateOverview();
    }

    private void OnRemoveCallback(object sender, RoutedEventArgs e)
    {
        if (CallbacksGrid.SelectedItem is CallbackDef cb) { _callbacks.Remove(cb); UpdateOverview(); }
    }

    // ── PushChannels ─────────────────────────────────────────

    private void OnAddPush(object sender, RoutedEventArgs e)
    {
        var pc = new PushChannelDef { Id = "NewPushChannel", Path = "/push/new", RequestPayload = "" };
        _pushes.Add(pc);
        PushGrid.SelectedItem = pc;
        UpdateOverview();
    }

    private void OnRemovePush(object sender, RoutedEventArgs e)
    {
        if (PushGrid.SelectedItem is PushChannelDef pc) { _pushes.Remove(pc); UpdateOverview(); }
    }

    // ── Models / Properties ──────────────────────────────────

    private void OnAddModel(object sender, RoutedEventArgs e)
    {
        var m = new ModelDef { Name = "NewModel", Kind = "request" };
        _models.Add(m);
        ModelsGrid.SelectedItem = m;
        UpdateOverview();
    }

    private void OnRemoveModel(object sender, RoutedEventArgs e)
    {
        if (ModelsGrid.SelectedItem is ModelDef m)
        {
            _models.Remove(m);
            if (_currentModel == m) { _currentModel = null; _properties.Clear(); }
            UpdateOverview();
        }
    }

    private void OnModelSelected(object sender, SelectionChangedEventArgs e)
    {
        // 편집 중이던 프로퍼티를 이전 모델에 반영
        if (_currentModel is not null) _currentModel.Properties = [.. _properties];
        _currentModel = ModelsGrid.SelectedItem as ModelDef;
        Refresh(_properties, _currentModel?.Properties ?? []);
    }

    private void OnAddProperty(object sender, RoutedEventArgs e)
    {
        if (_currentModel is null)
        {
            MessageBox.Show("먼저 왼쪽에서 모델을 선택하세요.", "안내", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var p = new PropertyDef { Name = "newField", JsonName = "newField", Type = "string" };
        _properties.Add(p);
        PropertiesGrid.SelectedItem = p;
        UpdateOverview();
    }

    private void OnRemoveProperty(object sender, RoutedEventArgs e)
    {
        if (PropertiesGrid.SelectedItem is PropertyDef p) { _properties.Remove(p); UpdateOverview(); }
    }

    // ── Enums / Values ───────────────────────────────────────

    private void OnAddEnum(object sender, RoutedEventArgs e)
    {
        var en = new EnumDef { Name = "NewEnum" };
        _enums.Add(en);
        EnumsGrid.SelectedItem = en;
        UpdateOverview();
    }

    private void OnRemoveEnum(object sender, RoutedEventArgs e)
    {
        if (EnumsGrid.SelectedItem is EnumDef en)
        {
            _enums.Remove(en);
            if (_currentEnum == en) { _currentEnum = null; _enumValues.Clear(); }
            UpdateOverview();
        }
    }

    private void OnEnumSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_currentEnum is not null) _currentEnum.Values = [.. _enumValues];
        _currentEnum = EnumsGrid.SelectedItem as EnumDef;
        Refresh(_enumValues, _currentEnum?.Values ?? []);
    }

    private void OnAddEnumValue(object sender, RoutedEventArgs e)
    {
        if (_currentEnum is null)
        {
            MessageBox.Show("먼저 왼쪽에서 열거형을 선택하세요.", "안내", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var v = new EnumValue { Name = "NEW_VALUE", WireValue = "NEW_VALUE" };
        _enumValues.Add(v);
        EnumValuesGrid.SelectedItem = v;
        UpdateOverview();
    }

    private void OnRemoveEnumValue(object sender, RoutedEventArgs e)
    {
        if (EnumValuesGrid.SelectedItem is EnumValue v) { _enumValues.Remove(v); UpdateOverview(); }
    }
}
