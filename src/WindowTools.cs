using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace SkonDeck
{
    /// <summary>
    /// 창 정리: 지금 창 보내기, 바둑판 정렬, 창 배치 저장·불러오기.
    /// skondeck은 모니터별 배율 인식(PerMonitorV2)이라 모든 좌표가 실제 픽셀이다.
    /// 배율이 다른 모니터로 옮길 때는 창이 스스로 크기를 바꾸므로, 한 번 옮긴 뒤 크기를 다시 맞춘다.
    /// skondeck 자신의 창과 엣지 화면(버튼판이 뜬 모니터) 위의 창은 건드리지 않는다.
    /// </summary>
    internal static class WindowTools
    {
        /// <summary>창 정리에 쓰는 모니터들: 엣지를 빼고 왼쪽→오른쪽, 위→아래 순. 번호는 1부터.</summary>
        public static List<MonitorInfo> UserMonitors(DeckConfig? cfg)
        {
            var all = Monitors.All();
            var edge = Monitors.Pick(all, cfg?.Display);
            var list = new List<MonitorInfo>();
            foreach (var m in all)
            {
                if (edge != null && m.Device == edge.Device && cfg?.Display.IsFree != true)
                {
                    // 버튼판이 화면 절반만 쓰면, 나머지 절반은 창 정리에 쓴다
                    if (cfg?.Display.IsHalf != true) continue;
                    var deck = cfg.Display.AreaOf(m.Bounds);
                    var w = m.Work;
                    if (cfg.Display.Area == "bottom") w.Bottom = Math.Min(w.Bottom, deck.Top); else w.Top = Math.Max(w.Top, deck.Bottom);
                    list.Add(m with { Work = w });
                    continue;
                }
                list.Add(m);
            }
            return list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
        }

        /// <summary>버튼판이 차지하는 자리. 그 안의 창은 건드리지 않는다.</summary>
        private static Native.RECT? DeckArea(DeckConfig? cfg)
        {
            var disp = cfg?.Display ?? new DisplayConfig();
            if (disp.IsFree && disp.FreeRect is { Length: 4 }) return disp.AreaOf(default);
            var edge = Monitors.Pick(Monitors.All(), cfg?.Display);
            if (edge == null) return null;
            return disp.AreaOf(edge.Bounds);
        }

        private static bool InRect(Native.RECT r, Native.RECT a)
        {
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            return cx >= a.Left && cx < a.Right && cy >= a.Top && cy < a.Bottom;
        }

        // ───────────── 창 고르기 ─────────────

        internal sealed record Win(IntPtr Handle, string Exe, string Class, string Title, Native.RECT Rect, bool Max, bool Min);

        private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
        };

        /// <summary>사람이 쓰는 보통 창들(위에 보이는 것부터). 최소화한 창도 넣는다.</summary>
        public static List<Win> List(DeckConfig? cfg)
        {
            var list = new List<Win>();
            uint me = (uint)Environment.ProcessId;
            var deck = DeckArea(cfg);
            EnumWindows((h, _) =>
            {
                try
                {
                    var w = Describe(h, me);
                    if (w != null && (deck == null || w.Min || !InRect(w.Rect, deck.Value))) list.Add(w);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static Win? Describe(IntPtr h, uint me)
        {
            if (!IsWindowVisible(h)) return null;
            if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return null;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return null;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return null;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == me) return null;
            string cls = ClassOf(h);
            if (ShellClasses.Contains(cls)) return null;
            string title = TitleOf(h);
            if (title.Length == 0) return null;
            GetWindowRect(h, out var r);
            return new Win(h, ExeOf(pid), cls, title, r, IsZoomed(h), IsIconic(h));
        }

        private static bool OnMonitor(Native.RECT r, MonitorInfo m)
        {
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            return cx >= m.Bounds.Left && cx < m.Bounds.Right && cy >= m.Bounds.Top && cy < m.Bounds.Bottom;
        }

        private static MonitorInfo? MonitorOf(Native.RECT r, List<MonitorInfo> mons)
        {
            var hit = mons.Find(m => OnMonitor(r, m));
            if (hit != null) return hit;
            // 창 가운데가 모니터 밖이면 가장 많이 겹치는 모니터
            MonitorInfo? best = null; long bestArea = 0;
            foreach (var m in mons)
            {
                long w = Math.Max(0, Math.Min(r.Right, m.Bounds.Right) - Math.Max(r.Left, m.Bounds.Left));
                long hgt = Math.Max(0, Math.Min(r.Bottom, m.Bounds.Bottom) - Math.Max(r.Top, m.Bounds.Top));
                if (w * hgt > bestArea) { bestArea = w * hgt; best = m; }
            }
            return best;
        }

        // 마지막으로 쓴 다른 프로그램 창. 편집 화면 같은 skondeck 창이 앞에 있거나, 마우스로 눌러 덱이 앞으로 와도
        // 사용자가 쓰던 창을 옮길 수 있게 윈도우의 "앞 창 바뀜" 알림으로 기억해 둔다.
        private static IntPtr _lastOther;
        private static WinEventProc? _hookProc;
        private static IntPtr _hook;

        public static void StartTracking()
        {
            if (_hook != IntPtr.Zero) return;
            _hookProc = (_, _, hwnd, idObject, _, _, _) =>
            {
                if (idObject != 0 || hwnd == IntPtr.Zero) return;
                try
                {
                    var root = GetAncestor(hwnd, GA_ROOTOWNER);
                    if (root != IntPtr.Zero) hwnd = root;
                    if (Describe(hwnd, (uint)Environment.ProcessId) != null) _lastOther = hwnd;
                }
                catch { }
            };
            _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            var now = GetForegroundWindow();
            if (now != IntPtr.Zero && Describe(now, (uint)Environment.ProcessId) != null) _lastOther = now;
            Log.Write(_hook == IntPtr.Zero ? "앞 창 추적 시작 실패" : "앞 창 추적 시작");
        }

        /// <summary>지금 쓰고 있는 창. skondeck은 포커스를 가져가지 않으므로 엣지를 눌러도 쓰던 창이 그대로다.
        /// 앞 창이 skondeck 자신(편집 화면 등)이면 마지막으로 쓴 다른 창을 쓴다.</summary>
        private static Win? Foreground(DeckConfig? cfg)
        {
            uint me = (uint)Environment.ProcessId;
            var h = GetForegroundWindow();
            if (h != IntPtr.Zero)
            {
                var root = GetAncestor(h, GA_ROOTOWNER);
                if (root != IntPtr.Zero) h = root;
            }
            var w = h == IntPtr.Zero ? null : Describe(h, me);
            if (w == null && _lastOther != IntPtr.Zero && IsWindow(_lastOther)) w = Describe(_lastOther, me);
            if (w == null) { Log.Write($"창 정리: 앞 창을 못 찾음 (앞 창 {ClassOf(h)})"); return null; }
            var deck = DeckArea(cfg);
            if (deck != null && !w.Min && InRect(w.Rect, deck.Value)) { Log.Write("창 정리: 앞 창이 덱 자리에 있어 건너뜀"); return null; }
            return w;
        }

        // ───────────── 지금 창 보내기 ─────────────

        public static string? MoveForeground(DeckConfig? cfg, string op, int? monitor)
        {
            var w = Foreground(cfg);
            if (w == null) return "옮길 창이 없어요. 옮길 창을 한 번 누른 뒤 버튼을 눌러 주세요.";
            if (IsPinned(w.Handle)) return $"'{Short(w.Title)}' 창은 고정돼 있어요. 고정 버튼을 다시 눌러 푼 뒤 옮겨 주세요.";
            var mons = UserMonitors(cfg);
            Log.Write($"창 보내기({op}, {monitor}): {w.Class} / 모니터 " + string.Join(" / ", mons.Select((m, i) => $"{i + 1}번 {m.Device} 작업영역({m.Work.Left},{m.Work.Top} {m.Work.Width}x{m.Work.Height})")));
            if (mons.Count == 0) return "창을 놓을 모니터가 없어요.";
            var cur = MonitorOf(w.Rect, mons) ?? mons[0];

            switch (op.ToLowerInvariant())
            {
                case "tomonitor":
                case "nextmonitor":
                {
                    MonitorInfo? target;
                    if (op.Equals("nextMonitor", StringComparison.OrdinalIgnoreCase))
                        target = mons[(mons.IndexOf(cur) + 1) % mons.Count];
                    else
                    {
                        int n = monitor ?? 1;
                        if (n < 1 || n > mons.Count) return $"{n}번 모니터가 지금 연결되어 있지 않아요(지금 {mons.Count}개).";
                        target = mons[n - 1];
                    }
                    int tn = mons.IndexOf(target) + 1;
                    if (target.Device == cur.Device && !w.Min) return $"'{Short(w.Title)}' 창은 이미 {tn}번 모니터에 있어요.";
                    bool wasMax = w.Max;
                    Restore(w.Handle);
                    GetWindowRect(w.Handle, out var r);
                    var dest = Scale(r, cur.Work, target.Work);
                    if (!Place(w.Handle, dest)) return Denied(w);
                    if (wasMax) ShowWindow(w.Handle, SW_MAXIMIZE);
                    return Done($"'{Short(w.Title)}' 창을 {tn}번 모니터로 옮겼어요.");
                }
                case "left":
                case "right":
                {
                    Restore(w.Handle);
                    var wk = cur.Work;
                    int half = wk.Width / 2;
                    var dest = op.Equals("left", StringComparison.OrdinalIgnoreCase)
                        ? R(wk.Left, wk.Top, wk.Left + half, wk.Bottom)
                        : R(wk.Left + half, wk.Top, wk.Right, wk.Bottom);
                    return PlaceSnug(w.Handle, dest) ? Done($"'{Short(w.Title)}' 창을 {(op.Equals("left", StringComparison.OrdinalIgnoreCase) ? "왼쪽" : "오른쪽")} 절반에 놓았어요.") : Denied(w);
                }
                case "maximize":
                    if (w.Max) { ShowWindow(w.Handle, SW_RESTORE); return null; } // 다시 누르면 원래 크기로
                    ShowWindow(w.Handle, SW_MAXIMIZE);
                    return null;
                default:
                    return $"창 동작 '{op}'는 지원하지 않아요.";
            }
        }

        // ───────────── 바둑판 정렬 ─────────────

        /// <summary>monitor: 0 = 지금 창이 있는 모니터, -1 = 모든 모니터, 1~ = 그 번호 모니터.</summary>
        public static string Tile(DeckConfig? cfg, int monitor)
        {
            var mons = UserMonitors(cfg);
            if (mons.Count == 0) return "창을 놓을 모니터가 없어요.";
            var targets = new List<MonitorInfo>();
            if (monitor == -1) targets.AddRange(mons);
            else if (monitor == 0)
            {
                var fg = Foreground(cfg);
                var m = fg != null ? MonitorOf(fg.Rect, mons) : null;
                targets.Add(m ?? mons.Find(x => x.IsPrimary) ?? mons[0]);
            }
            else
            {
                if (monitor > mons.Count) return $"{monitor}번 모니터가 지금 연결되어 있지 않아요(지금 {mons.Count}개).";
                targets.Add(mons[monitor - 1]);
            }

            var all = List(cfg).Where(w => !w.Min).ToList();
            int pinnedSkip = all.Count(w => IsPinned(w.Handle) && targets.Exists(t => MonitorOf(w.Rect, mons)?.Device == t.Device));
            var wins = all.Where(w => !IsPinned(w.Handle)).ToList(); // 고정한 창은 정렬에서 뺀다
            Log.Write($"바둑판 정렬({monitor}): 대상 모니터 {string.Join(",", targets.Select(t => t.Device))}, 열린 창 {wins.Count}개");
            int moved = 0, denied = 0;
            foreach (var m in targets)
            {
                var mine = wins.Where(w => MonitorOf(w.Rect, mons)?.Device == m.Device).ToList();
                if (mine.Count == 0) continue;
                foreach (var (w, cell) in mine.Zip(Cells(m.Work, mine.Count)))
                {
                    Restore(w.Handle);
                    if (PlaceSnug(w.Handle, cell)) moved++; else denied++;
                }
            }
            string msg = moved == 0 ? "정렬할 창이 없어요." : $"창 {moved}개를 바둑판으로 정렬했어요.";
            if (denied > 0) msg += $" {denied}개는 관리자 권한 창이라 옮기지 못했어요.";
            if (pinnedSkip > 0) msg += $" 고정한 창 {pinnedSkip}개는 그대로 뒀어요.";
            return msg;
        }

        /// <summary>n개 창을 넣을 칸. 넓은 모니터는 가로로 더 나누고, 마지막 줄이 덜 차면 그 줄 창을 넓힌다.</summary>
        internal static List<Native.RECT> Cells(Native.RECT work, int n)
        {
            var cells = new List<Native.RECT>();
            if (n <= 0) return cells;
            // 가로 모니터: 2→2x1, 3→3x1, 4→2x2, 5~6→3x2, 7~8→4x2, 9→3x3 … 세로 모니터는 가로세로를 바꾼다
            int a = n switch { 1 => 1, 2 => 2, 3 => 3, 4 => 2, <= 6 => 3, <= 8 => 4, _ => (int)Math.Ceiling(Math.Sqrt(n)) };
            int b = (int)Math.Ceiling(n / (double)a);
            bool portrait = work.Height > work.Width;
            int cols = portrait ? b : a;
            int rows = portrait ? a : b;
            if (portrait)
            {
                // 세로 모니터는 열 단위로 채운다
                int i2 = 0;
                for (int c = 0; c < cols; c++)
                {
                    int inCol = Math.Min(rows, n - i2);
                    int left = work.Left + work.Width * c / cols, right = work.Left + work.Width * (c + 1) / cols;
                    for (int r = 0; r < inCol; r++)
                    {
                        int top = work.Top + work.Height * r / inCol, bottom = work.Top + work.Height * (r + 1) / inCol;
                        cells.Add(R(left, top, right, bottom));
                        i2++;
                    }
                }
                return cells;
            }
            int idx = 0;
            for (int r = 0; r < rows; r++)
            {
                int inRow = Math.Min(cols, n - idx);
                int top = work.Top + work.Height * r / rows, bottom = work.Top + work.Height * (r + 1) / rows;
                for (int c = 0; c < inRow; c++)
                {
                    int left = work.Left + work.Width * c / inRow, right = work.Left + work.Width * (c + 1) / inRow;
                    cells.Add(R(left, top, right, bottom));
                    idx++;
                }
            }
            return cells;
        }

        // ───────────── 창 배치 저장·불러오기 ─────────────

        public static WindowLayout Capture(DeckConfig? cfg, string name)
        {
            var mons = Monitors.All();
            var layout = new WindowLayout { Name = name, SavedAt = DateTime.Now };
            foreach (var w in List(cfg))
            {
                Native.RECT r = w.Rect;
                if (w.Min || w.Max)
                {
                    // 최소화·최대화한 창은 '원래 크기' 자리를 저장한다
                    var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                    if (GetWindowPlacement(w.Handle, ref wp)) r = WorkspaceToScreen(wp.rcNormalPosition, w.Handle, mons);
                }
                var m = MonitorOf(r, mons);
                if (m == null) continue;
                layout.Windows.Add(new SavedWindow
                {
                    Exe = w.Exe, Class = w.Class, Title = w.Title, Monitor = m.Device,
                    MonitorBounds = new[] { m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom },
                    Rect = new[] { r.Left, r.Top, r.Right, r.Bottom },
                    State = w.Max ? "max" : w.Min ? "min" : "normal",
                });
            }
            layout.Windows.Reverse(); // 아래 창부터 놓아야 위아래 순서가 저장할 때와 같아진다
            return layout;
        }

        /// <summary>저장한 배치로 되돌린다. 없는 모니터에 있던 창은 건너뛴다. 결과 문장을 돌려준다.</summary>
        public static async Task<string> RestoreAsync(DeckConfig? cfg, WindowLayout layout, bool launchMissing)
        {
            var mons = Monitors.All();
            var edge = cfg?.Display.IsHalf == true || cfg?.Display.IsFree == true ? null : Monitors.Pick(mons, cfg?.Display);
            var open = List(cfg);
            Log.Write($"배치 불러오기 '{layout.Name}': 저장 {layout.Windows.Count}개, 지금 열린 창 {open.Count}개");
            var used = new HashSet<IntPtr>();
            int placed = 0, skippedMonitor = 0, missing = 0, denied = 0, launched = 0, pinnedSkip = 0;
            var toLaunch = new List<SavedWindow>();

            foreach (var sw in layout.Windows)
            {
                var target = FindMonitor(sw, mons);
                if (target == null || (edge != null && target.Device == edge.Device)) { skippedMonitor++; continue; }
                var w = Match(sw, open, used);
                if (w == null) { if (launchMissing) toLaunch.Add(sw); else missing++; continue; }
                used.Add(w.Handle);
                if (IsPinned(w.Handle)) { pinnedSkip++; continue; } // 고정한 창은 고정한 자리가 먼저
                if (Apply(w.Handle, sw, target)) placed++; else denied++;
            }

            // 안 열린 프로그램: 프로그램마다 한 번 열고 새 창이 뜨면 자리를 잡는다
            foreach (var group in toLaunch.GroupBy(x => x.Exe, StringComparer.OrdinalIgnoreCase))
            {
                var first = group.First();
                if (!CanLaunch(first.Exe)) { missing += group.Count(); continue; }
                var before = new HashSet<IntPtr>(List(cfg).Select(x => x.Handle));
                try
                {
                    Process.Start(new ProcessStartInfo(first.Exe) { UseShellExecute = true });
                    launched++;
                }
                catch (Exception ex)
                {
                    Log.Write($"배치용 실행 실패: {Path.GetFileName(first.Exe)}: {ex.GetType().Name}");
                    missing += group.Count();
                    continue;
                }
                Win? fresh = null;
                for (int i = 0; i < 40 && fresh == null; i++) // 최대 12초 기다림
                {
                    await Task.Delay(300);
                    fresh = List(cfg).FirstOrDefault(x => !before.Contains(x.Handle)
                        && string.Equals(x.Exe, first.Exe, StringComparison.OrdinalIgnoreCase));
                }
                if (fresh == null) { missing += group.Count(); continue; }
                await Task.Delay(400); // 창이 처음 크기를 잡을 시간
                var target = FindMonitor(first, mons)!;
                if (Apply(fresh.Handle, first, target)) placed++; else denied++;
                missing += group.Count() - 1;
            }

            var parts = new List<string> { $"'{layout.Name}' 배치로 창 {placed}개를 옮겼어요." };
            if (launched > 0) parts.Add($"프로그램 {launched}개를 열었어요.");
            if (skippedMonitor > 0) parts.Add($"지금 없는 모니터에 있던 창 {skippedMonitor}개는 건너뛰었어요.");
            if (missing > 0) parts.Add($"열려 있지 않은 창 {missing}개는 건너뛰었어요.");
            if (denied > 0) parts.Add($"{denied}개는 관리자 권한 창이라 옮기지 못했어요.");
            if (pinnedSkip > 0) parts.Add($"고정한 창 {pinnedSkip}개는 그대로 뒀어요.");
            return string.Join(" ", parts);
        }

        /// <summary>저장할 때의 모니터: 장치 이름과 크기가 같으면 그대로, 아니면 같은 위치·크기의 모니터, 아니면 같은 이름.</summary>
        private static MonitorInfo? FindMonitor(SavedWindow sw, List<MonitorInfo> mons)
        {
            var b = sw.MonitorBounds;
            bool Same(MonitorInfo m) => b.Length == 4 && m.Bounds.Left == b[0] && m.Bounds.Top == b[1] && m.Bounds.Right == b[2] && m.Bounds.Bottom == b[3];
            return mons.Find(m => m.Device == sw.Monitor && Same(m))
                ?? mons.Find(Same)
                ?? mons.Find(m => m.Device == sw.Monitor);
        }

        /// <summary>같은 프로그램·같은 종류의 창. 제목이 같은 창을 먼저 고른다.</summary>
        private static Win? Match(SavedWindow sw, List<Win> open, HashSet<IntPtr> used)
        {
            var cands = open.Where(w => !used.Contains(w.Handle)
                && string.Equals(w.Exe, sw.Exe, StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.Class, sw.Class, StringComparison.Ordinal)).ToList();
            return cands.Find(w => w.Title == sw.Title) ?? cands.FirstOrDefault();
        }

        private static bool CanLaunch(string exe) =>
            exe.Length > 0 && File.Exists(exe)
            && !exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
            && !exe.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase);

        private static bool Apply(IntPtr h, SavedWindow sw, MonitorInfo target)
        {
            var saved = R(sw.Rect[0], sw.Rect[1], sw.Rect[2], sw.Rect[3]);
            var b = sw.MonitorBounds;
            var from = R(b[0], b[1], b[2], b[3]);
            var dest = (from.Left == target.Bounds.Left && from.Top == target.Bounds.Top && from.Width == target.Bounds.Width && from.Height == target.Bounds.Height)
                ? saved : Scale(saved, from, target.Bounds);
            Restore(h);
            if (!Place(h, dest)) return false;
            if (sw.State == "max") ShowWindow(h, SW_MAXIMIZE);
            else if (sw.State == "min") ShowWindow(h, SW_SHOWMINNOACTIVE);
            return true;
        }

        // ───────────── 창 고정 ─────────────
        // 고정한 창은 끌어서 옮기거나 크기를 바꾸거나 최대화해도, 손을 떼면 고정한 자리로 돌아간다.
        // 창이 닫혔다 다시 열리면(같은 프로그램·종류, 제목이 같거나 그 프로그램 창이 하나뿐이면) 다시 찾아 고정한다.

        private static readonly Dictionary<string, IntPtr> PinHandles = new();
        private static readonly Dictionary<string, Native.RECT> PinAccepted = new();
        private static IntPtr _moving;
        private static WinEventProc? _moveProc;
        private static IntPtr _moveHook;
        /// <summary>창 끌기를 마쳤을 때 바로 확인하게 알린다.</summary>
        public static Action? PinCheckNow { get; set; }

        public static bool IsPinned(IntPtr h) => h != IntPtr.Zero && PinHandles.ContainsValue(h);

        private static void StartMoveTracking()
        {
            if (_moveHook != IntPtr.Zero) return;
            _moveProc = (_, ev, hwnd, idObject, _, _, _) =>
            {
                if (idObject != 0) return;
                if (ev == EVENT_SYSTEM_MOVESIZESTART) _moving = hwnd;
                else if (ev == EVENT_SYSTEM_MOVESIZEEND) { _moving = IntPtr.Zero; PinCheckNow?.Invoke(); }
            };
            _moveHook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _moveProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }

        /// <summary>지금 창을 지금 자리에 고정하거나, 이미 고정돼 있으면 푼다. 결과 문장.</summary>
        public static string TogglePin(DeckConfig cfg, Action<DeckConfig> persist)
        {
            var w = Foreground(cfg);
            if (w == null) return "고정할 창이 없어요. 고정할 창을 한 번 누른 뒤 버튼을 눌러 주세요.";
            var copy = ConfigStore.Clone(cfg);
            string? id = PinHandles.FirstOrDefault(kv => kv.Value == w.Handle).Key;
            if (id != null)
            {
                copy.PinnedWindows.RemoveAll(p => p.Id == id);
                PinHandles.Remove(id); PinAccepted.Remove(id);
                persist(copy);
                Log.Write($"창 고정 풂: {w.Class}");
                return $"'{Short(w.Title)}' 창 고정을 풀었어요.";
            }
            if (w.Min) return "최소화한 창은 고정할 수 없어요.";
            var mons = Monitors.All();
            var m = MonitorOf(w.Rect, mons);
            if (m == null) return "창이 있는 모니터를 찾지 못했어요.";
            var pin = new SavedWindow
            {
                Id = Guid.NewGuid().ToString("N")[..8], Exe = w.Exe, Class = w.Class, Title = w.Title, Monitor = m.Device,
                MonitorBounds = new[] { m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom },
                Rect = new[] { w.Rect.Left, w.Rect.Top, w.Rect.Right, w.Rect.Bottom },
                State = w.Max ? "max" : "normal",
            };
            copy.PinnedWindows.Add(pin);
            PinHandles[pin.Id] = w.Handle;
            persist(copy);
            StartMoveTracking();
            Log.Write($"창 고정: {w.Class} ({w.Rect.Left},{w.Rect.Top} {w.Rect.Width}x{w.Rect.Height}) {pin.State}");
            return w.Max
                ? $"'{Short(w.Title)}' 창을 이 모니터에 최대화한 채로 고정했어요."
                : $"'{Short(w.Title)}' 창을 지금 자리에 고정했어요. 옮겨도 이 자리로 돌아와요.";
        }

        public static void ClearPins()
        {
            PinHandles.Clear();
            PinAccepted.Clear();
        }

        private static bool Near(Native.RECT a, Native.RECT b) =>
            Math.Abs(a.Left - b.Left) <= 3 && Math.Abs(a.Top - b.Top) <= 3 && Math.Abs(a.Right - b.Right) <= 3 && Math.Abs(a.Bottom - b.Bottom) <= 3;

        /// <summary>고정한 창이 자리에서 벗어났으면 되돌린다. 1초마다, 그리고 창 끌기를 마쳤을 때 부른다.</summary>
        public static void EnforcePins(DeckConfig? cfg)
        {
            if (cfg == null || cfg.PinnedWindows.Count == 0) { if (PinHandles.Count > 0) ClearPins(); return; }
            StartMoveTracking();
            foreach (var key in PinHandles.Keys.ToList())
                if (!cfg.PinnedWindows.Exists(p => p.Id == key)) { PinHandles.Remove(key); PinAccepted.Remove(key); }

            List<Win>? open = null;
            var mons = Monitors.All();
            var used = new HashSet<IntPtr>(PinHandles.Values);
            foreach (var pin in cfg.PinnedWindows)
            {
                try
                {
                    IntPtr h = PinHandles.TryGetValue(pin.Id, out var known) && IsWindow(known) ? known : IntPtr.Zero;
                    if (h == IntPtr.Zero)
                    {
                        PinHandles.Remove(pin.Id); PinAccepted.Remove(pin.Id);
                        open ??= List(cfg);
                        var cands = open.Where(x => !used.Contains(x.Handle)
                            && string.Equals(x.Exe, pin.Exe, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(x.Class, pin.Class, StringComparison.Ordinal)).ToList();
                        // 같은 프로그램 창이 여럿이면 제목이 같은 창만 고른다(엉뚱한 창을 붙잡지 않게)
                        var pick = cands.Find(x => x.Title == pin.Title) ?? (cands.Count == 1 ? cands[0] : null);
                        if (pick == null) continue;
                        h = pick.Handle;
                        PinHandles[pin.Id] = h;
                        used.Add(h);
                        Log.Write($"고정한 창 다시 찾음: {Path.GetFileName(pin.Exe)}");
                    }
                    if (h == _moving || IsIconic(h)) continue; // 끄는 중이거나 최소화한 창은 그대로

                    var target = FindMonitor(pin, mons);
                    if (target == null) continue; // 그 모니터가 지금 없으면 건드리지 않는다
                    var b = pin.MonitorBounds;
                    var from = R(b[0], b[1], b[2], b[3]);
                    var saved = R(pin.Rect[0], pin.Rect[1], pin.Rect[2], pin.Rect[3]);
                    bool sameMon = from.Left == target.Bounds.Left && from.Top == target.Bounds.Top && from.Width == target.Bounds.Width && from.Height == target.Bounds.Height;
                    var dest = sameMon ? saved : Scale(saved, from, target.Bounds);

                    GetWindowRect(h, out var now);
                    if (pin.State == "max")
                    {
                        if (IsZoomed(h) && MonitorOf(now, mons)?.Device == target.Device) continue;
                        Restore(h);
                        Place(h, R(target.Work.Left + 40, target.Work.Top + 40, target.Work.Right - 40, target.Work.Bottom - 40));
                        ShowWindow(h, SW_SHOWMAXIMIZED_NOACTIVATE);
                        continue;
                    }
                    bool zoomed = IsZoomed(h);
                    if (!zoomed && Near(now, dest)) continue;
                    if (!zoomed && PinAccepted.TryGetValue(pin.Id, out var acc) && Near(now, acc)) continue; // 더 맞출 수 없던 자리
                    Restore(h);
                    Place(h, dest);
                    GetWindowRect(h, out var after);
                    PinAccepted[pin.Id] = after;
                }
                catch (Exception ex)
                {
                    Log.Write("창 고정 확인 오류: " + ex.GetType().Name);
                }
            }
        }

        // ───────────── 창 옮기기 바탕 ─────────────

        private static void Restore(IntPtr h)
        {
            if (IsZoomed(h) || IsIconic(h)) ShowWindow(h, SW_RESTORE);
        }

        /// <summary>창을 rect 자리에 놓는다. 배율이 다른 모니터로 가면 창이 크기를 바꾸므로 한 번 더 맞춘다.</summary>
        private static bool Place(IntPtr h, Native.RECT r)
        {
            const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
            GetWindowRect(h, out var before);
            if (!Native.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, flags))
            {
                Log.Write($"창 옮기기 실패: {ClassOf(h)} 오류 {Marshal.GetLastWin32Error()}");
                return false;
            }
            GetWindowRect(h, out var now);
            if (now.Left != r.Left || now.Top != r.Top || now.Width != r.Width || now.Height != r.Height)
            {
                Native.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, flags);
                GetWindowRect(h, out now);
            }
            Log.Write($"창 옮기기: {ClassOf(h)} ({before.Left},{before.Top} {before.Width}x{before.Height}) → 목표 ({r.Left},{r.Top} {r.Width}x{r.Height}) → 결과 ({now.Left},{now.Top} {now.Width}x{now.Height})");
            // 오류 없이 끝났는데 창이 전혀 안 움직였으면(권한이 높은 창 등) 실패로 본다
            bool wanted = before.Left != r.Left || before.Top != r.Top || before.Width != r.Width || before.Height != r.Height;
            bool same = now.Left == before.Left && now.Top == before.Top && now.Width == before.Width && now.Height == before.Height;
            return !(wanted && same);
        }

        private static string? Done(string msg)
        {
            ActionRunner.Notify?.Invoke(msg);
            return null;
        }

        /// <summary>보이는 테두리가 rect에 꼭 맞게 놓는다(윈도우 10·11 창은 바깥에 안 보이는 테두리가 있다).</summary>
        private static bool PlaceSnug(IntPtr h, Native.RECT r)
        {
            if (!Place(h, r)) return false;
            GetWindowRect(h, out var win);
            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT vis, Marshal.SizeOf<Native.RECT>()) != 0) return true;
            var adj = R(r.Left - (vis.Left - win.Left), r.Top - (vis.Top - win.Top), r.Right + (win.Right - vis.Right), r.Bottom + (win.Bottom - vis.Bottom));
            if (adj.Left != r.Left || adj.Top != r.Top || adj.Right != r.Right || adj.Bottom != r.Bottom) Place(h, adj);
            return true;
        }

        /// <summary>from 영역 안의 자리를 to 영역의 같은 비율 자리로 옮긴다.</summary>
        internal static Native.RECT Scale(Native.RECT r, Native.RECT from, Native.RECT to)
        {
            double sx = to.Width / (double)Math.Max(1, from.Width), sy = to.Height / (double)Math.Max(1, from.Height);
            int w = Math.Min(to.Width, (int)Math.Round(r.Width * sx)), hgt = Math.Min(to.Height, (int)Math.Round(r.Height * sy));
            int left = to.Left + (int)Math.Round((r.Left - from.Left) * sx);
            int top = to.Top + (int)Math.Round((r.Top - from.Top) * sy);
            left = Math.Clamp(left, to.Left, to.Right - w);
            top = Math.Clamp(top, to.Top, to.Bottom - hgt);
            return R(left, top, left + w, top + hgt);
        }

        /// <summary>GetWindowPlacement의 좌표는 작업 영역 기준이라 화면 좌표로 바꾼다.</summary>
        private static Native.RECT WorkspaceToScreen(Native.RECT r, IntPtr h, List<MonitorInfo> mons)
        {
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return r;
            var m = MonitorOf(r, mons) ?? mons.Find(x => x.IsPrimary);
            if (m == null) return r;
            int dx = m.Work.Left - m.Bounds.Left, dy = m.Work.Top - m.Bounds.Top;
            return R(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);
        }

        internal static Native.RECT R(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

        private static string Denied(Win w) => $"'{Short(w.Title)}' 창은 옮기지 못했어요(관리자 권한으로 켠 창일 수 있어요).";
        private static string Short(string s) => s.Length > 20 ? s[..20] + "…" : s;

        private static string TitleOf(IntPtr h)
        {
            int n = GetWindowTextLength(h);
            if (n <= 0) return "";
            var sb = new StringBuilder(n + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static readonly Dictionary<uint, string> ExeCache = new();

        private static string ExeOf(uint pid)
        {
            if (ExeCache.TryGetValue(pid, out var cached)) return cached;
            string path = "";
            IntPtr p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (p != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(p, 0, sb, ref size)) path = sb.ToString();
                }
                finally { CloseHandle(p); }
            }
            if (ExeCache.Count > 500) ExeCache.Clear();
            ExeCache[pid] = path;
            return path;
        }

        // ───────────── 윈도우 API ─────────────

        private const uint GW_OWNER = 4;
        private const uint GA_ROOTOWNER = 3;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_MAXIMIZE = 3;
        private const int SW_RESTORE = 9;
        private const int SW_SHOWMINNOACTIVE = 7;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd;
            public POINT ptMinPosition, ptMaxPosition;
            public Native.RECT rcNormalPosition;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        private const uint EVENT_SYSTEM_FOREGROUND = 3;
        private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A, EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const int SW_SHOWMAXIMIZED_NOACTIVATE = 3;
        private const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder sb, ref int size);
    }
}
