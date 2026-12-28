using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace SkonDeck
{
    /// <summary>
    /// 버튼·페이지·사용량 칸을 고치는 편집 화면.
    /// 보통 창이라 마우스로도, 엣지 위에 띄워 손가락으로도 쓸 수 있다.
    /// 복사본을 고치다가 "저장"을 누르면 config.json에 쓰고(이전 파일은 백업) 버튼판에 바로 반영한다.
    /// </summary>
    internal sealed class EditorWindow : Window
    {
        private static readonly Brush Bg = B("#14161B");
        private static readonly Brush Panel = B("#1D2027");
        private static readonly Brush Cell = B("#2A2E38");
        private static readonly Brush CellEmpty = B("#191B21");
        private static readonly Brush Stroke = B("#323743");
        private static readonly Brush Accent = B("#4A6FA5");
        private static readonly Brush Text = B("#F2F3F5");
        private static readonly Brush Quiet = B("#9AA0AA");
        private static readonly Brush Danger = B("#B5484B");
        private static readonly FontFamily Ui = new("Malgun Gothic, Segoe UI");

        private static readonly (string Type, string Name)[] ActionTypes =
        {
            ("launch", "프로그램 실행"),
            ("openUrl", "링크 열기"),
            ("openPath", "폴더·파일 열기"),
            ("hotkey", "단축키 보내기"),
            ("openPage", "다른 페이지로"),
            ("paste", "글 붙여넣기"),
            ("multi", "여러 동작 한 번에"),
            ("window", "지금 창 보내기"),
            ("tile", "창 바둑판 정렬"),
            ("layoutSave", "창 배치 저장"),
            ("layoutRestore", "창 배치 불러오기"),
            ("pinWindow", "지금 창 고정·풀기"),
            ("audio", "소리·마이크"),
        };

        private static readonly (string Op, string Name)[] AudioOps =
        {
            ("volUp", "소리 크게(5%씩)"),
            ("volDown", "소리 작게(5%씩)"),
            ("mute", "소리 켜고 끄기"),
            ("micMute", "마이크 켜고 끄기"),
        };

        private static readonly (string Op, string Name)[] WindowOps =
        {
            ("toMonitor", "정한 번호 모니터로"),
            ("nextMonitor", "다음 모니터로"),
            ("left", "왼쪽 반"),
            ("right", "오른쪽 반"),
            ("maximize", "최대화(다시 누르면 원래대로)"),
        };

        private static readonly (string Type, string Name)[] StepNames =
        {
            ("launch", "프로그램 실행"),
            ("openUrl", "링크 열기"),
            ("openPath", "폴더·파일 열기"),
        };

        private static readonly (int Dow, string Name)[] DayNames = { (1, "월"), (2, "화"), (3, "수"), (4, "목"), (5, "금"), (6, "토"), (0, "일") };
        private int _bellSet;

        private static readonly string[] Swatches = { "", "#2F5D50", "#3B5B8C", "#5B3E7A", "#7A4A2E", "#7A2E3E", "#4A4F5C" };

        private readonly DeckConfig _cfg;
        private readonly ProfileConfig _profile;
        private readonly Action<DeckConfig> _save;
        private readonly bool _onEdge;
        private PageConfig _page;
        private ButtonConfig? _sel;
        private bool _dirty;

        private readonly WrapPanel _tabs = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly Grid _grid = new() { Margin = new Thickness(8) };
        private readonly StackPanel _props = new() { Margin = new Thickness(20) };
        private readonly TextBlock _status = new() { Foreground = B("#FFC970"), FontSize = 16, Margin = new Thickness(16, 8, 16, 12), TextWrapping = TextWrapping.Wrap };

        private readonly HashSet<string> _deletedLayouts = new();
        private bool _areaTouched, _lockTouched, _widgetsTouched;
        private readonly HashSet<string> _unpinned = new();

        // 끌어 옮기기
        private Border? _dragSource;
        private Point _dragStart;
        private bool _dragging;

        public EditorWindow(DeckConfig current, Action<DeckConfig> save, bool onEdge)
        {
            _cfg = ConfigStore.Clone(current);
            _profile = _cfg.Profiles.Find(p => p.Name == _cfg.ActiveProfile) ?? _cfg.Profiles[0];
            if (_profile.Pages.Count == 0) _profile.Pages.Add(new PageConfig());
            _page = _profile.Pages[0];
            _save = save;
            _onEdge = onEdge;

            Title = "skondeck 편집";
            Icon = AppIcon.Window();
            Background = Bg;
            FontFamily = Ui;
            FontSize = 17;
            Foreground = Text;
            Topmost = true; // 엣지 위의 버튼판보다 앞에 보이게
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = 1300; Height = 680;
            Content = Build();
            SourceInitialized += (_, _) => PlaceOnMonitor();
            Closing += OnClosing;
            Refresh();
        }

        // ───────────── 화면 구성 ─────────────

        private UIElement Build()
        {
            var root = new DockPanel();

            // 위: 페이지 탭, 페이지 관리, 사용량 칸, 저장·닫기
            var top = new DockPanel { Margin = new Thickness(16, 14, 16, 6) };
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Check("Claude 사용량", _cfg.Usage.Claude, v => { _cfg.Usage.Claude = v; Dirty(); }));
            right.Children.Add(Check("Claude 비공식 가져오기", _cfg.Usage.ClaudeOAuth, v => { _cfg.Usage.ClaudeOAuth = v; Dirty(); }));
            right.Children.Add(Check("Claude 로그인 저절로 새로 고치기", _cfg.Usage.ClaudeAutoRenew, v => { _cfg.Usage.ClaudeAutoRenew = v; Dirty(); }));
            right.Children.Add(Check("Codex 사용량", _cfg.Usage.Codex, v => { _cfg.Usage.Codex = v; Dirty(); }));
            right.Children.Add(Btn("저장", Accent, (_, _) => Save()));
            right.Children.Add(Btn("닫기", Cell, (_, _) => Close()));
            DockPanel.SetDock(right, Dock.Right);
            top.Children.Add(right);
            top.Children.Add(_tabs);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            DockPanel.SetDock(_status, Dock.Bottom);
            root.Children.Add(_status);

            // 가운데: 왼쪽 버튼판 미리보기, 오른쪽 선택한 버튼 설정
            var body = new Grid { Margin = new Thickness(8, 0, 8, 0) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(470) });
            body.Children.Add(_grid);
            var propsHost = new Border
            {
                Background = Panel, CornerRadius = new CornerRadius(16), Margin = new Thickness(8),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly, Content = _props },
            };
            Grid.SetColumn(propsHost, 1);
            body.Children.Add(propsHost);
            root.Children.Add(body);
            return root;
        }

        private void Refresh()
        {
            BuildTabs();
            BuildGrid();
            BuildProps();
        }

        private void BuildTabs()
        {
            _tabs.Children.Clear();
            foreach (var p in _profile.Pages)
            {
                var page = p;
                _tabs.Children.Add(Btn(p.Name, p == _page ? Accent : Cell, (_, _) => { _page = page; _sel = null; Refresh(); }));
            }
            _tabs.Children.Add(Btn("+ 페이지", Cell, (_, _) => AddPage()));
        }

        private void BuildGrid()
        {
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _grid.ColumnDefinitions.Clear();
            int cols = Math.Clamp(_page.Grid.Cols, 1, 12), rows = Math.Clamp(_page.Grid.Rows, 1, 6);
            for (int c = 0; c < cols; c++) _grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < rows; r++) _grid.RowDefinitions.Add(new RowDefinition());

            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var b = Find(c, r);
                var cell = new Border
                {
                    Background = b == null ? CellEmpty : (TryB(b.Color) ?? Cell),
                    BorderBrush = b != null && b == _sel ? Accent : Stroke,
                    BorderThickness = new Thickness(b != null && b == _sel ? 4 : 2),
                    CornerRadius = new CornerRadius(14),
                    Margin = new Thickness(6),
                    Tag = (c, r),
                    Cursor = Cursors.Hand,
                    Child = b == null
                        ? new TextBlock { Text = "+", FontSize = 34, Foreground = Quiet, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                        : CellContent(b),
                };
                cell.MouseLeftButtonDown += CellDown;
                cell.MouseMove += CellMove;
                cell.MouseLeftButtonUp += CellUp;
                Grid.SetColumn(cell, c); Grid.SetRow(cell, r);
                _grid.Children.Add(cell);
            }
        }

        private static UIElement CellContent(ButtonConfig b)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var icon = IconLoader.Load(b);
            if (icon != null) stack.Children.Add(new Image { Source = icon, Width = 40, Height = 40, Margin = new Thickness(0, 0, 0, 6) });
            stack.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(b.Label) ? "(이름 없음)" : b.Label, FontSize = 16, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            return stack;
        }

        private void BuildProps()
        {
            _props.Children.Clear();
            if (_sel == null)
            {
                _props.Children.Add(Heading("버튼 설정"));
                _props.Children.Add(Note("왼쪽 버튼판에서 버튼을 누르면 여기서 고칠 수 있어요. 빈칸(+)을 누르면 새 버튼이 생겨요. 버튼을 끌어서 다른 칸에 놓으면 자리가 바뀌어요."));
                _props.Children.Add(Heading("이 페이지"));
                var name = Input(_page.Name, v => { _page.Name = v; Dirty(); BuildTabs(); });
                _props.Children.Add(Field("페이지 이름", name));
                _props.Children.Add(Field("칸 수(가로 x 세로)", Row(
                    Combo(new[] { "3", "4", "5", "6", "7", "8" }, _page.Grid.Cols.ToString(), v => { _page.Grid.Cols = int.Parse(v); Dirty(); BuildGrid(); }),
                    Combo(new[] { "2", "3", "4" }, _page.Grid.Rows.ToString(), v => { _page.Grid.Rows = int.Parse(v); Dirty(); BuildGrid(); }))));
                if (_profile.Pages.Count > 1)
                    _props.Children.Add(Btn("이 페이지 삭제", Danger, (_, _) => DeletePage()));

                _props.Children.Add(Heading("엣지 화면"));
                var mons = Monitors.All();
                var monItems = new List<(string V, string N)> { ("auto", "자동(가로로 긴 화면을 찾기)") };
                foreach (var m in mons) monItems.Add((m.Index.ToString(), $"{m.Index}번 화면 {m.Bounds.Width}x{m.Bounds.Height}{(m.IsPrimary ? " (주 모니터)" : "")}"));
                var monNames = monItems.Select(x => x.N).ToArray();
                var curMon = monItems.FirstOrDefault(x => string.Equals(x.V, _cfg.Display.Monitor, StringComparison.OrdinalIgnoreCase));
                _props.Children.Add(Field("skondeck을 띄울 화면", Combo(monNames, curMon.N ?? monNames[0], v =>
                {
                    _cfg.Display.Monitor = monItems[Array.IndexOf(monNames, v)].V;
                    _cfg.Display.MonitorKey = mons.Find(m => m.Index.ToString() == _cfg.Display.Monitor)?.Key ?? "";
                    Dirty();
                })));
                string[] areas = { "화면 전체", "아래쪽에 붙이기", "위쪽에 붙이기", "마우스로 정한 자리" };
                string curArea = _cfg.Display.Area switch { "bottom" => areas[1], "top" => areas[2], "free" => areas[3], _ => areas[0] };
                var sizeInfo = new TextBlock { FontSize = 15, Foreground = Quiet, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
                void ShowSize()
                {
                    var target = Monitors.Pick(Monitors.All(), _cfg.Display);
                    if (target == null) { sizeInfo.Text = "고른 화면을 지금 찾지 못했어요."; return; }
                    if (_cfg.Display.IsFree)
                    {
                        sizeInfo.Text = _cfg.Display.FreeRect is { Length: 4 } f
                            ? $"마우스로 정한 자리: {f[2] - f[0]}x{f[3] - f[1]} (위치 {f[0]},{f[1]})"
                            : "아직 마우스로 정한 자리가 없어요. 잠금을 풀고 덱을 끌어 놓아 주세요.";
                        return;
                    }
                    var r = _cfg.Display.AreaOf(target.Bounds);
                    sizeInfo.Text = $"버튼판 크기: {r.Width}x{r.Height} (화면 {target.Bounds.Width}x{target.Bounds.Height})";
                }
                var sizePanel = new StackPanel();
                StackPanel PercentRow(string label, int min, int max, Func<int> get, Action<int> set)
                {
                    var val = new TextBlock { FontSize = 17, Foreground = Text, Width = 60, VerticalAlignment = VerticalAlignment.Center, Text = $"{get()}%" };
                    var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), TickFrequency = 5, IsSnapToTickEnabled = true, Width = 260, VerticalAlignment = VerticalAlignment.Center };
                    slider.ValueChanged += (_, e) => { set((int)e.NewValue); val.Text = $"{(int)e.NewValue}%"; Dirty(); ShowSize(); };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                    row.Children.Add(new TextBlock { Text = label, FontSize = 16, Foreground = Quiet, Width = 50, VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(slider);
                    row.Children.Add(val);
                    return row;
                }
                sizePanel.Children.Add(PercentRow("높이", 10, 90, () => _cfg.Display.HeightPercent, v => _cfg.Display.HeightPercent = v));
                sizePanel.Children.Add(PercentRow("너비", 30, 100, () => _cfg.Display.WidthPercent, v => _cfg.Display.WidthPercent = v));
                sizePanel.Visibility = _cfg.Display.IsHalf ? Visibility.Visible : Visibility.Collapsed;
                _props.Children.Add(Field("그 화면에서 쓸 부분", Combo(areas, curArea, v =>
                {
                    _cfg.Display.Area = v == areas[1] ? "bottom" : v == areas[2] ? "top" : v == areas[3] ? "free" : "full";
                    _areaTouched = true;
                    sizePanel.Visibility = _cfg.Display.IsHalf ? Visibility.Visible : Visibility.Collapsed;
                    Dirty(); ShowSize();
                })));
                _props.Children.Add(sizePanel);
                _props.Children.Add(sizeInfo);
                _props.Children.Add(Check("덱·칸 자리 잠그기(풀면 마우스로 옮기고 크기를 바꿔요)", _cfg.Display.Locked, v => { _cfg.Display.Locked = v; _lockTouched = true; Dirty(); }));
                _props.Children.Add(Note("잠금을 풀면 덱 위에 파란 줄이 생겨요. 그 줄을 끌면 덱이 옮겨지고, 덱 테두리를 끌면 덱 크기가 바뀌어요. 칸(시계·달력·버튼·사용량) 안 빈 곳을 끌면 칸이 옮겨지고, 칸 오른쪽 아래 모서리를 끌면 칸 크기가 바뀌어요. 다 되면 파란 줄의 '잠그기'를 눌러 주세요."));
                string[] lays = { "기본(왼쪽 시계·가운데 버튼·오른쪽 사용량)", "세로로 쌓기(위 시계·달력, 가운데 버튼, 아래 사용량)", "직접 배치(덱에서 끌어 옮긴 그대로)" };
                string curLay = _cfg.Widgets is not { Count: > 0 } ? lays[0] : lays[2];
                _props.Children.Add(Field("칸 배치", Combo(lays, curLay, v =>
                {
                    if (v == lays[0]) _cfg.Widgets = null;
                    else if (v == lays[1]) _cfg.Widgets = WidgetPlace.Stacked();
                    else if (_cfg.Widgets is not { Count: > 0 }) _cfg.Widgets = WidgetPlace.Classic();
                    _widgetsTouched = true;
                    Dirty();
                })));
                {
                    var val = new TextBlock { FontSize = 17, Foreground = Text, Width = 60, VerticalAlignment = VerticalAlignment.Center, Text = $"{_cfg.Display.TextScale}%" };
                    var slider = new Slider { Minimum = 80, Maximum = 160, Value = Math.Clamp(_cfg.Display.TextScale, 80, 160), TickFrequency = 5, IsSnapToTickEnabled = true, Width = 260, VerticalAlignment = VerticalAlignment.Center };
                    slider.ValueChanged += (_, e) => { _cfg.Display.TextScale = (int)e.NewValue; val.Text = $"{(int)e.NewValue}%"; Dirty(); };
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(slider);
                    row.Children.Add(val);
                    _props.Children.Add(Field("글씨 크기(양쪽 칸 글씨와 버튼 이름)", row));
                    _props.Children.Add(Note("크게 하면 양쪽 칸이 조금 넓어지고 글씨가 커져요. 칸 높이를 넘을 만큼은 커지지 않아요. 저장하면 바로 보여요."));
                }
                ShowSize();
                _props.Children.Add(Note("보통은 '자동'과 '화면 전체'면 돼요(제논 엣지처럼 가로로 긴 화면을 찾아요). 보통 화면의 일부에 띄우려면 그 화면 번호와 '아래쪽에 붙이기'(또는 위쪽)를 고르고 높이·너비를 정해 저장해 주세요. 버튼판은 그 크기에 맞춰 늘어나고, 다른 창을 최대화하면 나머지 자리에만 꽉 차요."));

                var cal = _cfg.Calendar;
                _props.Children.Add(Heading("달력"));
                _props.Children.Add(Check("달력 보이기", cal.Enabled, v => { cal.Enabled = v; Dirty(); }));
                string[] spots = { "왼쪽(시계 아래)", "오른쪽(사용량 위)" };
                _props.Children.Add(Field("위치", Combo(spots,
                    string.Equals(cal.Position, "right", StringComparison.OrdinalIgnoreCase) ? spots[1] : spots[0],
                    v => { cal.Position = v == spots[1] ? "right" : "left"; Dirty(); })));
                _props.Children.Add(Field("더할 휴일(예: 2027-03-02 재량휴업일, 쉼표로 구분)",
                    Input(string.Join(", ", cal.ExtraHolidays), v =>
                    {
                        cal.ExtraHolidays = new List<string>(Array.FindAll(v.Split(','), x => x.Trim().Length > 0).Select(x => x.Trim()));
                        Dirty();
                    })));
                _props.Children.Add(Note("토요일은 파란색, 일요일과 공휴일은 빨간색이에요. 대체공휴일도 계산해요. 임시공휴일·선거일은 여기에 더해 주세요."));

                _props.Children.Add(Heading("일정(구글 캘린더)"));
                var icsBox = new TextBox
                {
                    Text = string.Join(Environment.NewLine, cal.IcsUrls), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    MinHeight = 90, FontSize = 14, Padding = new Thickness(8), Background = Cell, Foreground = Text, BorderBrush = Stroke, CaretBrush = Text,
                };
                icsBox.TextChanged += (_, _) =>
                {
                    cal.IcsUrls = icsBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    Dirty();
                };
                _props.Children.Add(Field("iCal 형식의 비공개 주소(달력이 여러 개면 한 줄에 하나씩)", icsBox));
                var testResult = new TextBlock { FontSize = 15, Foreground = Quiet, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
                _props.Children.Add(Btn("연결 시험", Cell, async (_, _) =>
                {
                    if (cal.IcsUrls.Count == 0) { testResult.Text = "주소를 먼저 붙여 넣어 주세요."; return; }
                    testResult.Text = "불러오는 중…";
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var (cals, err) = await Schedule.FetchAsync(cal.IcsUrls, cts.Token);
                    var from = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                    int count = Schedule.Occurrences(cals, from, from.AddMonths(1)).Values.Sum(l => l.Count);
                    testResult.Text = (cals.Count > 0 ? $"달력 {cals.Count}개를 불러왔어요. 이번 달 일정 {count}개. " : "") + (err ?? "") + (err == null ? "저장하면 버튼판에 보여요." : "");
                }));
                _props.Children.Add(testResult);
                _props.Children.Add(Note("구글 캘린더 웹 → 설정 → 왼쪽 '내 캘린더의 설정'에서 달력 이름 → '캘린더 통합' → 'iCal 형식의 비공개 주소'를 복사해 붙여 넣어요. 읽기만 해요. 이 주소를 아는 사람은 일정을 볼 수 있으니 남에게 보내지 마세요. 새어 나갔다면 같은 곳의 '재설정'을 누르면 옛 주소가 막혀요. 학교 계정은 관리자가 막아 두었을 수 있어요."));
                BuildBellProps();

                _props.Children.Add(Heading("저장된 창 배치"));
                if (_cfg.WindowLayouts.Count == 0)
                    _props.Children.Add(Note("아직 없어요. 버튼 동작을 '창 배치 저장'으로 정해 누르면 생겨요."));
                foreach (var lay in _cfg.WindowLayouts.ToList())
                {
                    var l = lay;
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var del = Btn("지우기", Danger, (_, _) => { _cfg.WindowLayouts.Remove(l); _deletedLayouts.Add(l.Name); Dirty(); BuildProps(); });
                    DockPanel.SetDock(del, Dock.Right);
                    row.Children.Add(del);
                    row.Children.Add(new TextBlock { Text = $"{l.Name} · 창 {l.Windows.Count}개 · {l.SavedAt:M/d HH:mm}", FontSize = 16, Foreground = Text, VerticalAlignment = VerticalAlignment.Center });
                    _props.Children.Add(row);
                }
                _props.Children.Add(Btn("모니터 번호 보기", Cell, (_, _) => MonitorBadges.Show(_cfg)));

                _props.Children.Add(Heading("고정한 창"));
                if (_cfg.PinnedWindows.Count == 0)
                    _props.Children.Add(Note("아직 없어요. 버튼 동작을 '지금 창 고정·풀기'로 정해 누르면 생겨요."));
                foreach (var pin in _cfg.PinnedWindows.ToList())
                {
                    var pn = pin;
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var del = Btn("풀기", Danger, (_, _) => { _cfg.PinnedWindows.Remove(pn); _unpinned.Add(pn.Id); Dirty(); BuildProps(); });
                    DockPanel.SetDock(del, Dock.Right);
                    row.Children.Add(del);
                    string title = pn.Title.Length > 30 ? pn.Title[..30] + "…" : pn.Title;
                    row.Children.Add(new TextBlock { Text = $"{title} · {pn.Rect[2] - pn.Rect[0]}x{pn.Rect[3] - pn.Rect[1]}{(pn.State == "max" ? " · 최대화" : "")}", FontSize = 16, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                    _props.Children.Add(row);
                }

                _props.Children.Add(Heading("켜기"));
                _props.Children.Add(Check("Windows를 켤 때 skondeck 켜기(바로 적용돼요)", AutoStart.IsOn, v =>
                {
                    string? err = AutoStart.Set(v);
                    _status.Text = err ?? (v ? "이제 Windows를 켜면 skondeck도 켜져요." : "Windows를 켤 때 skondeck이 켜지지 않게 했어요.");
                }));
                _props.Children.Add(Note("작업 표시줄 오른쪽 skondeck 아이콘 메뉴에서도 켜고 끌 수 있어요. 자동 업데이트 뒤에도 고른 대로 남아요."));

                if (_cfg.PinnedWindows.Count > 1)
                    _props.Children.Add(Btn("모두 풀기", Danger, (_, _) =>
                    {
                        foreach (var pn in _cfg.PinnedWindows) _unpinned.Add(pn.Id);
                        _cfg.PinnedWindows.Clear();
                        Dirty(); BuildProps();
                        _status.Text = "저장하면 고정이 모두 풀려요.";
                    }));

                _props.Children.Add(Heading("메모"));
                _props.Children.Add(Check("메모 칸 보이기", _cfg.Memo.Enabled, v => { _cfg.Memo.Enabled = v; Dirty(); }));
                _props.Children.Add(Note("메모 칸은 '칸 배치'가 '세로로 쌓기'나 '직접 배치'일 때 보여요. '+ 적기'를 누르면 작은 창이 떠서 적을 수 있고, 메모를 누르면 완료 표시, ✕는 지우기예요. 메모는 이 컴퓨터에만 남아요."));
                _props.Children.Add(Heading("관리"));
                _props.Children.Add(Note("집과 학교 컴퓨터를 똑같이 맞출 때 '설정 내보내기…'로 파일을 만들고, 다른 컴퓨터에서 '설정 가져오기…'로 불러와요. 버튼·시정표·달력·창 배치·버튼 그림이 들어가요."));
                _props.Children.Add(Row(
                    Btn("설정 내보내기…", Cell, (_, _) =>
                    {
                        if (_dirty)
                        {
                            var ans = MessageBox.Show(this, "저장하지 않은 바뀐 점이 있어요. 먼저 저장하고 내보낼까요?\n'아니요'를 누르면 저장된 설정으로 내보내요.", "skondeck", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                            if (ans == MessageBoxResult.Cancel) return;
                            if (ans == MessageBoxResult.Yes && !Save()) return;
                        }
                        Deck?.ExportSettings();
                    }),
                    Btn("설정 가져오기…", Cell, (_, _) =>
                    {
                        if (_dirty && MessageBox.Show(this, "저장하지 않은 바뀐 점은 버려져요. 가져오기를 계속할까요?", "skondeck", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                        Deck?.ImportSettings(fromEditor: true);
                    })));
                _props.Children.Add(Note("가져오면 편집 화면이 닫히고 버튼판에 바로 반영돼요. 전 설정은 설정 폴더의 backups에 남아요."));
                _props.Children.Add(Row(
                    Btn("설정 폴더 열기", Cell, (_, _) => TrayIcon.Open("explorer.exe", $"\"{ConfigStore.Dir}\"")),
                    Btn("기록(로그) 보기", Cell, (_, _) => { if (File.Exists(Log.FilePath)) TrayIcon.Open("notepad.exe", $"\"{Log.FilePath}\""); else _status.Text = "아직 기록이 없어요."; })));
                _props.Children.Add(Btn("Claude Code 상태줄 연결하기", Cell, (_, _) => { if (Deck != null) TrayIcon.ConnectClaude(Deck); }));
                _props.Children.Add(Note("상태줄 연결은 터미널의 Claude Code에서 대화할 때마다 Claude 숫자를 받는 공식 방법이에요. 보통은 위쪽 'Claude 비공식 가져오기'만으로 돼요."));

                _props.Children.Add(Heading("시스템 정보"));
                _props.Children.Add(Check("CPU·메모리·네트워크 보이기", _cfg.SystemInfo.Enabled, v => { _cfg.SystemInfo.Enabled = v; Dirty(); }));
                _props.Children.Add(Note("오른쪽 사용량 칸 위에 2초마다 새로 보여요. 네트워크 막대는 최근 가장 빨랐던 속도를 기준으로 그려요."));
                return;
            }

            var b = _sel;
            var a = b.Action;
            _props.Children.Add(Heading("버튼 설정"));
            _props.Children.Add(Field("이름", Input(b.Label, v => { b.Label = v; Dirty(); BuildGrid(); })));

            int idx = Array.FindIndex(ActionTypes, t => string.Equals(t.Type, a.Type, StringComparison.OrdinalIgnoreCase));
            var names = Array.ConvertAll(ActionTypes, t => t.Name);
            _props.Children.Add(Field("동작", Combo(names, idx >= 0 ? names[idx] : names[0], v =>
            {
                a.Type = ActionTypes[Array.IndexOf(names, v)].Type;
                Dirty(); BuildProps(); BuildGrid();
            })));

            switch ((a.Type ?? "").ToLowerInvariant())
            {
                case "openurl":
                    _props.Children.Add(Field("주소", Input(a.Url ?? "https://", v => { a.Url = v; Dirty(); })));
                    _props.Children.Add(Check("크롬으로 열기", string.Equals(a.Browser, "chrome", StringComparison.OrdinalIgnoreCase),
                        v => { a.Browser = v ? "chrome" : null; Dirty(); BuildGrid(); }));
                    break;
                case "openpath":
                    var pathBox = Input(a.Path ?? "", v => { a.Path = v; Dirty(); });
                    _props.Children.Add(Field("경로", pathBox));
                    _props.Children.Add(Row(
                        Btn("파일 고르기", Cell, (_, _) => { var f = PickFile("모든 파일|*.*"); if (f != null) { pathBox.Text = f; } }),
                        Btn("폴더 고르기", Cell, (_, _) => { var d = PickFolder(); if (d != null) { pathBox.Text = d; } })));
                    break;
                case "hotkey":
                    _props.Children.Add(Field("단축키", HotkeyBox(a)));
                    _props.Children.Add(Note("칸을 누른 뒤 보낼 키를 그대로 눌러 주세요(예: Ctrl+C). 버튼을 누르면 지금 쓰고 있는 창에 그 키를 보내요."));
                    break;
                case "openpage":
                    var pageNames = _profile.Pages.ConvertAll(p => p.Name).ToArray();
                    var curPage = _profile.Pages.Find(p => p.Id == a.Page);
                    if (curPage == null && _profile.Pages.Count > 0) { curPage = _profile.Pages[0]; a.Page = curPage.Id; }
                    _props.Children.Add(Field("이동할 페이지", Combo(pageNames, curPage?.Name ?? "", v =>
                    {
                        a.Page = _profile.Pages.Find(p => p.Name == v)?.Id;
                        Dirty();
                    })));
                    break;
                case "paste":
                    var textBox = new TextBox
                    {
                        Text = a.Text ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, FontSize = 17,
                        Padding = new Thickness(10, 8, 10, 8), Background = Cell, Foreground = Text, BorderBrush = Stroke, CaretBrush = Text,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    };
                    textBox.TextChanged += (_, _) => { a.Text = textBox.Text; Dirty(); };
                    _props.Children.Add(Field("붙여 넣을 글(여러 줄 가능)", textBox));
                    _props.Children.Add(Note("버튼을 누르면 지금 쓰고 있는 창(한글, 엑셀, 크롬 등)의 글자 칸에 이 글이 들어가요. 잠깐 클립보드를 빌려 쓰고, 1초 안에 원래 복사해 둔 내용으로 되돌려요."));
                    break;
                case "multi":
                    a.Steps ??= new List<ActionConfig>();
                    BuildStepsProps(a);
                    break;
                case "window":
                {
                    var opNames = Array.ConvertAll(WindowOps, o => o.Name);
                    int oi = Array.FindIndex(WindowOps, o => string.Equals(o.Op, a.Window, StringComparison.OrdinalIgnoreCase));
                    if (oi < 0) { oi = 0; a.Window = "toMonitor"; }
                    _props.Children.Add(Field("어떻게", Combo(opNames, opNames[oi], v =>
                    {
                        a.Window = WindowOps[Array.IndexOf(opNames, v)].Op;
                        Dirty(); BuildProps();
                    })));
                    if (a.Window == "toMonitor") _props.Children.Add(Field("보낼 모니터", MonitorCombo(a.Monitor ?? 1, false, v => { a.Monitor = v; Dirty(); })));
                    _props.Children.Add(Note("버튼을 누르면 지금 쓰고 있는 창을 옮겨요. 배율이 다른 모니터로 가도 같은 비율 자리에 놓여요."));
                    MonitorHelp();
                    break;
                }
                case "pinwindow":
                    _props.Children.Add(Note("버튼을 누르면 지금 쓰고 있는 창을 그 자리에 고정해요. 고정한 창은 끌어서 옮기거나 크기를 바꿔도 손을 떼면 제자리로 돌아와요. 같은 창에서 다시 누르면 고정이 풀려요."));
                    _props.Children.Add(Note("먼저 '지금 창 보내기'나 '바둑판 정렬'로 자리를 맞춘 뒤 고정하면 좋아요. 고정한 창은 바둑판 정렬·창 배치 불러오기·종 자동 전환에서 빠져요. 고정은 skondeck이 켜져 있는 동안 지켜지고, 창을 닫았다 다시 열어도 같은 창이면 다시 고정해요."));
                    break;
                case "audio":
                {
                    int ai = Array.FindIndex(AudioOps, o => string.Equals(o.Op, a.Audio, StringComparison.OrdinalIgnoreCase));
                    if (ai < 0) { ai = 2; a.Audio = AudioOps[2].Op; }
                    var aNames = Array.ConvertAll(AudioOps, o => o.Name);
                    _props.Children.Add(Field("할 일", Combo(aNames, aNames[ai], v => { a.Audio = AudioOps[Array.IndexOf(aNames, v)].Op; Dirty(); BuildGrid(); })));
                    _props.Children.Add(Note("윈도우 기본 스피커·마이크를 바꿔요. 끈 상태면 버튼이 빨갛게 보여요(2초마다 확인). 마이크는 화상 수업용 기본 마이크가 따로 있으면 같이 꺼요."));
                    break;
                }
                case "tile":
                    _props.Children.Add(Field("정렬할 모니터", MonitorCombo(a.Monitor ?? 0, true, v => { a.Monitor = v; Dirty(); })));
                    _props.Children.Add(Note("그 모니터에 열린 창들을 바둑판처럼 나눠 꽉 채워요. 최소화한 창은 그대로 둬요."));
                    MonitorHelp();
                    break;
                case "layoutsave":
                {
                    if (string.IsNullOrWhiteSpace(a.Layout)) a.Layout = "배치 1";
                    _props.Children.Add(Field("배치 이름", Input(a.Layout, v => { a.Layout = v.Trim(); Dirty(); })));
                    var saved = _cfg.WindowLayouts.Find(x => x.Name == a.Layout);
                    _props.Children.Add(Note(saved == null
                        ? "버튼을 누르면 지금 열린 창들의 모니터·위치·크기를 이 이름으로 저장해요. 같은 이름이면 새로 덮어써요."
                        : $"지금 저장된 배치: 창 {saved.Windows.Count}개 ({saved.SavedAt:M/d HH:mm}). 버튼을 누르면 지금 창 자리로 새로 덮어써요."));
                    _props.Children.Add(Note("같은 이름으로 '창 배치 불러오기' 버튼을 만들면 버튼 하나로 되돌릴 수 있어요. 엣지 화면과 skondeck 창은 저장하지 않아요."));
                    break;
                }
                case "layoutrestore":
                {
                    var layoutNames = _cfg.WindowLayouts.Select(x => x.Name).ToList();
                    if (string.IsNullOrWhiteSpace(a.Layout)) a.Layout = layoutNames.FirstOrDefault() ?? "배치 1";
                    var nameBox = Input(a.Layout, v => { a.Layout = v.Trim(); Dirty(); });
                    _props.Children.Add(Field("불러올 배치 이름", nameBox));
                    if (layoutNames.Count > 0)
                    {
                        var pick = new WrapPanel();
                        foreach (var n in layoutNames) { string nn = n; pick.Children.Add(Btn(nn, Cell, (_, _) => nameBox.Text = nn)); }
                        _props.Children.Add(Field("저장된 배치(누르면 이름이 들어가요)", pick));
                    }
                    else _props.Children.Add(Note("아직 저장된 배치가 없어요. 먼저 '창 배치 저장' 버튼을 만들어 눌러 주세요."));
                    _props.Children.Add(Check("안 열린 프로그램은 열어서 배치하기", a.LaunchMissing ?? false, v => { a.LaunchMissing = v; Dirty(); }));
                    _props.Children.Add(Note("같은 프로그램 창을 찾아 저장한 자리로 옮겨요. 지금 연결되지 않은 모니터에 있던 창은 건너뛰어요. 같은 프로그램 창이 여러 개면 제목이 같은 창부터 맞춰요."));
                    break;
                }
                default: // launch
                    var exeBox = Input(a.Target ?? "", v => { a.Target = v; Dirty(); });
                    _props.Children.Add(Field("프로그램", exeBox));
                    _props.Children.Add(Btn("찾아보기", Cell, (_, _) =>
                    {
                        var f = PickFile("프로그램 (*.exe;*.lnk)|*.exe;*.lnk|모든 파일|*.*");
                        if (f == null) return;
                        exeBox.Text = f;
                        if (string.IsNullOrWhiteSpace(b.Label) || b.Label == "새 버튼") { b.Label = NiceName(f); BuildProps(); }
                        BuildGrid();
                    }));
                    _props.Children.Add(Btn("설치된 프로그램에서 고르기", Accent, (_, _) =>
                    {
                        var app = PickInstalledApp();
                        if (app == null) return;
                        a.Target = app.Exe ?? app.Shortcut;
                        a.Args = app.Exe != null ? app.Args : null;
                        if (string.IsNullOrWhiteSpace(b.Label) || b.Label == "새 버튼") b.Label = app.Name;
                        Dirty();
                        BuildProps();
                        BuildGrid();
                    }));
                    _props.Children.Add(Field("실행 옵션(없으면 비워 두기)", Input(a.Args ?? "", v => { a.Args = string.IsNullOrWhiteSpace(v) ? null : v; Dirty(); })));
                    break;
            }

            // 아이콘과 색
            _props.Children.Add(Heading("모양"));
            _props.Children.Add(Row(
                Btn("아이콘 고르기", Cell, (_, _) => PickIcon(b)),
                Btn("자동 아이콘", Cell, (_, _) => { b.Icon = null; Dirty(); BuildGrid(); })));
            var swatches = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var hex in Swatches)
            {
                string h = hex;
                bool on = (b.Color ?? "") == h;
                var sw = new Border
                {
                    Width = 46, Height = 46, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 8, 8),
                    Background = h == "" ? Cell : B(h), BorderBrush = on ? Text : Stroke, BorderThickness = new Thickness(on ? 3 : 1),
                    Cursor = Cursors.Hand, ToolTip = h == "" ? "기본색" : h,
                };
                sw.MouseLeftButtonUp += (_, _) => { b.Color = h == "" ? null : h; Dirty(); BuildProps(); BuildGrid(); };
                swatches.Children.Add(sw);
            }
            _props.Children.Add(swatches);

            _props.Children.Add(Row(
                Btn("시험 실행", Cell, (_, _) =>
                {
                    if (string.Equals(b.Action.Type, "layoutSave", StringComparison.OrdinalIgnoreCase))
                    {
                        string ln = string.IsNullOrWhiteSpace(b.Action.Layout) ? "배치 1" : b.Action.Layout.Trim();
                        var lay = WindowTools.Capture(_cfg, ln);
                        _cfg.WindowLayouts.RemoveAll(x => x.Name == ln);
                        _cfg.WindowLayouts.Add(lay);
                        _deletedLayouts.Remove(ln);
                        Dirty(); BuildProps();
                        _status.Text = $"'{ln}' 배치에 창 {lay.Windows.Count}개의 자리를 담았어요. 저장을 눌러야 남아요(편집 창은 빼고 저장해요).";
                        return;
                    }
                    if (string.Equals(b.Action.Type, "window", StringComparison.OrdinalIgnoreCase))
                    {
                        _status.Text = "창 보내기는 지금 쓰는 창을 옮기니, 저장한 뒤 다른 창을 누르고 엣지에서 눌러 보세요.";
                        return;
                    }
                    if (string.Equals(b.Action.Type, "paste", StringComparison.OrdinalIgnoreCase))
                    {
                        _status.Text = "글 붙여넣기는 편집 창에 글이 들어가 버리니, 저장한 뒤 버튼판에서 눌러 보세요.";
                        return;
                    }
                    string? err = ActionRunner.Run(b, _ => { });
                    _status.Text = err ?? (string.Equals(b.Action.Type, "multi", StringComparison.OrdinalIgnoreCase) ? "차례로 실행하고 있어요." : "실행했어요.");
                }),
                Btn("버튼 삭제", Danger, (_, _) =>
                {
                    _page.Buttons.Remove(b);
                    _sel = null; Dirty(); Refresh();
                })));
            _props.Children.Add(Btn("선택 해제", Cell, (_, _) => { _sel = null; Refresh(); }));
        }

        /// <summary>엣지를 뺀 모니터 번호 고르기. withAll이면 "지금 창이 있는 모니터", "모든 모니터"도 넣는다.</summary>
        private ComboBox MonitorCombo(int value, bool withAll, Action<int> changed)
        {
            int count = Math.Max(4, WindowTools.UserMonitors(_cfg).Count);
            var items = new List<(int V, string N)>();
            if (withAll) { items.Add((0, "지금 창이 있는 모니터")); items.Add((-1, "모든 모니터(엣지 빼고)")); }
            for (int i = 1; i <= count; i++) items.Add((i, $"{i}번 모니터"));
            var names = items.Select(x => x.N).ToArray();
            var cur = items.FirstOrDefault(x => x.V == value);
            return Combo(names, cur.N ?? names[0], v => changed(items[Array.IndexOf(names, v)].V));
        }

        private void MonitorHelp()
        {
            var mons = WindowTools.UserMonitors(_cfg);
            string list = string.Join(", ", mons.Select((m, i) => $"{i + 1}번 {m.Bounds.Width}x{m.Bounds.Height}{(m.IsPrimary ? "(주)" : "")}"));
            _props.Children.Add(Note($"모니터 번호는 엣지를 빼고 왼쪽부터 셉니다. 지금: {(list.Length == 0 ? "없음" : list)}. 없는 번호는 건너뛰어요."));
            _props.Children.Add(Btn("모니터 번호 보기", Cell, (_, _) => MonitorBadges.Show(_cfg)));
        }

        /// <summary>묶음 실행: 동작 목록 편집.</summary>
        private void BuildStepsProps(ActionConfig a)
        {
            var steps = a.Steps!;
            _props.Children.Add(Note("위에서부터 차례로 실행해요(0.6초 간격). 프로그램, 링크, 폴더·파일을 섞어 넣을 수 있어요."));
            var stepNames = Array.ConvertAll(StepNames, t => t.Name);
            for (int i = 0; i < steps.Count; i++)
            {
                var st = steps[i];
                int index = i;
                int ti = Array.FindIndex(StepNames, t => string.Equals(t.Type, st.Type, StringComparison.OrdinalIgnoreCase));
                if (ti < 0) { ti = 0; st.Type = "launch"; }
                var card = new StackPanel();
                card.Children.Add(new TextBlock { Text = $"{i + 1}번째", FontSize = 15, Foreground = Quiet, Margin = new Thickness(0, 0, 0, 4) });
                card.Children.Add(Combo(stepNames, stepNames[ti], v =>
                {
                    st.Type = StepNames[Array.IndexOf(stepNames, v)].Type;
                    Dirty(); BuildProps();
                }));
                TextBox box;
                switch (st.Type.ToLowerInvariant())
                {
                    case "openurl":
                        box = Input(st.Url ?? "https://", v => { st.Url = v; Dirty(); });
                        box.Margin = new Thickness(0, 8, 0, 0);
                        card.Children.Add(box);
                        card.Children.Add(Check("크롬으로 열기", string.Equals(st.Browser, "chrome", StringComparison.OrdinalIgnoreCase), v => { st.Browser = v ? "chrome" : null; Dirty(); }));
                        break;
                    case "openpath":
                        box = Input(st.Path ?? "", v => { st.Path = v; Dirty(); });
                        box.Margin = new Thickness(0, 8, 0, 0);
                        card.Children.Add(box);
                        card.Children.Add(Row(
                            Btn("파일 고르기", Cell, (_, _) => { var f = PickFile("모든 파일|*.*"); if (f != null) box.Text = f; }),
                            Btn("폴더 고르기", Cell, (_, _) => { var d = PickFolder(); if (d != null) box.Text = d; })));
                        break;
                    default:
                        box = Input(st.Target ?? "", v => { st.Target = v; Dirty(); });
                        box.Margin = new Thickness(0, 8, 0, 0);
                        card.Children.Add(box);
                        card.Children.Add(Row(
                            Btn("설치된 프로그램", Accent, (_, _) =>
                            {
                                var app = PickInstalledApp();
                                if (app == null) return;
                                st.Target = app.Exe ?? app.Shortcut;
                                st.Args = app.Exe != null ? app.Args : null;
                                Dirty();
                                BuildProps();
                            }),
                            Btn("찾아보기", Cell, (_, _) =>
                            {
                                var f = PickFile("프로그램 (*.exe;*.lnk)|*.exe;*.lnk|모든 파일|*.*");
                                if (f != null) box.Text = f;
                            })));
                        break;
                }
                var tools = new List<UIElement>();
                if (i > 0) tools.Add(Btn("위로", Cell, (_, _) => { (steps[index - 1], steps[index]) = (steps[index], steps[index - 1]); Dirty(); BuildProps(); }));
                tools.Add(Btn("빼기", Danger, (_, _) => { steps.RemoveAt(index); Dirty(); BuildProps(); }));
                card.Children.Add(Row(tools.ToArray()));
                _props.Children.Add(new Border
                {
                    Background = B("#22252D"), BorderBrush = Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(12, 10, 12, 4), Margin = new Thickness(0, 0, 0, 10), Child = card,
                });
            }
            _props.Children.Add(Btn("+ 동작 더하기", Cell, (_, _) => { steps.Add(new ActionConfig { Type = "openUrl", Url = "https://" }); Dirty(); BuildProps(); }));
        }

        /// <summary>교시 타이머: 요일별 시정표 편집.</summary>
        private void BuildBellProps()
        {
            var bell = _cfg.Bell;
            if (bell.Sets.Count == 0) bell.Sets.AddRange(BellSet.SchoolDefaults());
            _bellSet = Math.Clamp(_bellSet, 0, bell.Sets.Count - 1);
            var set = bell.Sets[_bellSet];

            _props.Children.Add(Heading("교시 타이머(시정표)"));
            _props.Children.Add(Check("교시 타이머 보이기(시계 아래)", bell.Enabled, v => { bell.Enabled = v; Dirty(); }));
            _props.Children.Add(Note("지금 몇 교시인지, 종까지 몇 분 남았는지 보여요. 처음 값은 알려 주신 시정표예요(월·화·금 6교시, 수 5교시, 목 7교시). 바뀌면 여기서 고쳐 주세요. 공휴일과 '더할 휴일'에는 쉬는 날로 보여요."));

            {
                var auto = bell.AutoSwitch;
                _props.Children.Add(Check("종에 맞춰 창 배치·페이지 저절로 바꾸기", auto.Enabled, v => { auto.Enabled = v; Dirty(); }));
                var layNames = new List<string> { "바꾸지 않기" };
                layNames.AddRange(_cfg.WindowLayouts.Select(x => x.Name));
                var pageItems = new List<(string Id, string Name)> { ("", "바꾸지 않기") };
                pageItems.AddRange(_profile.Pages.Select(p => (p.Id, p.Name)));
                var pageNames = pageItems.Select(x => x.Name).ToArray();
                string LayCur(string v) => layNames.Contains(v) && v.Length > 0 ? v : layNames[0];
                string PageCur(string v) => pageItems.FirstOrDefault(x => x.Id == v && v.Length > 0).Name ?? pageNames[0];
                _props.Children.Add(Field("수업이 시작되면: 창 배치", Combo(layNames.ToArray(), LayCur(auto.ClassLayout), v => { auto.ClassLayout = v == layNames[0] ? "" : v; Dirty(); })));
                _props.Children.Add(Field("수업이 시작되면: 페이지", Combo(pageNames, PageCur(auto.ClassPage), v => { auto.ClassPage = pageItems[Array.IndexOf(pageNames, v)].Id; Dirty(); })));
                _props.Children.Add(Field("쉬는 시간·점심·조회가 되면: 창 배치", Combo(layNames.ToArray(), LayCur(auto.BreakLayout), v => { auto.BreakLayout = v == layNames[0] ? "" : v; Dirty(); })));
                _props.Children.Add(Field("쉬는 시간·점심·조회가 되면: 페이지", Combo(pageNames, PageCur(auto.BreakPage), v => { auto.BreakPage = pageItems[Array.IndexOf(pageNames, v)].Id; Dirty(); })));
                _props.Children.Add(Note("아래 시정표의 '교시'가 들어간 시간이 수업이에요. 종이 바뀌는 순간에만 바꾸고, 켜 둔 동안 직접 옮긴 창은 다음 종까지 그대로 둬요. 공휴일·수업 없는 날·수업 전후에는 바꾸지 않아요. 창 배치는 먼저 '창 배치 저장' 버튼으로 '수업', '업무'처럼 저장해 두세요."));
            }

            if (bell.Sets.Count > 1)
            {
                var setNames = bell.Sets.Select((x, i) => $"{i + 1}. {x.Name}").ToArray();
                _props.Children.Add(Field("고칠 시정표", Combo(setNames, setNames[_bellSet], v => { _bellSet = Array.IndexOf(setNames, v); BuildProps(); })));
            }
            _props.Children.Add(Field("시정표 이름", Input(set.Name, v => { set.Name = v; Dirty(); })));

            var days = new WrapPanel();
            foreach (var (dow, name) in DayNames)
            {
                int d = dow;
                days.Children.Add(Check(name, set.Days.Contains(d), v =>
                {
                    set.Days.Remove(d);
                    if (v)
                    {
                        set.Days.Add(d);
                        // 같은 요일은 한 시정표에만
                        foreach (var other in bell.Sets) if (other != set) other.Days.Remove(d);
                    }
                    Dirty();
                }));
            }
            _props.Children.Add(Field("쓰는 요일", days));

            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            for (int i = 0; i < set.Periods.Count; i++)
            {
                var p = set.Periods[i];
                int index = i;
                var name = Input(p.Name, v => { p.Name = v; Dirty(); }); name.Width = 110;
                var start = TimeInput(p.Start, v => p.Start = v);
                var end = TimeInput(p.End, v => p.End = v);
                var del = Btn("✕", Cell, (_, _) => { set.Periods.RemoveAt(index); Dirty(); BuildProps(); });
                del.MinWidth = 46; del.Margin = new Thickness(8, 0, 0, 0);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                row.Children.Add(name);
                row.Children.Add(start);
                row.Children.Add(new TextBlock { Text = "~", FontSize = 18, Foreground = Quiet, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
                row.Children.Add(end);
                row.Children.Add(del);
                list.Children.Add(row);
            }
            _props.Children.Add(Field("교시(이름, 시작 ~ 끝, 24시간제)", list));
            _props.Children.Add(Row(
                Btn("+ 교시 더하기", Cell, (_, _) =>
                {
                    var last = set.Periods.Count > 0 ? set.Periods[^1] : null;
                    var s0 = last != null && Bell.TryTime(last.End, out var le) ? le.Add(TimeSpan.FromMinutes(10)) : new TimeSpan(9, 0, 0);
                    if (s0 >= new TimeSpan(23, 0, 0)) s0 = new TimeSpan(22, 0, 0);
                    set.Periods.Add(new BellPeriod($"{set.Periods.Count + 1}교시", $"{s0.Hours:00}:{s0.Minutes:00}", $"{s0.Add(TimeSpan.FromMinutes(45)).Hours:00}:{s0.Add(TimeSpan.FromMinutes(45)).Minutes:00}"));
                    Dirty(); BuildProps();
                }),
                Btn("+ 시정표 더하기", Cell, (_, _) =>
                {
                    bell.Sets.Add(new BellSet
                    {
                        Name = "새 시정표", Days = new List<int>(),
                        Periods = set.Periods.Select(x => new BellPeriod(x.Name, x.Start, x.End)).ToList(),
                    });
                    _bellSet = bell.Sets.Count - 1;
                    _status.Text = "지금 시정표를 복사해 새 시정표를 만들었어요. 쓸 요일을 골라 주세요.";
                    Dirty(); BuildProps();
                })));
            if (bell.Sets.Count > 1)
                _props.Children.Add(Btn("이 시정표 삭제", Danger, (_, _) => { bell.Sets.RemoveAt(_bellSet); _bellSet = 0; Dirty(); BuildProps(); }));
        }

        private TextBox TimeInput(string value, Action<string> set)
        {
            var box = Input(value, _ => { });
            box.Width = 90;
            box.TextChanged += (_, _) =>
            {
                bool ok = Bell.TryTime(box.Text, out var t);
                box.BorderBrush = ok ? Stroke : Danger;
                if (ok) { set($"{t.Hours:00}:{t.Minutes:00}"); Dirty(); }
                else _status.Text = "시각은 09:00처럼 적어 주세요(24시간제).";
            };
            return box;
        }

        // ───────────── 버튼판 미리보기: 누르기·끌기 ─────────────

        private void CellDown(object sender, MouseButtonEventArgs e)
        {
            _dragSource = (Border)sender;
            _dragStart = e.GetPosition(_grid);
            _dragging = false;
            _dragSource.CaptureMouse();
            e.Handled = true;
        }

        private void CellMove(object sender, MouseEventArgs e)
        {
            if (_dragSource == null || e.LeftButton != MouseButtonState.Pressed) return;
            var (c, r) = ((int, int))_dragSource.Tag;
            if (Find(c, r) == null) return; // 빈칸은 끌 수 없음
            var d = e.GetPosition(_grid) - _dragStart;
            if (!_dragging && (Math.Abs(d.X) > 12 || Math.Abs(d.Y) > 12))
            {
                _dragging = true;
                _dragSource.Opacity = 0.5;
                _status.Text = "옮길 칸에 놓아 주세요.";
            }
        }

        private void CellUp(object sender, MouseButtonEventArgs e)
        {
            var src = _dragSource;
            _dragSource = null;
            if (src == null) return;
            src.ReleaseMouseCapture();
            src.Opacity = 1;
            var (sc, sr) = ((int, int))src.Tag;
            e.Handled = true;

            if (_dragging)
            {
                _dragging = false;
                var target = CellAt(e.GetPosition(_grid));
                if (target is { } t && t != (sc, sr))
                {
                    var moving = Find(sc, sr);
                    var other = Find(t.Item1, t.Item2);
                    if (moving != null)
                    {
                        moving.Pos = new[] { t.Item1, t.Item2 };
                        if (other != null) other.Pos = new[] { sc, sr }; // 자리 바꾸기
                        _sel = moving;
                        Dirty();
                        _status.Text = other != null ? "두 버튼의 자리를 바꿨어요." : "버튼을 옮겼어요.";
                    }
                }
                else _status.Text = "";
                Refresh();
                return;
            }

            // 그냥 누름: 버튼 선택, 빈칸이면 새 버튼
            var b = Find(sc, sr);
            if (b == null)
            {
                b = new ButtonConfig { Pos = new[] { sc, sr }, Label = "새 버튼", Action = new ActionConfig { Type = "launch" } };
                _page.Buttons.Add(b);
                Dirty();
                _status.Text = "새 버튼을 만들었어요. 오른쪽에서 동작을 골라 주세요.";
            }
            _sel = b;
            Refresh();
        }

        private (int, int)? CellAt(Point p)
        {
            var hit = _grid.InputHitTest(p) as DependencyObject;
            while (hit != null && hit != _grid)
            {
                if (hit is Border bd && bd.Tag is ValueTuple<int, int> pos) return pos;
                hit = VisualTreeHelper.GetParent(hit);
            }
            return null;
        }

        private ButtonConfig? Find(int c, int r) =>
            _page.Buttons.Find(b => b.Pos.Length > 1 && b.Pos[0] == c && b.Pos[1] == r);

        // ───────────── 페이지 ─────────────

        private void AddPage()
        {
            int n = _profile.Pages.Count + 1;
            string id = "page" + n;
            while (_profile.Pages.Exists(p => p.Id == id)) id = "page" + (++n);
            var page = new PageConfig { Id = id, Name = $"페이지 {_profile.Pages.Count + 1}" };
            _profile.Pages.Add(page);
            _page = page;
            _sel = null;
            Dirty();
            Refresh();
            _status.Text = "페이지를 추가했어요. 오른쪽에서 이름을 바꿀 수 있어요.";
        }

        private void DeletePage()
        {
            if (_profile.Pages.Count <= 1) return;
            var ok = MessageBox.Show(this, $"'{_page.Name}' 페이지와 그 안의 버튼 {_page.Buttons.Count}개를 지울까요?", "skondeck", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.Yes) return;
            _profile.Pages.Remove(_page);
            _page = _profile.Pages[0];
            _sel = null;
            Dirty();
            Refresh();
        }

        // ───────────── 저장·닫기 ─────────────

        private void Dirty()
        {
            _dirty = true;
            Title = "skondeck 편집 (저장 안 함)";
        }

        private bool Save()
        {
            try
            {
                // 편집 화면을 연 동안 버튼판에서 새로 저장한 창 배치·마우스로 정한 자리는 지우지 않고 함께 남긴다
                var disk = ConfigStore.Load(out _);
                if (disk != null)
                {
                    _cfg.Display.FreeRect = disk.Display.FreeRect;
                    if (!_areaTouched) _cfg.Display.Area = disk.Display.Area;
                    if (!_lockTouched) _cfg.Display.Locked = disk.Display.Locked;
                    if (!_widgetsTouched) _cfg.Widgets = disk.Widgets;
                    // 고정한 창은 버튼판에서 바뀌므로, 편집 화면에서 푼 것만 빼고 파일 쪽을 따른다
                    _cfg.PinnedWindows = disk.PinnedWindows.Where(p => !_unpinned.Contains(p.Id)).ToList();
                }
                if (disk != null)
                    foreach (var lay in disk.WindowLayouts)
                    {
                        if (_deletedLayouts.Contains(lay.Name)) continue;
                        var mine = _cfg.WindowLayouts.Find(x => x.Name == lay.Name);
                        if (mine == null) _cfg.WindowLayouts.Add(lay);
                        else if (lay.SavedAt > mine.SavedAt) _cfg.WindowLayouts[_cfg.WindowLayouts.IndexOf(mine)] = lay;
                    }
                _save(ConfigStore.Clone(_cfg));
                _dirty = false;
                Title = "skondeck 편집";
                _status.Text = "저장했어요. 버튼판에 바로 반영돼요.";
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("저장 실패: " + ex.Message);
                _status.Text = "저장하지 못했어요: " + ex.Message;
                return false;
            }
        }

        private static DeckWindow? Deck => Application.Current.Windows.OfType<DeckWindow>().FirstOrDefault();

        /// <summary>설정을 가져온 뒤처럼, 바뀐 점을 묻지 않고 닫는다.</summary>
        public void ForceClose()
        {
            _dirty = false;
            Close();
        }

        private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_dirty) return;
            var r = MessageBox.Show(this, "저장하지 않은 변경이 있어요. 저장할까요?", "skondeck", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel || (r == MessageBoxResult.Yes && !Save())) e.Cancel = true;
        }

        // ───────────── 설치된 프로그램 고르기 ─────────────

        /// <summary>시작 메뉴·바탕 화면의 프로그램 목록을 띄워 하나를 고른다. 검색 칸에 글자를 넣으면 걸러진다.</summary>
        private InstalledApps.App? PickInstalledApp()
        {
            List<InstalledApps.App> apps;
            var old = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try { apps = InstalledApps.List(); }
            finally { Mouse.OverrideCursor = old; }

            InstalledApps.App? chosen = null;
            var dlg = new Window
            {
                Title = "설치된 프로그램에서 고르기", Owner = this, Width = 620, Height = 720,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Bg, ResizeMode = ResizeMode.CanResize,
            };
            var search = new TextBox
            {
                FontSize = 18, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10),
                Background = Cell, Foreground = Text, BorderBrush = Stroke, CaretBrush = Text,
            };
            var list = new ListBox
            {
                Background = Panel, BorderBrush = Stroke, Foreground = Text, FontSize = 18,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var hint = new TextBlock { FontSize = 15, Foreground = Quiet, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };

            void Fill()
            {
                string q = search.Text.Trim();
                list.Items.Clear();
                foreach (var app in apps)
                {
                    if (q.Length > 0 && app.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0
                        && app.Folder.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    var row = new StackPanel { Margin = new Thickness(4, 6, 4, 6), Tag = app };
                    row.Children.Add(new TextBlock { Text = app.Name, FontSize = 18, Foreground = Text, TextTrimming = TextTrimming.CharacterEllipsis });
                    if (app.Folder.Length > 0)
                        row.Children.Add(new TextBlock { Text = app.Folder, FontSize = 13, Foreground = Quiet, TextTrimming = TextTrimming.CharacterEllipsis });
                    list.Items.Add(row);
                }
                hint.Text = apps.Count == 0
                    ? "시작 메뉴에서 프로그램을 찾지 못했어요. '찾아보기'로 직접 골라 주세요."
                    : $"{list.Items.Count}개. 두 번 누르거나 골라서 '이걸로'를 누르세요. 스토어 앱처럼 목록에 없는 건 '찾아보기'로 골라 주세요.";
            }

            void Choose()
            {
                if (list.SelectedItem is StackPanel { Tag: InstalledApps.App app }) { chosen = app; dlg.Close(); }
            }

            search.TextChanged += (_, _) => Fill();
            list.MouseDoubleClick += (_, _) => Choose();
            list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Choose(); };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(Btn("이걸로", Accent, (_, _) => Choose()));
            buttons.Children.Add(Btn("닫기", Cell, (_, _) => dlg.Close()));

            var root = new DockPanel { Margin = new Thickness(18) };
            var top = new StackPanel();
            top.Children.Add(new TextBlock { Text = "검색", FontSize = 15, Foreground = Quiet, Margin = new Thickness(0, 0, 0, 4) });
            top.Children.Add(search);
            DockPanel.SetDock(top, Dock.Top);
            var bottom = new StackPanel();
            bottom.Children.Add(hint);
            bottom.Children.Add(buttons);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(list);
            dlg.Content = root;
            Fill();
            dlg.Loaded += (_, _) => search.Focus();
            dlg.ShowDialog();
            return chosen;
        }

        // ───────────── 파일 고르기 ─────────────

        private string? PickFile(string filter)
        {
            var dlg = new OpenFileDialog { Filter = filter, CheckFileExists = true };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        private string? PickFolder()
        {
            var dlg = new OpenFolderDialog();
            return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
        }

        private void PickIcon(ButtonConfig b)
        {
            var f = PickFile("그림·프로그램 (*.png;*.jpg;*.jpeg;*.ico;*.exe)|*.png;*.jpg;*.jpeg;*.ico;*.exe");
            if (f == null) return;
            try
            {
                if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    b.Icon = f; // 프로그램 아이콘은 그 파일에서 바로 꺼낸다
                }
                else
                {
                    // 그림은 설정 폴더 icons에 복사해 두고 상대 경로로 저장한다
                    string dir = Path.Combine(ConfigStore.Dir, "icons");
                    Directory.CreateDirectory(dir);
                    string name = Path.GetFileNameWithoutExtension(f);
                    string ext = Path.GetExtension(f);
                    string dest = Path.Combine(dir, name + ext);
                    for (int i = 2; File.Exists(dest) && !SameFile(dest, f); i++) dest = Path.Combine(dir, $"{name}-{i}{ext}");
                    if (!File.Exists(dest)) File.Copy(f, dest);
                    b.Icon = "icons/" + Path.GetFileName(dest);
                }
                Dirty();
                BuildGrid();
            }
            catch (Exception ex)
            {
                _status.Text = "아이콘을 넣지 못했어요: " + ex.Message;
            }
        }

        private static bool SameFile(string a, string b)
        {
            try { return new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
            catch { return false; }
        }

        private static string NiceName(string path)
        {
            try
            {
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 12) return desc.Trim();
                }
            }
            catch { }
            return Path.GetFileNameWithoutExtension(path);
        }

        // ───────────── 창 위치 ─────────────

        /// <summary>버튼판에서 열면 엣지 화면에, 메뉴에서 열면 주 모니터 작업 영역에 띄운다.</summary>
        private void PlaceOnMonitor()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var all = Monitors.All();
            MonitorInfo? m = _onEdge ? Monitors.Pick(all, _cfg.Display) : null;
            m ??= all.Find(x => x.IsPrimary) ?? (all.Count > 0 ? all[0] : null);
            if (m == null) return;
            var r = _onEdge ? m.Bounds : m.Work;
            int w = Math.Min(r.Width - 40, 2400), h = Math.Min(r.Height - 30, 1100);
            void Put() => Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, r.Left + (r.Width - w) / 2, r.Top + (r.Height - h) / 2, w, h, 0);
            Put();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(Put));
        }

        // ───────────── 작은 부품들 ─────────────

        private TextBox HotkeyBox(ActionConfig a)
        {
            var box = new TextBox
            {
                Text = a.Keys ?? "", IsReadOnly = true, FontSize = 20, Padding = new Thickness(10, 8, 10, 8),
                Background = Cell, Foreground = Text, BorderBrush = Stroke, CaretBrush = Text,
            };
            box.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
                var text = Hotkey.Format(Keyboard.Modifiers, key);
                if (text != null)
                {
                    box.Text = text;
                    a.Keys = text;
                    Dirty();
                }
                e.Handled = true;
            };
            return box;
        }

        private static TextBlock Heading(string t) => new() { Text = t, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Text, Margin = new Thickness(0, 10, 0, 10) };
        private static TextBlock Note(string t) => new() { Text = t, FontSize = 15, Foreground = Quiet, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };

        private static UIElement Field(string label, UIElement input) => new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 12),
            Children = { new TextBlock { Text = label, FontSize = 15, Foreground = Quiet, Margin = new Thickness(0, 0, 0, 4) }, input },
        };

        private static UIElement Row(params UIElement[] items)
        {
            var p = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            foreach (var i in items) p.Children.Add(i);
            return p;
        }

        private static TextBox Input(string value, Action<string> changed)
        {
            var box = new TextBox
            {
                Text = value, FontSize = 18, Padding = new Thickness(10, 8, 10, 8),
                Background = Cell, Foreground = Text, BorderBrush = Stroke, CaretBrush = Text,
            };
            box.TextChanged += (_, _) => changed(box.Text);
            return box;
        }

        private static ComboBox Combo(string[] items, string selected, Action<string> changed)
        {
            var c = new ComboBox { FontSize = 18, MinWidth = 120, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 8, 0) };
            foreach (var i in items) c.Items.Add(i);
            c.SelectedItem = Array.IndexOf(items, selected) >= 0 ? selected : (items.Length > 0 ? items[0] : null);
            c.SelectionChanged += (_, _) => { if (c.SelectedItem is string s) changed(s); };
            return c;
        }

        private static CheckBox Check(string label, bool value, Action<bool> changed)
        {
            var c = new CheckBox
            {
                Content = label, IsChecked = value, Foreground = Text, FontSize = 17, Margin = new Thickness(0, 6, 18, 6),
                VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                LayoutTransform = new ScaleTransform(1.25, 1.25),
            };
            c.Checked += (_, _) => changed(true);
            c.Unchecked += (_, _) => changed(false);
            return c;
        }

        private static Button Btn(string text, Brush bg, RoutedEventHandler click)
        {
            var b = new Button
            {
                Content = text, FontSize = 17, MinWidth = 96, MinHeight = 46, Padding = new Thickness(16, 6, 16, 6),
                Margin = new Thickness(0, 0, 10, 8), Background = bg, Foreground = Text, BorderBrush = Stroke, Cursor = Cursors.Hand,
            };
            b.Click += click;
            return b;
        }

        private static SolidColorBrush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private static Brush? TryB(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try { return B(hex.Trim()); } catch { return null; }
        }
    }
}
