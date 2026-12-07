using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpecGen.Core;

// UseWindowsForms와의 타입 충돌 해소 — UI는 WPF 계열로 고정
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using MessageBox = System.Windows.MessageBox;

namespace SpecEditor;

/// <summary>
/// middleware-spec 편집기. 편집 대상: meta/endpoints/callbacks/pushChannels/models/enums/timing.
/// 나머지 섹션(binaryProtocol, identifierMapping 등)은 저장 시 원본 보존(JsonExtensionData).
/// </summary>
public partial class MainWindow : Window
{
    private MiddlewareSpec _spec = new();
    private string? _specPath;
    private ModelDef? _currentModel;
    private EnumDef? _currentEnum;

    private readonly ObservableCollection<EndpointDef> _endpoints = [];
    private readonly ObservableCollection<CallbackDef> _callbacks = [];
    private readonly ObservableCollection<PushChannelDef> _pushes = [];
    private readonly ObservableCollection<ModelDef> _models = [];
    private readonly ObservableCollection<PropertyDef> _properties = [];
    private readonly ObservableCollection<EnumDef> _enums = [];
    private readonly ObservableCollection<EnumValue> _enumValues = [];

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
    }

    // ── 도움말 ───────────────────────────────────────────────

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.F1) { OpenHelp(); e.Handled = true; }
    }

    private void OnHelp(object sender, RoutedEventArgs e) => OpenHelp();

    private void OpenHelp()
    {
        // 탭 인덱스(0=기본정보 ~ 6=통신 파라미터)를 그대로 넘기면
        // HelpWindow에서 해당 탭의 주제가 자동 선택된다 (-1이면 '시작하기')
        var help = new HelpWindow(TabControlHost.SelectedIndex);
        help.Owner = this;
        help.ShowDialog();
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
            StatusText.Text = $"로드됨: {Path.GetFileName(_specPath)}";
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
            StatusText.Text = $"저장됨: {Path.GetFileName(_specPath)}";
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
        var vr = SpecService.Validate(_spec);

        IssuesList.Items.Clear();
        foreach (var err in vr.Errors)   IssuesList.Items.Add($"✗ {err}");
        foreach (var warn in vr.Warnings) IssuesList.Items.Add($"⚠ {warn}");

        StatusText.Text = vr.IsValid
            ? $"검증 통과 (오류 0 / 경고 {vr.Warnings.Count})"
            : $"검증 실패 — 오류 {vr.Errors.Count}개";
        StatusText.Foreground = vr.IsValid
            ? System.Windows.Media.Brushes.Green
            : System.Windows.Media.Brushes.Red;
    }

    private void OnGenerate(object sender, RoutedEventArgs e)
    {
        CollectFromUi();
        var vr = SpecService.Validate(_spec);
        if (!vr.IsValid)
        {
            MessageBox.Show($"검증 오류 {vr.Errors.Count}개를 먼저 해결하세요.\n[검증] 버튼으로 확인.",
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
            IssuesList.Items.Clear();
            foreach (var w in result.Warnings) IssuesList.Items.Add($"⚠ {w}");
            foreach (var f in result.WrittenFiles) IssuesList.Items.Add($"✓ {f}");
            StatusText.Text = $"생성 완료: {result.FilesWritten}개 파일 → {dlg.SelectedPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"생성 실패:\n{ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ── UI ↔ 스펙 동기화 ─────────────────────────────────────

    private void LoadToUi()
    {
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
    }

    private void OnRemoveEndpoint(object sender, RoutedEventArgs e)
    {
        if (EndpointsGrid.SelectedItem is EndpointDef ep) _endpoints.Remove(ep);
    }

    // ── Callbacks ────────────────────────────────────────────

    private void OnAddCallback(object sender, RoutedEventArgs e)
    {
        var cb = new CallbackDef { Id = "NewCallback", Method = "POST", Path = "/callback/new", RequestModel = "" };
        _callbacks.Add(cb);
        CallbacksGrid.SelectedItem = cb;
    }

    private void OnRemoveCallback(object sender, RoutedEventArgs e)
    {
        if (CallbacksGrid.SelectedItem is CallbackDef cb) _callbacks.Remove(cb);
    }

    // ── PushChannels ─────────────────────────────────────────

    private void OnAddPush(object sender, RoutedEventArgs e)
    {
        var pc = new PushChannelDef { Id = "NewPushChannel", Path = "/push/new", RequestPayload = "" };
        _pushes.Add(pc);
        PushGrid.SelectedItem = pc;
    }

    private void OnRemovePush(object sender, RoutedEventArgs e)
    {
        if (PushGrid.SelectedItem is PushChannelDef pc) _pushes.Remove(pc);
    }

    // ── Models / Properties ──────────────────────────────────

    private void OnAddModel(object sender, RoutedEventArgs e)
    {
        var m = new ModelDef { Name = "NewModel", Kind = "request" };
        _models.Add(m);
        ModelsGrid.SelectedItem = m;
    }

    private void OnRemoveModel(object sender, RoutedEventArgs e)
    {
        if (ModelsGrid.SelectedItem is ModelDef m)
        {
            _models.Remove(m);
            if (_currentModel == m) { _currentModel = null; _properties.Clear(); }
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
    }

    private void OnRemoveProperty(object sender, RoutedEventArgs e)
    {
        if (PropertiesGrid.SelectedItem is PropertyDef p) _properties.Remove(p);
    }

    // ── Enums / Values ───────────────────────────────────────

    private void OnAddEnum(object sender, RoutedEventArgs e)
    {
        var en = new EnumDef { Name = "NewEnum" };
        _enums.Add(en);
        EnumsGrid.SelectedItem = en;
    }

    private void OnRemoveEnum(object sender, RoutedEventArgs e)
    {
        if (EnumsGrid.SelectedItem is EnumDef en)
        {
            _enums.Remove(en);
            if (_currentEnum == en) { _currentEnum = null; _enumValues.Clear(); }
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
    }

    private void OnRemoveEnumValue(object sender, RoutedEventArgs e)
    {
        if (EnumValuesGrid.SelectedItem is EnumValue v) _enumValues.Remove(v);
    }
}
