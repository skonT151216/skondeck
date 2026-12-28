using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkonDeck
{
    /// <summary>
    /// 제논 엣지에 전체화면으로 뜨는 버튼판 창.
    /// 터치는 WM_POINTER로 직접 받아 처리하고(마우스 커서가 움직이지 않음),
    /// 눌러도 창이 활성화되지 않게 해서(쓰던 창의 포커스를 지킴) 동작을 실행한다.
    /// </summary>
    internal sealed class DeckWindow : Window
    {
        private static readonly CultureInfo Ko = new("ko-KR");
        private static readonly Brush Bg = Hex("#14161B");
        private static readonly Brush PanelBg = Hex("#1D2027");
        private static readonly Brush ButtonBg = Hex("#2A2E38");
        private static readonly Brush ButtonPressed = Hex("#4A6FA5");
        private static readonly Brush EmptyStroke = Hex("#262A32");
        private static readonly Brush TextMain = Hex("#F2F3F5");
        private static readonly Brush TextQuiet = Hex("#9AA0AA");
        private static readonly Brush TabOn = Hex("#3B5B8C");
        private static readonly FontFamily UiFont = new("Malgun Gothic, Segoe UI");
        private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        private IntPtr _hwnd;
        private DeckConfig? _config;
        private ProfileConfig? _profile;
        private string _pageId = "main";

        private readonly Grid _root = new();
        private readonly Grid _buttonGrid = new();
        private readonly StackPanel _tabBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 8) };
        private readonly TextBlock _clock = new();
        private readonly TextBlock _date = new();
        private readonly TextBlock _status = new();
        private readonly TextBlock _toast = new();
        private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
        private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly Dictionary<uint, Border> _pressedByPointer = new();
        private Border? _pressedByMouse;
        private FileSystemWatcher? _watcher;

        private readonly UsageCard _codexCard = new("Codex", "\uE756", Hex("#5B9BD5"));
        private readonly UsageCard _claudeCard = new("Claude", "\uE945", Hex("#E39A4A"));
        private readonly DispatcherTimer _claudeTimer = new() { Interval = TimeSpan.FromSeconds(15) };
        private readonly DispatcherTimer _codexTimer = new() { Interval = TimeSpan.FromMinutes(5) };
        private const double DesignWidth = 2560, DesignHeight = 720;
        private readonly StackPanel _leftStack = new() { Width = 480 };
        private readonly StackPanel _rightStack = new() { Width = 520 };
        private double _textScale = 1.0;
        private readonly Border _leftCal = new();
        private readonly BellView _bell = new();
        private readonly SystemCard _sysCard = new();
        private readonly SystemStats _sysStats = new();
        private readonly DispatcherTimer _sysTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly Border _rightCal = new();
        private DateTime _calMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
        private DateTime _shownDay = DateTime.Today;
        private DateTime _calSelected = DateTime.Today;
        private List<Ical.Net.Calendar> _schedCals = new();
        private bool _schedLoaded;
        private string? _schedError;
        private bool _schedBusy;
        // 화면이 꺼졌다 켜진 뒤 등, 덱이 제자리에서 벗어났는지 가끔 확인한다
        private readonly DispatcherTimer _placeTimer = new() { Interval = TimeSpan.FromSeconds(15) };
        // 고정한 창이 자리에서 벗어났는지 1초마다 확인한다
        private readonly DispatcherTimer _pinTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private Native.RECT _placedRect;
        private string _placedKey = "";
        private int _moveTries;
        private readonly DispatcherTimer _schedTimer = new() { Interval = TimeSpan.FromMinutes(15) };
        private UsageSnapshot? _claudeOAuthSnap = UsageCache.Load("claude"); // 마지막으로 받은 숫자부터 보여 준다
        private string? _claudeOAuthError;
        private bool _claudeBusy;
        private UsageSnapshot? _codexSnap = UsageCache.Load("codex");
        private string? _codexError;
        private bool _codexBusy;

        public DeckWindow()
        {
            Title = "skondeck";
            Icon = AppIcon.Window();
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0; Top = 0; Width = 1280; Height = 360;
            Background = Bg;
            FontFamily = UiFont;
            Content = BuildLayout();

            _toastTimer.Tick += (_, _) => { _toast.Text = ""; _toastHost.Visibility = Visibility.Collapsed; _toastTimer.Stop(); };
            ActionRunner.LateError = Toast;
            ActionRunner.Notify = Toast;
            ActionRunner.CurrentConfig = () => _config;
            ActionRunner.PersistConfig = SaveQuietly;
            _clockTimer.Tick += (_, _) => UpdateClock();
            _placeTimer.Tick += (_, _) => CheckPlacement();
            _placeTimer.Start();
            _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); ReloadConfig(true); };

            SourceInitialized += OnSourceInitialized;
            PreviewMouseLeftButtonDown += DragDown;
            PreviewMouseMove += DragMove;
            PreviewMouseLeftButtonUp += DragUp;
            LostMouseCapture += (_, _) => { if (_drag != DragKind.None) FinishDrag(); };
            _claudeTimer.Tick += (_, _) => { RefreshClaude(); ShowCodex(); };
            _codexTimer.Tick += async (_, _) => { await RefreshCodexAsync(); await RefreshClaudeOAuthAsync(); };
            _schedTimer.Tick += async (_, _) => await RefreshScheduleAsync();
            _sysTimer.Tick += (_, _) => { RefreshSystem(); RefreshAudioLook(); };
            ActionRunner.AudioChanged = RefreshAudioLook;
            _pinTimer.Tick += (_, _) => WindowTools.EnforcePins(_config);
            _pinTimer.Start();
            WindowTools.PinCheckNow = () => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                t.Tick += (_, _) => { t.Stop(); WindowTools.EnforcePins(_config); };
                t.Start();
            }));
            Loaded += async (_, _) =>
            {
                UpdateClock(); _clockTimer.Start();
                RefreshClaude(); _claudeTimer.Start();
                _codexTimer.Start();
                _schedTimer.Start();
                RefreshSystem(); _sysTimer.Start();
                await RefreshCodexAsync();
                await RefreshClaudeOAuthAsync();
            };
            Closed += (_, _) => { _watcher?.Dispose(); RemoveAppBar(); };

            ReloadConfig(false);
            WatchConfig();
            WatchAuthFiles();
        }

        // ───────────── 화면 구성 ─────────────

        // 위젯이 들어가는 판: 가장 바깥(_shell)에 판(Viewbox 안 _root), 잠금 풀 때 보이는 손잡이 줄, 알림을 겹쳐 놓는다
        private readonly Grid _shell = new();
        private readonly Border _gripBar = new();
        private readonly Border _toastHost = new();
        private DockPanel _center = null!;
        private DockPanel _title = null!;
        private bool _canvas;
        private const double CanvasHeight = 900;
        private readonly Dictionary<string, Border> _widgetPanels = new();
        private readonly List<FrameworkElement> _cornerMarks = new();
        private readonly List<(StackPanel Stack, double Width)> _scaledStacks = new();
        private List<WidgetPlace> _places = new();

        private sealed record WidgetTag(string Id);

        // 음소거 버튼(스피커·마이크): 꺼져 있으면 빨갛게 보인다
        private readonly List<(Border Button, Brush Normal, bool Mic)> _audioButtons = new();
        private static readonly Brush MutedBg = new SolidColorBrush(Color.FromRgb(0x9E, 0x3B, 0x3E));

        private void RefreshAudioLook()
        {
            if (_audioButtons.Count == 0) return;
            bool? spk = null, mic = null;
            foreach (var (btn, normal, isMic) in _audioButtons)
            {
                bool? muted = isMic ? (mic ??= Audio.IsMuted(true)) : (spk ??= Audio.IsMuted(false));
                var bg = muted == true ? MutedBg : normal;
                btn.Resources["normalBg"] = bg;
                if (!ReferenceEquals(btn.Background, ButtonPressed)) btn.Background = bg;
            }
        }

        // ───────────── 메모 칸 ─────────────
        private readonly StackPanel _memoRoot = new();
        private List<MemoItem> _memo = MemoStore.Load();

        private void RefreshMemo()
        {
            _memoRoot.Children.Clear();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var clean = SmallChip("완료 지우기", "memo:clean");
            var add = SmallChip("+ 적기", "memo:add");
            DockPanel.SetDock(clean, Dock.Right); DockPanel.SetDock(add, Dock.Right);
            add.Margin = new Thickness(8, 0, 0, 0); clean.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(clean);
            head.Children.Add(add);
            head.Children.Add(new TextBlock { Text = "메모", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = TextMain, VerticalAlignment = VerticalAlignment.Center });
            _memoRoot.Children.Add(head);
            if (_memo.Count == 0)
                _memoRoot.Children.Add(new TextBlock { Text = "'+ 적기'를 눌러 할 일이나 메모를 적어요. 누르면 완료 표시, ✕는 지우기예요.", FontSize = 16, Foreground = TextQuiet, TextWrapping = TextWrapping.Wrap });
            for (int i = 0; i < _memo.Count; i++)
            {
                var m = _memo[i];
                var del = new Border { Tag = $"memo:d:{i}", Padding = new Thickness(10, 2, 6, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = "\uE711", FontFamily = GlyphFont, FontSize = 16, Foreground = TextQuiet, VerticalAlignment = VerticalAlignment.Center } };
                HookMouse(del);
                DockPanel.SetDock(del, Dock.Right);
                var check = new TextBlock { Text = m.Done ? "\uE73A" : "\uE739", FontFamily = GlyphFont, FontSize = 18, Foreground = m.Done ? Hex("#6FCF97") : TextQuiet, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(check, Dock.Left);
                var text = new TextBlock { Text = m.Text, FontSize = 18, Foreground = m.Done ? TextQuiet : TextMain, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                if (m.Done) text.TextDecorations = TextDecorations.Strikethrough;
                var row = new Border
                {
                    Tag = $"memo:t:{i}", Background = ButtonBg, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 6, 8),
                    Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand,
                    Child = new DockPanel { Children = { del, check, text } },
                };
                row.Resources["normalBg"] = ButtonBg;
                HookMouse(row);
                _memoRoot.Children.Add(row);
            }
        }

        private Border SmallChip(string text, string tag)
        {
            var b = new Border
            {
                Background = ButtonBg, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 4, 12, 4), Tag = tag, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 16, Foreground = TextMain },
            };
            b.Resources["normalBg"] = ButtonBg;
            HookMouse(b);
            return b;
        }

        private void MemoAction(string tag)
        {
            if (tag == "memo:add") { OpenMemoInput(); return; }
            if (tag == "memo:clean") { _memo.RemoveAll(m => m.Done); }
            else if (tag.StartsWith("memo:t:", StringComparison.Ordinal) && int.TryParse(tag[7..], out int ti) && ti < _memo.Count) _memo[ti].Done = !_memo[ti].Done;
            else if (tag.StartsWith("memo:d:", StringComparison.Ordinal) && int.TryParse(tag[7..], out int di) && di < _memo.Count) _memo.RemoveAt(di);
            MemoStore.Save(_memo);
            RefreshMemo();
        }

        private Window? _memoInput;

        /// <summary>메모를 적는 작은 창. 덱은 포커스를 받지 않으므로 글자 입력은 따로 띄운 창에서 한다(터치 키보드도 여기서 뜬다).</summary>
        private void OpenMemoInput()
        {
            if (_memoInput != null) { _memoInput.Activate(); return; }
            var box = new TextBox { FontSize = 20, Padding = new Thickness(10, 8, 10, 8), Background = ButtonBg, Foreground = TextMain, CaretBrush = TextMain, BorderBrush = Hex("#3A3F4B") };
            var w = new Window
            {
                Title = "메모 적기", Width = 560, Height = 200, Topmost = true, WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize,
                Background = Bg, ShowInTaskbar = false, FontFamily = UiFont, WindowStartupLocation = WindowStartupLocation.Manual,
            };
            w.Left = Left + Math.Max(0, (ActualWidth - w.Width) / 2);
            w.Top = Top + Math.Max(0, (ActualHeight - w.Height) / 2);
            void Add()
            {
                string t = box.Text.Trim();
                if (t.Length > 0)
                {
                    _memo.Add(new MemoItem { Text = t.Length > 200 ? t[..200] : t });
                    MemoStore.Save(_memo);
                    RefreshMemo();
                }
                box.Text = "";
                box.Focus();
            }
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } else if (e.Key == Key.Escape) w.Close(); };
            Button B(string text, RoutedEventHandler click) { var b = new Button { Content = text, FontSize = 17, MinWidth = 100, MinHeight = 44, Margin = new Thickness(10, 0, 0, 0), Background = ButtonBg, Foreground = TextMain }; b.Click += click; return b; }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(B("적기", (_, _) => Add()));
            buttons.Children.Add(B("닫기", (_, _) => w.Close()));
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = "적고 Enter를 누르면 메모 칸에 들어가요. 여러 개를 이어서 적을 수 있어요.", FontSize = 14, Foreground = TextQuiet, Margin = new Thickness(0, 0, 0, 8) });
            root.Children.Add(box);
            root.Children.Add(buttons);
            w.Content = root;
            w.Closed += (_, _) => _memoInput = null;
            _memoInput = w;
            w.Show();
            w.Activate();
            box.Focus();
        }

        // ───────────── 종에 맞춘 자동 전환 ─────────────
        private bool _modeInit;
        private string? _lastMode;

        private void CheckAutoSwitch(DateTime now, string? holiday)
        {
            var bell = _config?.Bell;
            if (bell == null) return;
            string? mode = Bell.Mode(bell, now, holiday);
            if (!_modeInit) { _modeInit = true; _lastMode = mode; return; } // 켤 때는 바꾸지 않는다
            if (mode == _lastMode) return;
            _lastMode = mode;
            if (!bell.AutoSwitch.Enabled || mode == null) return;
            _ = SwitchModeAsync(mode == "class");
        }

        private async System.Threading.Tasks.Task SwitchModeAsync(bool classTime)
        {
            var auto = _config?.Bell.AutoSwitch;
            if (auto == null || _config == null) return;
            string page = classTime ? auto.ClassPage : auto.BreakPage;
            string layoutName = classTime ? auto.ClassLayout : auto.BreakLayout;
            string what = classTime ? "수업 시작" : "쉬는 시간";
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(page) && _profile?.Pages.Exists(p => p.Id == page) == true)
            {
                ShowPage(page);
                parts.Add($"'{_profile.Pages.Find(p => p.Id == page)!.Name}' 페이지");
            }
            if (!string.IsNullOrWhiteSpace(layoutName))
            {
                var layout = _config.WindowLayouts.Find(x => x.Name == layoutName);
                if (layout == null) parts.Add($"'{layoutName}' 배치는 저장된 게 없어요");
                else
                {
                    try { parts.Add(await WindowTools.RestoreAsync(_config, layout, false)); }
                    catch (Exception ex) { Log.Write("자동 전환 배치 실패: " + ex.GetType().Name); parts.Add("창 배치를 못 바꿨어요"); }
                }
            }
            if (parts.Count > 0) Toast($"{what}: " + string.Join(" · ", parts));
            Log.Write($"자동 전환({what}): " + string.Join(" / ", parts));
        }


        private UIElement BuildLayout()
        {
            // 화면은 높이 720 기준으로 그리고, 실제 창 크기에 맞춰 통째로 늘리거나 줄인다.
            // (Windows 배율이 125%·150%·200%여도, 창이 작아도 버튼 안 아이콘·이름이 잘리지 않게)
            _root.Margin = new Thickness(12);
            _root.Width = DesignWidth - 24;
            _root.Height = DesignHeight - 24;
            SizeChanged += (_, _) => FitRoot();

            _clock.FontSize = 76; _clock.FontWeight = FontWeights.Bold; _clock.Foreground = TextMain; _clock.HorizontalAlignment = HorizontalAlignment.Center;
            _date.FontSize = 26; _date.Foreground = TextQuiet; _date.Margin = new Thickness(0, 4, 0, 0); _date.HorizontalAlignment = HorizontalAlignment.Center;

            _center = new DockPanel { Margin = new Thickness(12, 0, 12, 0) };
            DockPanel.SetDock(_tabBar, Dock.Top);
            _center.Children.Add(_tabBar);
            _center.Children.Add(_buttonGrid);

            var titleText = new TextBlock { Text = "skondeck", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = TextMain, VerticalAlignment = VerticalAlignment.Center };
            var editButton = Chip("\uE713", "편집", "edit");
            DockPanel.SetDock(editButton, Dock.Right);
            _title = new DockPanel { Children = { editButton, titleText } };
            _status.FontSize = 15; _status.Foreground = TextQuiet; _status.TextWrapping = TextWrapping.Wrap; _status.Margin = new Thickness(0, 4, 0, 0);

            // 알림: 판 위 오른쪽 아래에 잠깐 겹쳐 보인다
            _toast.FontSize = 16; _toast.Foreground = Hex("#FFC970"); _toast.TextWrapping = TextWrapping.Wrap;
            _toastHost.Child = _toast;
            _toastHost.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x16, 0x1B));
            _toastHost.BorderBrush = Hex("#3A3F4B"); _toastHost.BorderThickness = new Thickness(1);
            _toastHost.CornerRadius = new CornerRadius(10); _toastHost.Padding = new Thickness(14, 8, 14, 8);
            _toastHost.Margin = new Thickness(16); _toastHost.MaxWidth = 520;
            _toastHost.HorizontalAlignment = HorizontalAlignment.Right; _toastHost.VerticalAlignment = VerticalAlignment.Bottom;
            _toastHost.IsHitTestVisible = false; _toastHost.Visibility = Visibility.Collapsed;

            // 잠금을 풀었을 때만 보이는 손잡이 줄: 끌면 덱 전체가 움직인다
            var lockChip = Chip("\uE72E", "잠그기", "lock");
            DockPanel.SetDock(lockChip, Dock.Right);
            var gripText = new TextBlock
            {
                Text = "여기를 끌면 덱이 옮겨져요 · 칸 안 빈 곳을 끌면 칸이, 칸 오른쪽 아래 모서리를 끌면 칸 크기가 바뀌어요 · 테두리를 끌면 덱 크기",
                FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _gripBar.Child = new DockPanel { Children = { lockChip, gripText } };
            _gripBar.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2B, 0x5C, 0x9E));
            _gripBar.Padding = new Thickness(12, 4, 6, 4);
            _gripBar.VerticalAlignment = VerticalAlignment.Top;
            _gripBar.Visibility = Visibility.Collapsed;
            if (lockChip.Child is StackPanel lp) foreach (var c in lp.Children) if (c is TextBlock t) t.FontSize = 14;
            lockChip.Padding = new Thickness(12, 3, 12, 3);

            _shell.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = new Border { Background = Bg, Child = _root } });
            _shell.Children.Add(_toastHost);
            _shell.Children.Add(_gripBar);
            Arrange(null);
            return _shell;
        }

        private Border Chip(string glyph, string text, string tag)
        {
            var b = new Border
            {
                Background = ButtonBg, CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 6, 16, 6), Tag = tag, Cursor = Cursors.Hand,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = glyph, FontFamily = GlyphFont, FontSize = 18, Foreground = TextMain, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                        new TextBlock { Text = text, FontSize = 18, Foreground = TextMain, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            b.Resources["normalBg"] = ButtonBg;
            HookMouse(b);
            return b;
        }

        /// <summary>판 크기를 창 비율에 맞춘다. 기본 배치는 높이 720, 위젯 배치는 높이 900 기준.</summary>
        private void FitRoot()
        {
            if (ActualWidth < 10 || ActualHeight < 10) return;
            double aspect = ActualWidth / ActualHeight;
            if (_canvas)
            {
                _root.Height = CanvasHeight - 24;
                _root.Width = Math.Max(300, CanvasHeight * aspect) - 24;
            }
            else
            {
                _root.Height = DesignHeight - 24;
                _root.Width = Math.Clamp(DesignHeight * aspect, 1400, 4000) - 24;
            }
        }

        private static void Detach(UIElement el)
        {
            // Viewbox 안의 자식은 화면상 부모가 내부 그릇이라, 논리상 부모(Viewbox)를 먼저 본다
            switch ((DependencyObject?)LogicalTreeHelper.GetParent(el) ?? VisualTreeHelper.GetParent(el))
            {
                case System.Windows.Controls.Panel p: p.Children.Remove(el); break;
                case Decorator dc when dc.Child == el: dc.Child = null; break;
                case ContentControl cc when cc.Content == el: cc.Content = null; break;
            }
        }

        private StackPanel Stack(double width, params UIElement[] items)
        {
            var sp = new StackPanel { Width = width / _textScale };
            foreach (var el in items) { Detach(el); sp.Children.Add(el); }
            _scaledStacks.Add((sp, width));
            return sp;
        }

        /// <summary>설정에 따라 판을 다시 짠다: 위젯 자리가 없으면 기본 가로 배치, 있으면 24칸 판.</summary>
        private void Arrange(DeckConfig? cfg)
        {
            _root.Children.Clear();
            _root.RowDefinitions.Clear();
            _root.ColumnDefinitions.Clear();
            _widgetPanels.Clear();
            _cornerMarks.Clear();
            _scaledStacks.Clear();
            _leftStack.Children.Clear();
            _rightStack.Children.Clear();
            foreach (var el in new UIElement[] { _leftStack, _rightStack, _clock, _date, _bell.Root, _leftCal, _rightCal, _center, _title, _status, _sysCard.Root, _codexCard.Root, _claudeCard.Root, _memoRoot })
                Detach(el);

            _canvas = cfg?.Widgets is { Count: > 0 };
            if (!_canvas)
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1400, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(600, GridUnitType.Star) });
                _leftCal.Margin = new Thickness(0, 24, 0, 0);
                foreach (var el in new UIElement[] { _clock, _date, _bell.Root, _leftCal }) _leftStack.Children.Add(el);
                var left = Panel(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(16), Child = _leftStack });
                left.Tag = new WidgetTag("clock");
                Grid.SetColumn(left, 0);
                _root.Children.Add(left);

                var center = new Border { Background = Brushes.Transparent, Child = _center, Tag = new WidgetTag("buttons") };
                Grid.SetColumn(center, 1);
                _root.Children.Add(center);

                _rightCal.Margin = new Thickness(0, 16, 0, 0);
                foreach (var el in new UIElement[] { _title, _status, _rightCal, _sysCard.Root, _codexCard.Root, _claudeCard.Root }) _rightStack.Children.Add(el);
                var right = Panel(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(24, 20, 24, 20), Child = _rightStack });
                right.Tag = new WidgetTag("system");
                Grid.SetColumn(right, 2);
                _root.Children.Add(right);
                FitRoot();
                return;
            }

            for (int i = 0; i < WidgetPlace.Grid; i++)
            {
                _root.RowDefinitions.Add(new RowDefinition());
                _root.ColumnDefinitions.Add(new ColumnDefinition());
            }
            _places = WidgetPlace.Normalize(cfg!.Widgets!);
            _leftCal.Margin = new Thickness(0);
            foreach (var place in _places)
            {
                UIElement? content = place.Id switch
                {
                    "clock" => Fit(Stack(480, _clock, _date, _bell.Root), 16),
                    "calendar" => cfg.Calendar.Enabled ? Fit(Stack(480, _leftCal), 16) : null,
                    "buttons" => _center,
                    "system" => Fit(Stack(520, _title, _status, _sysCard.Root), 20),
                    "codex" => cfg.Usage.Codex ? Fit(Stack(520, _codexCard.Root), 16) : null,
                    "claude" => cfg.Usage.Claude || cfg.Usage.ClaudeOAuth ? Fit(Stack(520, _claudeCard.Root), 16) : null,
                    "memo" => cfg.Memo.Enabled ? Fit(Stack(520, _memoRoot), 16) : null,
                    _ => null,
                };
                if (content == null) continue;
                var corner = new TextBlock
                {
                    Text = "\uE740", FontFamily = GlyphFont, FontSize = 22, Foreground = Hex("#4A9EFF"),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 8, 6), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
                };
                _cornerMarks.Add(corner);
                var inner = new Grid();
                inner.Children.Add(content);
                inner.Children.Add(corner);
                var panel = place.Id == "buttons"
                    ? new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(20), Child = inner }
                    : Panel(inner);
                panel.Tag = new WidgetTag(place.Id);
                panel.Margin = new Thickness(6);
                Grid.SetColumn(panel, place.X); Grid.SetColumnSpan(panel, place.W);
                Grid.SetRow(panel, place.Y); Grid.SetRowSpan(panel, place.H);
                _widgetPanels[place.Id] = panel;
                _root.Children.Add(panel);
            }
            FitRoot();
        }

        private static Viewbox Fit(UIElement child, double margin) =>
            new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(margin), Child = child };

        private static Border Panel(UIElement child) => new()
        {
            Background = PanelBg,
            CornerRadius = new CornerRadius(20),
            Child = child,
        };

        private void BuildPage()
        {
            _audioButtons.Clear();
            _buttonGrid.Children.Clear();
            _buttonGrid.RowDefinitions.Clear();
            _buttonGrid.ColumnDefinitions.Clear();
            _tabBar.Children.Clear();
            _pressedByPointer.Clear();
            _pressedByMouse = null;

            if (_profile == null) return;
            PageConfig? page = _profile.Pages.Find(p => p.Id == _pageId) ?? (_profile.Pages.Count > 0 ? _profile.Pages[0] : null);
            if (page == null) return;
            _pageId = page.Id;

            // 페이지가 둘 이상이면 위쪽에 탭을 보여 준다
            _tabBar.Visibility = _profile.Pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var p in _profile.Pages)
            {
                var tab = new Border
                {
                    Background = p.Id == _pageId ? TabOn : PanelBg,
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(26, 10, 26, 10),
                    Margin = new Thickness(0, 0, 10, 0),
                    Tag = "page:" + p.Id,
                    Child = new TextBlock { Text = p.Name, FontSize = 22, Foreground = TextMain },
                };
                HookMouse(tab);
                _tabBar.Children.Add(tab);
            }

            int cols = Math.Clamp(page.Grid.Cols, 1, 12);
            int rows = Math.Clamp(page.Grid.Rows, 1, 6);
            for (int c = 0; c < cols; c++) _buttonGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < rows; r++) _buttonGrid.RowDefinitions.Add(new RowDefinition());

            // 빈칸 표시
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var slot = new Border { BorderBrush = EmptyStroke, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(20), Margin = new Thickness(8) };
                Grid.SetColumn(slot, c); Grid.SetRow(slot, r);
                _buttonGrid.Children.Add(slot);
            }

            foreach (var b in page.Buttons)
            {
                int c = b.Pos.Length > 0 ? b.Pos[0] : 0;
                int r = b.Pos.Length > 1 ? b.Pos[1] : 0;
                if (c < 0 || c >= cols || r < 0 || r >= rows)
                {
                    Log.Write($"버튼 위치가 화면 밖이에요: {b.Label} [{c},{r}]");
                    continue;
                }
                var el = MakeButton(b);
                Grid.SetColumn(el, c); Grid.SetRow(el, r);
                if (b.Span is { Length: 2 })
                {
                    Grid.SetColumnSpan(el, Math.Clamp(b.Span[0], 1, cols - c));
                    Grid.SetRowSpan(el, Math.Clamp(b.Span[1], 1, rows - r));
                }
                _buttonGrid.Children.Add(el);
            }
        }

        private Border MakeButton(ButtonConfig b)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

            ImageSource? icon = IconLoader.Load(b);
            if (icon != null)
            {
                stack.Children.Add(new Image { Source = icon, Width = 72 * _textScale, Height = 72 * _textScale, Margin = new Thickness(0, 0, 0, 10) });
            }
            else
            {
                string glyph = !string.IsNullOrEmpty(b.Glyph) ? b.Glyph
                    : string.Equals(b.Action.Type, "openUrl", StringComparison.OrdinalIgnoreCase) ? "\uE71B"
                    : string.Equals(b.Action.Type, "openPage", StringComparison.OrdinalIgnoreCase) ? "\uE8B7"
                    : string.Equals(b.Action.Type, "paste", StringComparison.OrdinalIgnoreCase) ? "\uE77F"
                    : string.Equals(b.Action.Type, "multi", StringComparison.OrdinalIgnoreCase) ? "\uE8A9"
                    : string.Equals(b.Action.Type, "window", StringComparison.OrdinalIgnoreCase) ? "\uE740"
                    : string.Equals(b.Action.Type, "tile", StringComparison.OrdinalIgnoreCase) ? "\uF0E2"
                    : string.Equals(b.Action.Type, "layoutSave", StringComparison.OrdinalIgnoreCase) ? "\uE74E"
                    : string.Equals(b.Action.Type, "layoutRestore", StringComparison.OrdinalIgnoreCase) ? "\uE7A7"
                    : string.Equals(b.Action.Type, "pinWindow", StringComparison.OrdinalIgnoreCase) ? "\uE718"
                    : string.Equals(b.Action.Type, "audio", StringComparison.OrdinalIgnoreCase) ? (b.Action.Audio ?? "").ToLowerInvariant() switch
                    {
                        "volup" => "\uE995", "voldown" => "\uE993", "micmute" => "\uE720", _ => "\uE74F",
                    }
                    : "\uE8A7";
                stack.Children.Add(new TextBlock
                {
                    Text = glyph, FontFamily = GlyphFont, FontSize = 58 * _textScale, Foreground = TextMain,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10),
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = b.Label, FontSize = 24 * _textScale, FontWeight = FontWeights.SemiBold, Foreground = TextMain,
                HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var normal = string.IsNullOrWhiteSpace(b.Color) ? ButtonBg : (TryHex(b.Color) ?? ButtonBg);
            var border = new Border
            {
                Background = normal,
                CornerRadius = new CornerRadius(20),
                Margin = new Thickness(8),
                // 칸이 작아도(줄·칸 수가 많거나 이름이 길어도) 아이콘과 이름이 버튼 안에 다 보이게 줄인다
                Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12, 10, 12, 10), Child = stack },
                Tag = b,
                Cursor = Cursors.Hand,
            };
            border.Resources["normalBg"] = normal;
            HookMouse(border);
            if (string.Equals(b.Action.Type, "audio", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(b.Action.Audio, "mute", StringComparison.OrdinalIgnoreCase) || string.Equals(b.Action.Audio, "micMute", StringComparison.OrdinalIgnoreCase)))
                _audioButtons.Add((border, normal, string.Equals(b.Action.Audio, "micMute", StringComparison.OrdinalIgnoreCase)));
            return border;
        }

        // ───────────── 입력 처리 ─────────────

        /// <summary>마우스로 눌렀을 때(편의용). 터치는 WndProc에서 따로 처리한다.</summary>
        private void HookMouse(Border el)
        {
            el.MouseLeftButtonDown += (_, e) => { _pressedByMouse = el; SetPressed(el, true); e.Handled = true; };
            el.MouseLeftButtonUp += (_, e) =>
            {
                if (_pressedByMouse == el) { SetPressed(el, false); _pressedByMouse = null; RunTarget(el); }
                e.Handled = true;
            };
            el.MouseLeave += (_, _) => { if (_pressedByMouse == el) { SetPressed(el, false); _pressedByMouse = null; } };
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_appBarMsg != 0 && msg == _appBarMsg)
            {
                // 다른 앱바(작업 표시줄 등)가 자리를 바꾸면 다시 맞춘다
                if (wParam.ToInt64() == AppBar.ABN_POSCHANGED && DateTime.Now - _appBarSetAt > TimeSpan.FromSeconds(1)) { _appBarForce = true; RepositionLater(TimeSpan.FromMilliseconds(300)); }
                handled = true;
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case Native.WM_MOUSEACTIVATE:
                    // 눌러도 창을 활성화하지 않는다 → 쓰던 창이 계속 포커스를 가진다
                    handled = true;
                    return new IntPtr(Native.MA_NOACTIVATE);

                case Native.WM_POINTERACTIVATE:
                    handled = true;
                    return new IntPtr(Native.PA_NOACTIVATE);

                case Native.WM_POINTERDOWN:
                case Native.WM_POINTERUPDATE:
                case Native.WM_POINTERUP:
                case Native.WM_POINTERCAPTURECHANGED:
                case Native.WM_POINTERENTER:
                case Native.WM_POINTERLEAVE:
                case Native.WM_POINTERWHEEL:
                case Native.WM_POINTERHWHEEL:
                {
                    uint id = Native.PointerId(wParam);
                    if (Native.GetPointerType(id, out uint type) && type == Native.PT_MOUSE)
                        return IntPtr.Zero; // 진짜 마우스는 윈도우 기본 처리에 맡긴다

                    // 터치·펜: 직접 처리하고 기본 처리로 넘기지 않는다 → 마우스 커서로 바뀌지 않음
                    handled = true;
                    OnTouch(msg, id, Native.LowX(lParam), Native.HighY(lParam));
                    return IntPtr.Zero;
                }

                case Native.WM_DISPLAYCHANGE:
                case 0x0218: // WM_POWERBROADCAST: 절전에서 깨어남
                    // 모니터가 하나씩 차례로 켜지므로 몇 번 나눠서 다시 맞춘다
                    _appBarForce = true;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                    {
                        RepositionLater(TimeSpan.FromSeconds(1));
                        RepositionLater(TimeSpan.FromSeconds(4));
                        RepositionLater(TimeSpan.FromSeconds(10));
                    }));
                    break;

                case Native.WM_DPICHANGED:
                    // WPF가 크기를 바꾼 뒤 다시 엣지 화면에 꽉 맞춘다
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Reposition));
                    break;
            }
            return IntPtr.Zero;
        }

        private void OnTouch(int msg, uint id, int screenX, int screenY)
        {
            try
            {
                switch (msg)
                {
                    case Native.WM_POINTERDOWN:
                    {
                        var el = HitTarget(screenX, screenY);
                        if (el != null) { _pressedByPointer[id] = el; SetPressed(el, true); }
                        break;
                    }
                    case Native.WM_POINTERUPDATE:
                    {
                        if (_pressedByPointer.TryGetValue(id, out var el) && HitTarget(screenX, screenY) != el)
                        {
                            SetPressed(el, false);
                            _pressedByPointer.Remove(id); // 손가락이 버튼 밖으로 나가면 취소
                        }
                        break;
                    }
                    case Native.WM_POINTERUP:
                    {
                        if (_pressedByPointer.Remove(id, out var el))
                        {
                            SetPressed(el, false);
                            if (HitTarget(screenX, screenY) == el) RunTarget(el);
                        }
                        break;
                    }
                    case Native.WM_POINTERCAPTURECHANGED:
                    case Native.WM_POINTERLEAVE:
                    {
                        if (_pressedByPointer.Remove(id, out var el)) SetPressed(el, false);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("터치 처리 오류: " + ex);
            }
        }

        /// <summary>화면 좌표(실제 픽셀)에 있는 버튼이나 탭을 찾는다.</summary>
        private Border? HitTarget(int screenX, int screenY)
        {
            if (PresentationSource.FromVisual(_shell) == null) return null;
            Point p = _shell.PointFromScreen(new Point(screenX, screenY));
            var hit = _shell.InputHitTest(p) as DependencyObject;
            while (hit != null)
            {
                if (hit is Border b && (b.Tag is ButtonConfig || b.Tag is string)) return b;
                hit = hit is Visual || hit is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(hit)
                    : LogicalTreeHelper.GetParent(hit);
            }
            return null;
        }

        private static void SetPressed(Border el, bool pressed)
        {
            if (el.Tag is ButtonConfig)
                el.Background = pressed ? ButtonPressed : (Brush)el.Resources["normalBg"];
            else
                el.Opacity = pressed ? 0.6 : 1.0;
        }

        private void RunTarget(Border el)
        {
            if (el.Tag is string cal && cal.StartsWith("cal:", StringComparison.Ordinal))
            {
                var today = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                if (cal.StartsWith("cal:day:", StringComparison.Ordinal))
                {
                    if (DateTime.TryParse(cal.Substring(8), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
                        _calSelected = day;
                    RefreshCalendar();
                    return;
                }
                _calMonth = cal switch
                {
                    "cal:prev" => _calMonth.AddMonths(-1),
                    "cal:next" => _calMonth.AddMonths(1),
                    _ => today,
                };
                if (cal == "cal:today") _calSelected = DateTime.Today;
                RefreshCalendar();
                return;
            }
            if (el.Tag is string cc && cc == "claude:connect")
            {
                Toast(ClaudeCodeSetup.Connect());
                RefreshClaude();
                return;
            }
            if (el.Tag is string ct && ct.StartsWith("claude:", StringComparison.Ordinal) && ct != "claude:connect" || el.Tag is "codex:login")
            {
                switch ((string)el.Tag)
                {
                    case "claude:renew": ClaudeRenewNow(); break;
                    case "claude:login":
                        Toast(ClaudeCli.OpenLogin(false) ? "열린 창에서 Claude 계정으로 로그인하면 몇 초 안에 숫자가 다시 보여요." : "Claude Code 명령을 찾지 못했어요.");
                        break;
                    case "codex:login":
                        Toast(ClaudeCli.OpenLogin(true) ? "열린 창에서 ChatGPT 계정으로 로그인하면 몇 초 안에 숫자가 다시 보여요." : "Codex 명령을 찾지 못했어요.");
                        break;
                    case "claude:howto":
                        MessageBox.Show(
                            "skondeck은 이 PC의 Claude Code 로그인 정보로 사용량을 가져와요. 로그인은 몇 시간마다 바뀌는데, Claude Code 명령(claude)이 있으면 skondeck이 Claude Code에게 저절로 새로 고치게 해요(대화를 보내지 않아 사용량을 쓰지 않아요).\n\n"
                            + "Claude 데스크톱 앱만 쓰면 이 명령이 없을 수 있어요. 한 번만 이렇게 해 주세요.\n\n"
                            + "1. 시작 메뉴에서 PowerShell을 열어요.\n2. irm https://claude.ai/install.ps1 | iex 를 붙여 넣고 Enter (설치)\n3. 창을 닫고 새 PowerShell에서 claude 를 입력하고 Claude 계정(구독)으로 로그인\n\n그 뒤로는 skondeck이 알아서 이어서 보여 줘요.",
                            "skondeck · Claude 사용량", MessageBoxButton.OK, MessageBoxImage.Information);
                        break;
                }
                return;
            }
            if (el.Tag is string lk && lk == "lock") { SetLocked(true); return; }
            if (el.Tag is string mt && mt.StartsWith("memo:", StringComparison.Ordinal)) { MemoAction(mt); return; }
            if (el.Tag is string e && e == "edit")
            {
                OpenEditor(true);
                return;
            }
            if (el.Tag is string s && s.StartsWith("page:", StringComparison.Ordinal))
            {
                ShowPage(s.Substring(5));
                return;
            }
            if (el.Tag is ButtonConfig b)
            {
                string? error = ActionRunner.Run(b, ShowPage);
                if (error != null) Toast(error);
            }
        }

        private void ShowPage(string id)
        {
            if (_profile?.Pages.Exists(p => p.Id == id) != true)
            {
                Toast($"'{id}' 페이지가 설정에 없어요.");
                return;
            }
            _pageId = id;
            BuildPage();
        }

        // ───────────── 창 위치 ─────────────

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

            // Alt+Tab 목록에 나오지 않게
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            // WS_EX_NOACTIVATE(0x08000000): 마우스로 눌러도 덱이 앞 창이 되지 않아, 쓰던 창이 그대로 '지금 창'으로 남는다
            ex = (ex | Native.WS_EX_TOOLWINDOW | 0x08000000L) & ~Native.WS_EX_APPWINDOW;
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

            WindowTools.StartTracking();
            Reposition();
            // 모니터 배율이 바뀌는 이동이면 WPF가 한 번 더 크기를 조정하므로 다시 맞춘다
            RepositionLater(TimeSpan.FromMilliseconds(400));
        }

        public void Reposition()
        {
            if (_hwnd == IntPtr.Zero) return;
            var all = Monitors.All();
            var target = Monitors.Pick(all, _config?.Display);
            IntPtr z = (_config?.Display.Topmost ?? true) ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST;

            if (_drag != DragKind.None) return; // 마우스로 옮기는 중에는 건드리지 않는다
            ApplyLockLook();
            var free = _config?.Display;
            if (free != null && free.IsFree && free.FreeRect is { Length: 4 })
            {
                var fr = free.AreaOf(default);
                // 그 자리가 지금 연결된 모니터와 충분히 겹칠 때만 쓴다(모니터를 뺐으면 아래 기본 자리로)
                bool visible = all.Exists(m => Math.Min(fr.Right, m.Bounds.Right) - Math.Max(fr.Left, m.Bounds.Left) >= 150
                                            && Math.Min(fr.Bottom, m.Bounds.Bottom) - Math.Max(fr.Top, m.Bounds.Top) >= 80);
                if (visible)
                {
                    RemoveAppBar();
                    Native.SetWindowPos(_hwnd, z, fr.Left, fr.Top, fr.Width, fr.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                    _placedRect = fr;
                    _placedKey = target?.Key ?? "";
                    _status.Text = "";
                    _status.Visibility = Visibility.Collapsed;
                    Log.Write($"덱 화면: 마우스로 정한 자리 ({fr.Left},{fr.Top} {fr.Width}x{fr.Height})");
                    return;
                }
                Log.Write("마우스로 정한 자리가 지금 모니터 밖이라 기본 자리에 띄움");
            }

            if (target != null)
            {
                var disp = _config?.Display ?? new DisplayConfig();
                var r = disp.IsFree ? new DisplayConfig { Area = "bottom" }.AreaOf(target.Bounds) : disp.AreaOf(target.Bounds);
                if (disp.IsHalf) r = ReserveAppBar(r, disp.Area == "top"); // 그 자리를 비워 두게 해서 다른 창이 최대화해도 덮지 않게
                else RemoveAppBar();
                Native.SetWindowPos(_hwnd, z, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                _placedRect = r;
                _placedKey = target.Key;
                RememberMonitor(target);
                string part = _config?.Display.IsHalf == true ? (_config.Display.Area == "top" ? " 위쪽" : " 아래쪽") + $" {_config.Display.HeightPercent}%" : "";
                _status.Text = "";
                _status.Visibility = Visibility.Collapsed; // 잘 뜨면 자리를 아끼려고 감춘다(위치는 기록에 남김)
                Log.Write($"덱 화면: {target.Index}번 모니터 {target.Bounds.Width}x{target.Bounds.Height}{part} ({r.Width}x{r.Height})");
                Log.Write("엣지 화면 위치 맞춤: " + target);
            }
            else
            {
                // 엣지를 못 찾으면 주 모니터에 작은 창으로 띄워 시험할 수 있게 한다
                RemoveAppBar();
                var primary = all.Find(m => m.IsPrimary) ?? (all.Count > 0 ? all[0] : null);
                if (primary != null)
                {
                    var r = primary.Bounds;
                    int w = Math.Min(1280, r.Width), h = Math.Min(360, r.Height);
                    Native.SetWindowPos(_hwnd, z, r.Left + 40, r.Bottom - h - 80, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                }
                _status.Visibility = Visibility.Visible;
                string list = string.Join(", ", all.ConvertAll(m => $"{m.Index}번 {m.Bounds.Width}x{m.Bounds.Height}"));
                _status.Text = $"엣지 화면을 찾지 못해 작은 창으로 띄웠어요. 연결된 화면: {list}. 엣지가 연결돼 있다면 '편집'에서 엣지 화면 번호를 골라 주세요(화면 복제가 아니라 '확장'으로 연결해야 해요).";
                Log.Write("엣지 화면을 못 찾음. 모니터 목록: " + string.Join(" / ", all));
                _placedKey = "";
            }
        }

        /// <summary>예전 설정(번호만 있음)이면 지금 맞춘 모니터의 표시를 한 번 적어 둔다. 그다음부터는 순번이 바뀌어도 이 모니터를 찾는다.</summary>
        private void RememberMonitor(MonitorInfo target)
        {
            var d = _config?.Display;
            if (_config == null || d == null || !string.IsNullOrWhiteSpace(d.MonitorKey)) return;
            if (string.Equals(d.Monitor?.Trim(), "auto", StringComparison.OrdinalIgnoreCase)) return;
            d.MonitorKey = target.Key;
            try { SaveQuietly(_config); Log.Write("덱 모니터 표시 저장: " + target.Key); } catch { }
        }

        /// <summary>고른 모니터가 바뀌었거나(켜지는 순서·연결 변화) 덱 창이 밀려났으면 다시 제자리로.</summary>
        private void CheckPlacement()
        {
            if (_hwnd == IntPtr.Zero || _drag != DragKind.None) return;
            var target = Monitors.Pick(Monitors.All(), _config?.Display);
            string key = target?.Key ?? "";
            Native.GetWindowRect(_hwnd, out var now);
            bool moved = target != null && (Math.Abs(now.Left - _placedRect.Left) > 2 || Math.Abs(now.Top - _placedRect.Top) > 2
                || Math.Abs(now.Width - _placedRect.Width) > 2 || Math.Abs(now.Height - _placedRect.Height) > 2);
            if (key != _placedKey) _moveTries = 0;
            else if (moved && ++_moveTries > 3) return; // 맞춰도 계속 어긋나면 더 건드리지 않는다(깜빡임 방지)
            else if (!moved) _moveTries = 0;
            if (key != _placedKey || moved)
            {
                Log.Write($"덱 위치 다시 맞춤 (모니터 {(key != _placedKey ? "바뀜" : "같음")}, 창 {(moved ? "밀려남" : "그대로")})");
                Reposition();
            }
        }

        /// <summary>글씨 크기(%): 양쪽 칸의 내용 폭을 줄여 크게 보이게 하고, 양쪽 칸을 조금 넓히고, 버튼 글씨·아이콘을 키운다.</summary>
        private void ApplyTextScale(int percent)
        {
            _textScale = Math.Clamp(percent, 80, 160) / 100.0;
            _leftStack.Width = 480 / _textScale;
            _rightStack.Width = 520 / _textScale;
            foreach (var (st, w) in _scaledStacks) st.Width = w / _textScale;
            if (_canvas || _root.ColumnDefinitions.Count != 3) return;
            double side = Math.Min(_textScale, 1.35);
            _root.ColumnDefinitions[0].Width = new GridLength(560 * side, GridUnitType.Star);
            _root.ColumnDefinitions[2].Width = new GridLength(600 * side, GridUnitType.Star);
        }

        // ───────────── 화면 절반에 띄울 때: 앱바로 자리를 비워 두기 ─────────────

        private uint _appBarMsg;
        private bool _appBarOn;

        /// <summary>작업 표시줄처럼 화면 한쪽을 차지해서, 다른 창이 최대화할 때 이 자리를 피하게 한다.</summary>
        private Native.RECT _appBarWant, _appBarGot;
        private bool _appBarTop, _appBarForce;
        private DateTime _appBarSetAt = DateTime.MinValue;
        private static bool SameRect(Native.RECT a, Native.RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        private Native.RECT ReserveAppBar(Native.RECT want, bool top)
        {
            try
            {
                if (_appBarMsg == 0) _appBarMsg = AppBar.RegisterWindowMessage("skondeck-appbar");
                var abd = new AppBar.APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<AppBar.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = _appBarMsg };
                // 같은 자리를 다시 잡으면 윈도우가 작업 영역을 새로 계산해 최대화한 창들이 움찔하므로, 바뀔 때만 잡는다
                if (_appBarOn && !_appBarForce && _appBarTop == top && SameRect(_appBarWant, want)) return _appBarGot;
                _appBarForce = false;
                if (!_appBarOn)
                {
                    AppBar.SHAppBarMessage(AppBar.ABM_NEW, ref abd);
                    _appBarOn = true;
                }
                int h = want.Height;
                abd.uEdge = top ? AppBar.ABE_TOP : AppBar.ABE_BOTTOM;
                abd.rc = want;
                AppBar.SHAppBarMessage(AppBar.ABM_QUERYPOS, ref abd);
                // 작업 표시줄 같은 다른 앱바를 피한 자리에서 높이를 다시 맞춘다
                if (top) abd.rc.Bottom = abd.rc.Top + h; else abd.rc.Top = abd.rc.Bottom - h;
                AppBar.SHAppBarMessage(AppBar.ABM_SETPOS, ref abd);
                _appBarWant = want; _appBarTop = top; _appBarGot = abd.rc; _appBarSetAt = DateTime.Now;
                Log.Write($"화면 자리 비우기: ({abd.rc.Left},{abd.rc.Top} {abd.rc.Width}x{abd.rc.Height})");
                return abd.rc;
            }
            catch (Exception ex)
            {
                Log.Write("화면 자리 비우기 실패: " + ex.GetType().Name);
                return want;
            }
        }

        private void RemoveAppBar()
        {
            if (!_appBarOn) return;
            try
            {
                var abd = new AppBar.APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<AppBar.APPBARDATA>(), hWnd = _hwnd };
                AppBar.SHAppBarMessage(AppBar.ABM_REMOVE, ref abd);
            }
            catch { }
            _appBarOn = false;
            _appBarForce = false;
        }

        private void RepositionLater(TimeSpan delay)
        {
            var t = new DispatcherTimer { Interval = delay };
            t.Tick += (_, _) => { t.Stop(); Reposition(); };
            t.Start();
        }

        // ───────────── 마우스로 옮기기·크기 바꾸기 ─────────────
        // 잠금을 풀면: 덱 테두리(가장자리 12픽셀)를 끌어 덱 크기를, 위쪽 파란 손잡이 줄을 끌어 덱 위치를 바꾼다.
        // 덱 안의 칸(위젯)은 빈 곳을 끌어 옮기고, 오른쪽 아래 모서리를 끌어 크기를 바꾼다(24칸 판에 맞춰 붙는다).
        // 놓으면 저장한다. 잠그면 다시 움직이지 않는다.

        [Flags]
        private enum DragKind { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16, Widget = 32, WidgetSize = 64 }

        private DragKind _drag = DragKind.None;
        private Native.POINT _dragFrom;
        private Native.RECT _dragRect;
        private const int Edge = 12, MinW = 400, MinH = 160;
        // 위젯 끌기
        private WidgetPlace? _wPlace;
        private Border? _wPanel;
        private Point _wFrom;
        private int _wX0, _wY0, _wW0, _wH0;

        private bool Unlocked => _config?.Display.Locked == false;

        private (Border Panel, string Id)? WidgetAt(Native.POINT sp)
        {
            if (PresentationSource.FromVisual(_shell) == null) return null;
            var hit = _shell.InputHitTest(_shell.PointFromScreen(new Point(sp.X, sp.Y))) as DependencyObject;
            while (hit != null)
            {
                if (hit == _gripBar) return null;
                if (hit is Border b && b.Tag is WidgetTag t) return (b, t.Id);
                hit = hit is Visual || hit is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
            }
            return null;
        }

        private bool OnGrip(Native.POINT sp)
        {
            if (_gripBar.Visibility != Visibility.Visible) return false;
            var p = _gripBar.PointFromScreen(new Point(sp.X, sp.Y));
            return p.X >= 0 && p.Y >= 0 && p.X < _gripBar.ActualWidth && p.Y < _gripBar.ActualHeight;
        }

        private DragKind ZoneAt(Native.POINT p)
        {
            Native.GetWindowRect(_hwnd, out var r);
            var k = DragKind.None;
            if (p.X - r.Left < Edge) k |= DragKind.Left; else if (r.Right - p.X <= Edge) k |= DragKind.Right;
            if (p.Y - r.Top < Edge) k |= DragKind.Top; else if (r.Bottom - p.Y <= Edge) k |= DragKind.Bottom;
            if (k != DragKind.None) return k;
            if (HitTarget(p.X, p.Y) != null) return DragKind.None; // 버튼·탭·칩: 보통처럼 누르기
            if (OnGrip(p)) return DragKind.Move;
            var w = WidgetAt(p);
            if (w == null) return DragKind.Move;
            var lp = w.Value.Panel.PointFromScreen(new Point(p.X, p.Y));
            bool corner = lp.X > w.Value.Panel.ActualWidth - 48 && lp.Y > w.Value.Panel.ActualHeight - 48;
            return corner ? DragKind.WidgetSize : DragKind.Widget;
        }

        private static Cursor? CursorFor(DragKind k) => k switch
        {
            DragKind.Left or DragKind.Right => Cursors.SizeWE,
            DragKind.Top or DragKind.Bottom => Cursors.SizeNS,
            DragKind.Left | DragKind.Top or DragKind.Right | DragKind.Bottom or DragKind.WidgetSize => Cursors.SizeNWSE,
            DragKind.Right | DragKind.Top or DragKind.Left | DragKind.Bottom => Cursors.SizeNESW,
            DragKind.Move or DragKind.Widget => Cursors.SizeAll,
            _ => null,
        };

        private void DragDown(object sender, MouseButtonEventArgs e)
        {
            if (!Unlocked || _hwnd == IntPtr.Zero || _config == null) return;
            Native.GetCursorPos(out var p);
            var k = ZoneAt(p);
            if (k == DragKind.None) return;

            if (k is DragKind.Widget or DragKind.WidgetSize)
            {
                if (!_canvas)
                {
                    // 기본 가로 배치에서 칸을 처음 끌면, 같은 모양의 위젯 판으로 바꾼 뒤 끈다
                    _config.Widgets = WidgetPlace.Classic();
                    Arrange(_config);
                    ApplyTextScale(_config.Display.TextScale);
                    ApplyLockLook();
                    RefreshCalendar();
                    UpdateLayout();
                    k = ZoneAt(p);
                    if (k is not (DragKind.Widget or DragKind.WidgetSize)) return;
                }
                var w = WidgetAt(p);
                if (w == null) return;
                _wPanel = w.Value.Panel;
                _wPlace = _places.Find(x => x.Id == w.Value.Id);
                if (_wPlace == null) return;
                _wFrom = _root.PointFromScreen(new Point(p.X, p.Y));
                (_wX0, _wY0, _wW0, _wH0) = (_wPlace.X, _wPlace.Y, _wPlace.W, _wPlace.H);
                System.Windows.Controls.Panel.SetZIndex(_wPanel, 10);
            }
            else
            {
                RemoveAppBar(); // 위·아래에 붙여 둔 자리를 풀어야 자유롭게 움직인다
            }
            _drag = k;
            _dragFrom = p;
            Native.GetWindowRect(_hwnd, out _dragRect);
            CaptureMouse();
            e.Handled = true;
        }

        private void DragMove(object sender, MouseEventArgs e)
        {
            if (!Unlocked || _hwnd == IntPtr.Zero) { if (Cursor != null) { Cursor = null; ForceCursor = false; } return; }
            Native.GetCursorPos(out var p);
            if (_drag == DragKind.None)
            {
                Cursor = CursorFor(ZoneAt(p));
                ForceCursor = Cursor != null;
                return;
            }
            e.Handled = true;

            if (_drag is DragKind.Widget or DragKind.WidgetSize)
            {
                if (_wPlace == null || _wPanel == null) return;
                var now = _root.PointFromScreen(new Point(p.X, p.Y));
                double cw = _root.ActualWidth / WidgetPlace.Grid, ch = _root.ActualHeight / WidgetPlace.Grid;
                int dx = (int)Math.Round((now.X - _wFrom.X) / cw), dy = (int)Math.Round((now.Y - _wFrom.Y) / ch);
                if (_drag == DragKind.Widget)
                {
                    _wPlace.X = Math.Clamp(_wX0 + dx, 0, WidgetPlace.Grid - _wPlace.W);
                    _wPlace.Y = Math.Clamp(_wY0 + dy, 0, WidgetPlace.Grid - _wPlace.H);
                }
                else
                {
                    _wPlace.W = Math.Clamp(_wW0 + dx, 2, WidgetPlace.Grid - _wPlace.X);
                    _wPlace.H = Math.Clamp(_wH0 + dy, 2, WidgetPlace.Grid - _wPlace.Y);
                }
                Grid.SetColumn(_wPanel, _wPlace.X); Grid.SetColumnSpan(_wPanel, _wPlace.W);
                Grid.SetRow(_wPanel, _wPlace.Y); Grid.SetRowSpan(_wPanel, _wPlace.H);
                return;
            }

            int ddx = p.X - _dragFrom.X, ddy = p.Y - _dragFrom.Y;
            var r = _dragRect;
            if (_drag == DragKind.Move) { r.Left += ddx; r.Right += ddx; r.Top += ddy; r.Bottom += ddy; }
            else
            {
                if (_drag.HasFlag(DragKind.Left)) r.Left = Math.Min(r.Left + ddx, r.Right - MinW);
                if (_drag.HasFlag(DragKind.Right)) r.Right = Math.Max(r.Right + ddx, r.Left + MinW);
                if (_drag.HasFlag(DragKind.Top)) r.Top = Math.Min(r.Top + ddy, r.Bottom - MinH);
                if (_drag.HasFlag(DragKind.Bottom)) r.Bottom = Math.Max(r.Bottom + ddy, r.Top + MinH);
            }
            Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }

        private void DragUp(object sender, MouseButtonEventArgs e)
        {
            if (_drag == DragKind.None) return;
            e.Handled = true;
            ReleaseMouseCapture(); // LostMouseCapture에서 FinishDrag
            if (_drag != DragKind.None) FinishDrag();
        }

        private void FinishDrag()
        {
            var kind = _drag;
            _drag = DragKind.None;
            if (_config == null) return;
            var copy = ConfigStore.Clone(_config);
            if (kind is DragKind.Widget or DragKind.WidgetSize)
            {
                if (_wPanel != null) System.Windows.Controls.Panel.SetZIndex(_wPanel, 0);
                copy.Widgets = _places.ConvertAll(x => new WidgetPlace { Id = x.Id, X = x.X, Y = x.Y, W = x.W, H = x.H });
                SaveQuietly(copy);
                _places = WidgetPlace.Normalize(copy.Widgets);
                Log.Write($"칸 옮김: {_wPlace?.Id} ({_wPlace?.X},{_wPlace?.Y} {_wPlace?.W}x{_wPlace?.H})");
                _wPanel = null; _wPlace = null;
                Arrange(_config);
                ApplyTextScale(_config.Display.TextScale);
                ApplyLockLook();
                RefreshCalendar();
                return;
            }
            Native.GetWindowRect(_hwnd, out var r);
            copy.Display.Area = "free";
            copy.Display.FreeRect = new[] { r.Left, r.Top, r.Right, r.Bottom };
            SaveQuietly(copy);
            _placedRect = r;
            Log.Write($"덱 자리 마우스로 바꿈: ({r.Left},{r.Top} {r.Width}x{r.Height})");
        }

        /// <summary>잠금을 바꾼다(트레이 메뉴·손잡이 줄의 잠그기·편집 화면). 풀면 테두리와 손잡이 줄을 보여 준다.</summary>
        public void SetLocked(bool locked)
        {
            if (_config == null) return;
            var copy = ConfigStore.Clone(_config);
            copy.Display.Locked = locked;
            SaveQuietly(copy);
            ApplyLockLook();
            Toast(locked
                ? "덱과 칸 자리를 잠갔어요."
                : "잠금을 풀었어요. 위 파란 줄을 끌면 덱이, 칸 안 빈 곳을 끌면 칸이 옮겨져요. 다 되면 '잠그기'를 눌러 주세요.");
        }

        public bool IsLocked => _config?.Display.Locked != false;

        /// <summary>창 고정을 모두 푼다(편집 화면 "고정한 창"의 모두 풀기).</summary>
        public void UnpinAll()
        {
            if (_config == null) return;
            int n = _config.PinnedWindows.Count;
            var copy = ConfigStore.Clone(_config);
            copy.PinnedWindows.Clear();
            SaveQuietly(copy);
            WindowTools.ClearPins();
            Toast(n == 0 ? "고정한 창이 없어요." : $"고정한 창 {n}개를 모두 풀었어요.");
        }

        /// <summary>기본 가로 배치로 되돌린다.</summary>
        public void ResetWidgets()
        {
            if (_config == null) return;
            var copy = ConfigStore.Clone(_config);
            copy.Widgets = null;
            SaveQuietly(copy);
            ReloadConfig(false);
            Toast("칸 배치를 기본 가로 배치로 되돌렸어요.");
        }

        private void ApplyLockLook()
        {
            bool open = Unlocked;
            BorderBrush = open ? new SolidColorBrush(Color.FromRgb(0x4A, 0x9E, 0xFF)) : null;
            BorderThickness = new Thickness(open ? 3 : 0);
            _gripBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            foreach (var m in _cornerMarks) m.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            foreach (var pnl in _widgetPanels.Values)
            {
                pnl.BorderBrush = open ? new SolidColorBrush(Color.FromArgb(0x99, 0x4A, 0x9E, 0xFF)) : null;
                pnl.BorderThickness = new Thickness(open ? 2 : 0);
            }
            if (!open) { Cursor = null; ForceCursor = false; }
        }

        // ───────────── 설정 내보내기·가져오기 ─────────────

        /// <summary>버튼·시정표·달력 등 설정과 버튼 그림(icons 폴더)을 zip 하나로 내보낸다. 메모는 넣지 않는다.</summary>
        public void ExportSettings()
        {
            if (_config == null) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "skondeck 설정 내보내기", FileName = $"skondeck-설정-{DateTime.Now:yyyyMMdd}.zip",
                Filter = "skondeck 설정 (*.zip)|*.zip", AddExtension = true,
            };
            if (dlg.ShowDialog() != true) return;
            var copy = ConfigStore.Clone(_config);
            if (copy.Calendar.IcsUrls.Exists(u => !string.IsNullOrWhiteSpace(u)))
            {
                var ans = MessageBox.Show(
                    "구글 캘린더 비공개 주소도 같이 넣을까요?\n\n이 주소를 가진 사람은 일정을 볼 수 있어요. 내 다른 컴퓨터로만 옮길 때만 '예'를 눌러 주세요.\n'아니요'를 누르면 주소는 빼고 내보내요(가져온 쪽 컴퓨터의 주소는 그대로 남아요).",
                    "skondeck", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (ans != MessageBoxResult.Yes) copy.Calendar.IcsUrls = new();
            }
            try
            {
                if (File.Exists(dlg.FileName)) File.Delete(dlg.FileName);
                using var zip = System.IO.Compression.ZipFile.Open(dlg.FileName, System.IO.Compression.ZipArchiveMode.Create);
                using (var w = new StreamWriter(zip.CreateEntry("config.json").Open(), new System.Text.UTF8Encoding(false)))
                    w.Write(ConfigStore.Serialize(copy));
                string icons = Path.Combine(ConfigStore.Dir, "icons");
                int n = 0;
                if (Directory.Exists(icons))
                    foreach (var f in Directory.GetFiles(icons)) { System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, f, "icons/" + Path.GetFileName(f)); n++; }
                Toast($"설정을 내보냈어요: {Path.GetFileName(dlg.FileName)}" + (n > 0 ? $" (버튼 그림 {n}개 포함)" : ""));
                Log.Write("설정 내보냄 (주소 " + (copy.Calendar.IcsUrls.Count > 0 ? "포함" : "뺌") + ")");
            }
            catch (Exception ex)
            {
                Log.Write("설정 내보내기 실패: " + ex.Message);
                MessageBox.Show("설정을 내보내지 못했어요: " + ex.Message, "skondeck");
            }
        }

        /// <summary>내보낸 zip(또는 config.json)을 가져온다. 지금 설정은 backups 폴더에 남긴다.</summary>
        public void ImportSettings(bool fromEditor = false)
        {
            if (_config == null) return;
            if (_editor != null && !fromEditor) { MessageBox.Show("편집 화면을 닫은 뒤 다시 가져와 주세요.", "skondeck"); return; }
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "skondeck 설정 가져오기", Filter = "skondeck 설정 (*.zip;*.json)|*.zip;*.json", CheckFileExists = true };
            if (dlg.ShowDialog() != true) return;
            try
            {
                string? text = null;
                var iconFiles = new List<(string Name, byte[] Data)>();
                if (dlg.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) text = File.ReadAllText(dlg.FileName);
                else
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(dlg.FileName);
                    foreach (var en in zip.Entries)
                    {
                        if (en.FullName.Equals("config.json", StringComparison.OrdinalIgnoreCase))
                            using (var r = new StreamReader(en.Open())) text = r.ReadToEnd();
                        else if (en.FullName.StartsWith("icons/", StringComparison.OrdinalIgnoreCase) && en.Length > 0 && en.Length < 5_000_000)
                        {
                            string name = Path.GetFileName(en.FullName); // 폴더 밖으로 나가는 이름은 버린다
                            string ext = Path.GetExtension(name).ToLowerInvariant();
                            if (name.Length == 0 || !(ext is ".png" or ".jpg" or ".jpeg" or ".ico" or ".bmp" or ".gif")) continue;
                            using var ms = new MemoryStream();
                            using (var st = en.Open()) st.CopyTo(ms);
                            iconFiles.Add((name, ms.ToArray()));
                        }
                    }
                }
                if (text == null) { MessageBox.Show("이 파일 안에 config.json이 없어요.", "skondeck"); return; }
                var cfg = ConfigStore.Parse(text, out string? err);
                if (cfg == null) { MessageBox.Show("설정을 읽지 못했어요: " + err, "skondeck"); return; }

                var keep = MessageBox.Show(
                    "이 컴퓨터의 화면 설정(덱을 띄울 모니터·위치·크기·잠금·칸 배치)은 그대로 둘까요?\n\n예: 버튼·시정표·달력·창 배치 같은 나머지만 가져와요(모니터가 다른 컴퓨터면 이쪽을 권해요).\n아니요: 화면 설정까지 가져와요.",
                    "skondeck", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
                if (keep == MessageBoxResult.Yes)
                {
                    cfg.Display = _config.Display;
                    cfg.Widgets = _config.Widgets;
                }
                if (!cfg.Calendar.IcsUrls.Exists(u => !string.IsNullOrWhiteSpace(u))) cfg.Calendar.IcsUrls = _config.Calendar.IcsUrls;

                string icons = Path.Combine(ConfigStore.Dir, "icons");
                if (iconFiles.Count > 0) Directory.CreateDirectory(icons);
                foreach (var (name, data) in iconFiles) File.WriteAllBytes(Path.Combine(icons, name), data);

                _quietUntil = DateTime.Now.AddSeconds(3);
                ConfigStore.Save(cfg); // 저장 전 지금 설정을 backups에 남긴다
                _editor?.ForceClose(); // 편집 화면은 옛 설정을 들고 있으니 닫는다
                ReloadConfig(false);
                Toast("설정을 가져왔어요. 전 설정은 설정 폴더의 backups에 남겨 뒀어요.");
                Log.Write($"설정 가져옴: 버튼 그림 {iconFiles.Count}개");
            }
            catch (Exception ex)
            {
                Log.Write("설정 가져오기 실패: " + ex.Message);
                MessageBox.Show("설정을 가져오지 못했어요: " + ex.Message, "skondeck");
            }
        }

        // ───────────── 설정 ─────────────

        private DateTime _quietUntil = DateTime.MinValue;

        /// <summary>skondeck이 스스로 설정을 고칠 때(창 배치 저장, 모니터 기억). 파일만 저장하고 화면은 다시 만들지 않는다.
        /// 다시 만들면 "설정을 다시 불러왔어요" 알림이 저장 알림을 덮고, 화면 자리 다시 잡기 때문에 다른 창들이 움찔한다.</summary>
        private void SaveQuietly(DeckConfig cfg)
        {
            _quietUntil = DateTime.Now.AddSeconds(3);
            ConfigStore.Save(cfg);
            _config = cfg;
            _profile = cfg.Profiles.Find(p => p.Name == cfg.ActiveProfile) ?? cfg.Profiles[0];
        }

        public void ReloadConfig(bool showToast)
        {
            ExeResolver.ClearCache();
            var cfg = ConfigStore.Load(out string? error);
            if (cfg == null)
            {
                Toast((error ?? "설정을 읽지 못했어요.") + (_config != null ? " 이전 설정으로 계속 써요." : ""));
                if (_config != null) return;
                cfg = new DeckConfig { Profiles = { new ProfileConfig { Pages = { new PageConfig() } } } };
            }

            _config = cfg;
            _profile = cfg.Profiles.Find(p => p.Name == cfg.ActiveProfile) ?? cfg.Profiles[0];
            _textScale = Math.Clamp(cfg.Display.TextScale, 80, 160) / 100.0;
            Arrange(cfg);
            ApplyTextScale(cfg.Display.TextScale);
            ApplyLockLook();
            BuildPage();
            Reposition();
            _codexTimer.Interval = TimeSpan.FromMinutes(Math.Max(2, cfg.Usage.CodexRefreshMinutes));
            _schedTimer.Interval = TimeSpan.FromMinutes(Math.Max(5, cfg.Calendar.ScheduleRefreshMinutes));
            RefreshCalendar();
            _ = RefreshScheduleAsync();
            RefreshClaude();
            ShowCodex();
            UpdateBell(DateTime.Now);
            RefreshSystem();
            RefreshMemo();
            RefreshAudioLook();
            if (showToast && error == null) Toast("설정을 다시 불러왔어요.");
        }

        private void WatchConfig()
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                _watcher = new FileSystemWatcher(ConfigStore.Dir, "config.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler onChange = (_, _) => Dispatcher.BeginInvoke(new Action(() => { if (DateTime.Now < _quietUntil) return; _reloadTimer.Stop(); _reloadTimer.Start(); }));
                _watcher.Changed += onChange;
                _watcher.Created += onChange;
                _watcher.Renamed += (_, _) => Dispatcher.BeginInvoke(new Action(() => { if (DateTime.Now < _quietUntil) return; _reloadTimer.Stop(); _reloadTimer.Start(); }));
            }
            catch (Exception ex)
            {
                Log.Write("설정 파일 감시 실패: " + ex.Message);
            }
        }

        // ───────────── 편집 화면 ─────────────

        private EditorWindow? _editor;

        /// <summary>편집 화면을 연다. 버튼판의 "편집"에서 열면 엣지 위에, 메뉴에서 열면 주 모니터에 뜬다.</summary>
        public void OpenEditor(bool onEdge)
        {
            if (_editor != null) { _editor.Activate(); return; }
            if (_config == null) { Toast("설정을 읽지 못해 편집 화면을 열 수 없어요."); return; }
            _editor = new EditorWindow(_config, cfg =>
            {
                ConfigStore.Save(cfg);
                ReloadConfig(false);
            }, onEdge);
            _editor.Closed += (_, _) => _editor = null;
            _editor.Show();
            _editor.Activate();
        }

        // ───────────── 사용량 ─────────────

        /// <summary>Claude Code 상태줄이 저장한 파일을 읽어 보여 준다.</summary>
        public void RefreshClaude()
        {
            bool on = _config?.Usage.Claude ?? true;
            _claudeCard.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) return;

            // 상태줄(공식)로 받은 값과 로그인 정보(비공식)로 받은 값 중 더 새것을 보여 준다
            var line = ClaudeUsage.Read();
            var snap = line;
            if (_claudeOAuthSnap != null && (snap == null || _claudeOAuthSnap.UpdatedAt > snap.UpdatedAt)) snap = _claudeOAuthSnap;
            bool oauthOn = _config?.Usage.ClaudeOAuth ?? true;
            if (snap != null)
            {
                _claudeCard.ShowRows(snap.UpdatedAt, ("5시간 한도", snap.FiveHour), ("주간 한도", snap.Weekly));
                // 새 숫자를 못 가져왔으면 위 숫자가 마지막 값이라는 것과, 필요하면 로그인 버튼을 덧붙인다
                if (oauthOn && _claudeOAuthError != null && snap == _claudeOAuthSnap) ClaudeFooter(_claudeOAuthError, true);
                return;
            }

            if (oauthOn)
            {
                string err = _claudeOAuthError ?? "불러오는 중…";
                if (err == "불러오는 중…") { _claudeCard.ShowMessage(err); return; }
                _claudeCard.ShowMessage("");
                ClaudeFooter(err, false);
                return;
            }

            var link = ClaudeCodeSetup.State();
            switch (link)
            {
                case ClaudeCodeSetup.Link.NotConnected:
                    _claudeCard.ShowMessage("Claude Code와 아직 연결되지 않았어요. 아래 버튼을 누르면 연결돼요(설정 파일은 먼저 백업해요).",
                        ActionChip("연결하기", "claude:connect"));
                    return;
                case ClaudeCodeSetup.Link.OldPath:
                    _claudeCard.ShowMessage("예전 위치의 skondeck과 연결돼 있어서 사용량이 들어오지 않아요. 아래 버튼을 누르면 지금 skondeck으로 고쳐요.",
                        ActionChip("다시 연결하기", "claude:connect"));
                    return;
                case ClaudeCodeSetup.Link.Other:
                    _claudeCard.ShowMessage("Claude Code에 다른 상태줄이 설정돼 있어서 연결하지 않았어요. 사용법.txt의 'Claude' 부분을 봐 주세요.");
                    return;
            }
            var call = ClaudeUsage.LastCall();
            if (call == null)
                _claudeCard.ShowMessage("연결은 됐지만 Claude Code가 아직 skondeck을 부르지 않았어요. 터미널의 Claude Code에서 대화를 한 번 보내 보세요. "
                    + "Claude 데스크톱 앱 안의 Code는 이 연결을 쓰지 않아요.", ActionChip("다시 연결하기", "claude:connect"));
            else
                _claudeCard.ShowMessage($"Claude Code가 {call.Value.At.ToLocalTime():M/d HH:mm}에 skondeck을 불렀지만 사용량 정보가 없었어요. "
                    + "Claude Pro·Max 계정으로 로그인한 Claude Code에서 대화를 한 번 더 보내 보세요.");
        }

        /// <summary>Claude 칸 아래 안내 한 줄과 버튼.</summary>
        private void ClaudeFooter(string err, bool hasNumbers)
        {
            string last = hasNumbers ? " 위 숫자는 마지막으로 받은 값이에요." : "";
            bool cli = ClaudeCli.Find() != null;
            if (err == "로그인 만료")
            {
                if (cli)
                    _claudeCard.AddFooter("Claude 로그인이 끝나서 새로 고치지 못했어요." + last + " '새로 고치기'로 다시 해 보고, 안 되면 '다시 로그인'을 눌러 주세요.",
                        ActionChip("새로 고치기", "claude:renew"), ActionChip("다시 로그인", "claude:login"));
                else
                    _claudeCard.AddFooter("Claude 로그인이 끝났는데 이 PC에서 Claude Code 명령을 찾지 못해 저절로 새로 고칠 수 없어요." + last,
                        ActionChip("방법 보기", "claude:howto"));
            }
            else if (err == "Claude Code 로그인 정보 없음")
                _claudeCard.AddFooter("이 PC에 Claude Code 로그인 정보가 없어요." + last, cli ? ActionChip("로그인", "claude:login") : ActionChip("방법 보기", "claude:howto"));
            else if (err == "Claude 구독으로 로그인한 Claude Code가 아님")
                _claudeCard.AddFooter("Claude Code를 API 키가 아니라 Claude 계정(Pro·Max)으로 로그인해 주세요." + last, cli ? ActionChip("다시 로그인", "claude:login") : ActionChip("방법 보기", "claude:howto"));
            else
                _claudeCard.AddFooter("새 숫자를 가져오지 못했어요." + last);
        }

        private void CodexFooter(string err, bool hasNumbers)
        {
            string last = hasNumbers ? " 위 숫자는 마지막으로 받은 값이에요." : "";
            bool cli = ClaudeCli.FindCodex() != null;
            if (err == "로그인 만료" || err == "Codex 로그인 정보 없음" || err == "ChatGPT로 로그인한 Codex가 아님")
            {
                string why = err == "로그인 만료" ? "Codex 로그인이 끝났어요." : err == "Codex 로그인 정보 없음" ? "이 PC에 Codex 로그인 정보가 없어요." : "Codex를 ChatGPT 계정으로 로그인해 주세요.";
                if (cli) _codexCard.AddFooter(why + last + " Codex를 한 번 쓰면 저절로 이어지고, 아니면 '다시 로그인'을 눌러 주세요.", ActionChip("다시 로그인", "codex:login"));
                else _codexCard.AddFooter(why + last + " Codex를 한 번 실행하거나 터미널에서 codex login을 해 주세요.");
            }
            else _codexCard.AddFooter("새 숫자를 가져오지 못했어요." + last);
        }

        private async void ClaudeRenewNow()
        {
            Toast("Claude Code에게 로그인을 새로 고치게 하는 중이에요…");
            bool ok = await ClaudeCli.RenewAsync(true);
            Toast(ok ? "Claude 로그인을 새로 고쳤어요." : "새로 고치지 못했어요. '다시 로그인'을 눌러 로그인해 주세요.");
            await RefreshClaudeOAuthAsync();
        }

        // 로그인 파일이 바뀌면(다시 로그인했거나 Claude Code·Codex가 새로 고쳤으면) 바로 숫자를 다시 가져온다
        private readonly List<FileSystemWatcher> _authWatchers = new();
        private DispatcherTimer? _authDebounce;

        private void WatchAuthFiles()
        {
            foreach (var path in new[] { ClaudeOAuthUsage.CredentialsPath, CodexUsage.AuthPath })
            {
                try
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (dir == null || !Directory.Exists(dir)) continue;
                    var w = new FileSystemWatcher(dir, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                    FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _authDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                        _authDebounce.Stop();
                        _authDebounce.Tick -= AuthChanged;
                        _authDebounce.Tick += AuthChanged;
                        _authDebounce.Start();
                    }));
                    w.Changed += h; w.Created += h; w.Renamed += (s, e) => h(s, e);
                    w.EnableRaisingEvents = true;
                    _authWatchers.Add(w);
                }
                catch (Exception ex) { Log.Write("로그인 파일 지켜보기 실패: " + ex.GetType().Name); }
            }
        }

        private async void AuthChanged(object? sender, EventArgs e)
        {
            _authDebounce?.Stop();
            await RefreshClaudeOAuthAsync();
            await RefreshCodexAsync();
        }

        /// <summary>Claude 사용량을 Claude Code 로그인 정보로 가져온다(비공식, 사용자가 고름).</summary>
        public async System.Threading.Tasks.Task RefreshClaudeOAuthAsync()
        {
            bool on = (_config?.Usage.Claude ?? true) && (_config?.Usage.ClaudeOAuth ?? true);
            if (!on || _claudeBusy) { RefreshClaude(); return; }
            _claudeBusy = true;
            try
            {
                bool auto = _config?.Usage.ClaudeAutoRenew ?? true;
                // 로그인이 곧 끝나면, 숫자를 가져오기 전에 Claude Code에게 먼저 새로 고치게 한다
                var st = ClaudeOAuthUsage.TokenState();
                if (auto && st.Exists && st.ExpiresSoon && st.HasRefresh && ClaudeCli.DueForAuto)
                    await ClaudeCli.RenewAsync(false);
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                var (snap, err) = await ClaudeOAuthUsage.FetchAsync(cts.Token);
                if (snap == null && err == "로그인 만료" && auto && ClaudeCli.DueForAuto && await ClaudeCli.RenewAsync(false))
                {
                    using var cts2 = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                    (snap, err) = await ClaudeOAuthUsage.FetchAsync(cts2.Token);
                }
                if (snap != null) { _claudeOAuthSnap = snap; _claudeOAuthError = null; UsageCache.Save("claude", snap); }
                else _claudeOAuthError = err ?? "가져오기 실패";
            }
            finally
            {
                _claudeBusy = false;
                RefreshClaude();
            }
        }

        /// <summary>Codex 사용량을 OpenAI에서 가져온다(비공식 방식).</summary>
        public async System.Threading.Tasks.Task RefreshCodexAsync()
        {
            bool on = _config?.Usage.Codex ?? true;
            _codexCard.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on || _codexBusy) return;
            _codexBusy = true;
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                var (snap, err) = await CodexUsage.FetchAsync(cts.Token);
                if (snap != null) { _codexSnap = snap; _codexError = null; UsageCache.Save("codex", snap); }
                else _codexError = err ?? "가져오기 실패";
            }
            finally
            {
                _codexBusy = false;
                ShowCodex();
            }
        }

        private void ShowCodex()
        {
            bool on = _config?.Usage.Codex ?? true;
            _codexCard.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) return;
            if (_codexSnap == null)
            {
                if (_codexError == null) { _codexCard.ShowMessage("가져오는 중…"); return; }
                _codexCard.ShowMessage("");
                CodexFooter(_codexError, false);
                return;
            }
            if (_codexSnap.FiveHour != null)
                _codexCard.ShowRows(_codexSnap.UpdatedAt, ("5시간 한도", _codexSnap.FiveHour), ("주간 한도", _codexSnap.Weekly));
            else
                _codexCard.ShowRows(_codexSnap.UpdatedAt, ("주간 한도", _codexSnap.Weekly));
            if (_codexError != null) CodexFooter(_codexError, true);
        }

        // ───────────── 기타 ─────────────

        /// <summary>달력을 설정한 자리(왼쪽 또는 오른쪽)에 그린다.</summary>
        private void RefreshCalendar()
        {
            _leftCal.Child = null;
            _rightCal.Child = null;
            var c = _config?.Calendar;
            bool on = c?.Enabled ?? true;
            bool right = !_canvas && string.Equals(c?.Position, "right", StringComparison.OrdinalIgnoreCase);
            _leftCal.Visibility = on && !right ? Visibility.Visible : Visibility.Collapsed;
            _rightCal.Visibility = on && right ? Visibility.Visible : Visibility.Collapsed;
            _clock.FontSize = on && !right && !_canvas ? 64 : 76;
            if (!on) return;
            try
            {
                bool connected = c != null && c.IcsUrls.Exists(u => !string.IsNullOrWhiteSpace(u));
                Dictionary<DateTime, List<ScheduleItem>>? events = null;
                if (connected && _schedLoaded)
                    events = Schedule.Occurrences(_schedCals, _calMonth, _calMonth.AddMonths(1));
                var view = CalendarView.Build(_calMonth, DateTime.Today, _calSelected, c?.ExtraHolidays, events, connected, _schedError, HookMouse);
                if (right) _rightCal.Child = view; else _leftCal.Child = view;
            }
            catch (Exception ex)
            {
                Log.Write("달력 그리기 실패: " + ex.Message);
            }
        }

        /// <summary>구글 캘린더(iCal 비공개 주소)에서 일정을 다시 받는다. 연결 안 했으면 달력만 보인다.</summary>
        public async System.Threading.Tasks.Task RefreshScheduleAsync()
        {
            var urls = _config?.Calendar.IcsUrls.FindAll(u => !string.IsNullOrWhiteSpace(u)) ?? new List<string>();
            if (urls.Count == 0 || !(_config?.Calendar.Enabled ?? false))
            {
                _schedCals = new(); _schedLoaded = false; _schedError = null;
                return;
            }
            if (_schedBusy) return;
            _schedBusy = true;
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
                var (cals, err) = await Schedule.FetchAsync(urls, cts.Token);
                if (cals.Count > 0 || err == null) { _schedCals = cals; _schedLoaded = true; }
                _schedError = err;
            }
            finally
            {
                _schedBusy = false;
                RefreshCalendar();
            }
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            if (now.Date != _shownDay)
            {
                // 날짜가 바뀌면 오늘 표시를 옮기고 이번 달로 돌아온다
                _shownDay = now.Date;
                _calMonth = new DateTime(now.Year, now.Month, 1);
                _calSelected = now.Date;
                RefreshCalendar();
            }
            _clock.Text = now.ToString("tt h:mm", Ko);
            UpdateBell(now);
            _date.Text = now.ToString("M월 d일 (ddd)", Ko);
        }

        /// <summary>교시 타이머를 지금 시각에 맞춘다. 공휴일·더할 휴일에는 쉬는 날로 보인다.</summary>
        private void UpdateBell(DateTime now)
        {
            try
            {
                var bell = _config?.Bell;
                if (bell == null) { _bell.Show(null); return; }
                string? holiday = null;
                if (KoreanHolidays.ForYear(now.Year, _config?.Calendar.ExtraHolidays).TryGetValue(now.Date, out var h)) holiday = h;
                _bell.Show(Bell.State(bell, now, holiday));
                CheckAutoSwitch(now, holiday);
            }
            catch (Exception ex)
            {
                _bell.Show(null);
                Log.Write("교시 타이머 실패: " + ex.GetType().Name);
            }
        }

        private void RefreshSystem()
        {
            bool on = _config?.SystemInfo.Enabled ?? true;
            _sysCard.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) return;
            _sysStats.Sample();
            _sysCard.Show(_sysStats);
        }

        private Border ActionChip(string text, string tag)
        {
            var chip = new Border
            {
                Background = ButtonBg, CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, Tag = tag, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = TextMain },
            };
            chip.Resources["normalBg"] = ButtonBg;
            HookMouse(chip);
            return chip;
        }

        public void Toast(string message)
        {
            _toast.Text = message;
            _toastHost.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
            Log.Write("알림: " + message);
        }

        private static SolidColorBrush Hex(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private static Brush? TryHex(string hex)
        {
            try { return Hex(hex.Trim()); } catch { return null; }
        }
    }

    /// <summary>오른쪽 패널의 사용량 칸 하나(이름, 갱신 시각, 한도 막대들).</summary>
    internal sealed class UsageCard
    {
        private static readonly Brush Main = Frozen("#F2F3F5");
        private static readonly Brush Quiet = Frozen("#9AA0AA");
        private static readonly Brush Track = Frozen("#2E333D");
        private static readonly Brush Good = Frozen("#7FD18B");
        private static readonly System.Globalization.CultureInfo Ko = new("ko-KR");

        public Border Root { get; }
        private readonly TextBlock _ago = new() { FontSize = 14, Foreground = Good, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _body = new();
        private readonly Brush _color;

        public UsageCard(string name, string glyph, Brush color)
        {
            _color = color;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(_ago, Dock.Right);
            header.Children.Add(_ago);
            header.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20, Foreground = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                    new TextBlock { Text = name, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Main, VerticalAlignment = VerticalAlignment.Center },
                },
            });
            Root = new Border
            {
                Background = Frozen("#252932"),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(18, 14, 18, 14),
                Margin = new Thickness(0, 16, 0, 0),
                Child = new StackPanel { Children = { header, _body } },
            };
        }

        public void ShowMessage(string text, UIElement? extra = null)
        {
            _ago.Text = "";
            _body.Children.Clear();
            _body.Children.Add(new TextBlock { Text = text, FontSize = 16, Foreground = Quiet, TextWrapping = TextWrapping.Wrap });
            if (extra != null) _body.Children.Add(extra);
        }

        /// <summary>칸 아래에 안내 한 줄과 버튼들을 덧붙인다.</summary>
        public void AddFooter(string text, params UIElement[] chips)
        {
            _body.Children.Add(new TextBlock { Text = text, FontSize = 15, Foreground = Frozen("#E3B86B"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
            if (chips.Length == 0) return;
            var row = new WrapPanel();
            foreach (var c in chips) { if (c is FrameworkElement fe) fe.Margin = new Thickness(0, 8, 10, 0); row.Children.Add(c); }
            _body.Children.Add(row);
        }

        public void ShowRows(DateTimeOffset updated, params (string Label, UsageWindow? Window)[] rows)
        {
            _ago.Text = "● " + Ago(updated);
            _body.Children.Clear();
            foreach (var (label, w) in rows)
            {
                if (w == null) continue;
                bool reset = w.ResetsAt is { } r && r <= DateTimeOffset.UtcNow;
                double pct = reset ? 0 : w.Percent;

                var top = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
                var pctText = new TextBlock { Text = reset ? "초기화됨" : $"{pct:0}%", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Main };
                DockPanel.SetDock(pctText, Dock.Right);
                top.Children.Add(pctText);
                top.Children.Add(new TextBlock { Text = label, FontSize = 17, Foreground = Main });

                var bar = new Grid { Height = 10 };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pct, 0.001), GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - pct, 0.001), GridUnitType.Star) });
                var track = new Border { Background = Track, CornerRadius = new CornerRadius(5) };
                Grid.SetColumnSpan(track, 2);
                bar.Children.Add(track);
                if (pct > 0) bar.Children.Add(new Border { Background = _color, CornerRadius = new CornerRadius(5) });

                _body.Children.Add(top);
                _body.Children.Add(bar);
                if (!reset && w.ResetsAt is { } at)
                    _body.Children.Add(new TextBlock { Text = at.ToLocalTime().ToString("M/d tt h:mm", Ko) + " 초기화", FontSize = 13, Foreground = Quiet, Margin = new Thickness(0, 3, 0, 0) });
            }
        }

        private static string Ago(DateTimeOffset t)
        {
            var d = DateTimeOffset.UtcNow - t;
            if (d.TotalMinutes < 1) return "방금";
            if (d.TotalHours < 1) return $"{(int)d.TotalMinutes}분 전";
            if (d.TotalDays < 1) return $"{(int)d.TotalHours}시간 전";
            return $"{(int)d.TotalDays}일 전";
        }

        private static SolidColorBrush Frozen(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}
