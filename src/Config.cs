using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkonDeck
{
    public sealed class DeckConfig
    {
        public int Version { get; set; } = 1;
        public string ActiveProfile { get; set; } = "학교";
        public DisplayConfig Display { get; set; } = new();
        public UsageConfig Usage { get; set; } = new();
        public CalendarConfig Calendar { get; set; } = new();
        public BellConfig Bell { get; set; } = new();
        public SystemInfoConfig SystemInfo { get; set; } = new();
        /// <summary>"창 배치 저장" 버튼으로 저장한 창 배치들.</summary>
        public List<WindowLayout> WindowLayouts { get; set; } = new();
        /// <summary>덱 안 칸(위젯) 자리. 비어 있으면 기본 가로 배치(왼쪽 시계·달력 | 버튼 | 오른쪽 사용량).
        /// 있으면 덱을 24x24 칸으로 나눈 판에 각 위젯을 놓는다.</summary>
        public List<WidgetPlace>? Widgets { get; set; }
        public MemoConfig Memo { get; set; } = new();
        /// <summary>자리에 고정한 창들. 옮기거나 크기를 바꿔도 이 자리로 되돌린다(skondeck이 켜져 있는 동안).</summary>
        public List<SavedWindow> PinnedWindows { get; set; } = new();
        public List<ProfileConfig> Profiles { get; set; } = new();
    }

    /// <summary>달력 칸.</summary>
    public sealed class CalendarConfig
    {
        public bool Enabled { get; set; } = true;
        /// <summary>"left"(시계 아래) 또는 "right"(사용량 위).</summary>
        public string Position { get; set; } = "left";
        /// <summary>학교 재량휴업일 등 더할 휴일. "2027-03-02 재량휴업일" 형식.</summary>
        public List<string> ExtraHolidays { get; set; } = new();
        /// <summary>구글 캘린더 "iCal 형식의 비공개 주소"들. 남이 알면 일정이 보이니 이 파일을 나누지 말 것.</summary>
        public List<string> IcsUrls { get; set; } = new();
        /// <summary>일정을 몇 분마다 새로 받을지. 최소 5분.</summary>
        public int ScheduleRefreshMinutes { get; set; } = 15;
    }

    /// <summary>교시 타이머(시정표). 왼쪽 시계 아래에 지금 몇 교시인지, 종까지 몇 분 남았는지 보여 준다.</summary>
    public sealed class BellConfig
    {
        public bool Enabled { get; set; } = true;
        /// <summary>요일별 시정표. 한 요일이 여러 시정표에 있으면 앞의 것을 쓴다.</summary>
        public List<BellSet> Sets { get; set; } = BellSet.SchoolDefaults();
        /// <summary>종에 맞춰 창 배치·페이지를 저절로 바꾸기.</summary>
        public AutoSwitchConfig AutoSwitch { get; set; } = new();
    }

    /// <summary>수업이 시작되면 수업용, 쉬는 시간·점심·조회가 되면 업무용 창 배치·페이지로 바꾼다. 비운 칸은 바꾸지 않는다.</summary>
    public sealed class AutoSwitchConfig
    {
        public bool Enabled { get; set; }
        public string ClassLayout { get; set; } = "";
        public string ClassPage { get; set; } = "";
        public string BreakLayout { get; set; } = "";
        public string BreakPage { get; set; } = "";
    }

    /// <summary>오늘 메모·할 일 칸.</summary>
    public sealed class MemoConfig
    {
        public bool Enabled { get; set; } = true;
    }

    public sealed class BellSet
    {
        public string Name { get; set; } = "시정표";
        /// <summary>요일 번호. 1=월 … 5=금, 6=토, 0=일.</summary>
        public List<int> Days { get; set; } = new() { 1, 2, 3, 4, 5 };
        public List<BellPeriod> Periods { get; set; } = new();

        /// <summary>선생님이 알려 준 학교 시정표(2026-12-20). 조회 8:40~8:50, 45분 수업·10분 쉬는 시간,
        /// 점심 12:30~13:30. 수요일은 5교시, 목요일은 7교시, 월·화·금은 6교시까지.</summary>
        public static List<BellSet> SchoolDefaults() => new()
        {
            Make("월·화·금 (6교시)", new() { 1, 2, 5 }, 6),
            Make("수요일 (5교시)", new() { 3 }, 5),
            Make("목요일 (7교시)", new() { 4 }, 7),
        };

        private static BellSet Make(string name, List<int> days, int lastPeriod)
        {
            var all = new List<BellPeriod>
            {
                new("조회", "08:40", "08:50"),
                new("1교시", "09:00", "09:45"), new("2교시", "09:55", "10:40"), new("3교시", "10:50", "11:35"),
                new("4교시", "11:45", "12:30"), new("점심", "12:30", "13:30"),
                new("5교시", "13:30", "14:15"), new("6교시", "14:25", "15:10"), new("7교시", "15:20", "16:05"),
            };
            // 조회·1~4교시·점심 = 6개, 그 뒤로 5교시부터
            return new BellSet { Name = name, Days = days, Periods = all.GetRange(0, 6 + (lastPeriod - 4)) };
        }
    }

    public sealed class BellPeriod
    {
        public BellPeriod() { }
        public BellPeriod(string name, string start, string end) { Name = name; Start = start; End = end; }
        public string Name { get; set; } = "";
        /// <summary>"09:00" 형식(24시간).</summary>
        public string Start { get; set; } = "09:00";
        public string End { get; set; } = "09:45";
    }

    /// <summary>저장한 창 배치 하나.</summary>
    public sealed class WindowLayout
    {
        public string Name { get; set; } = "";
        public DateTime SavedAt { get; set; }
        public List<SavedWindow> Windows { get; set; } = new();
    }

    /// <summary>창 하나의 자리(실제 픽셀 좌표)와, 그 창이 있던 모니터.</summary>
    public sealed class SavedWindow
    {
        /// <summary>고정한 창(pinnedWindows)을 구별하는 짧은 이름. 창 배치에서는 비어 있다.</summary>
        public string Id { get; set; } = "";
        public string Exe { get; set; } = "";
        public string Class { get; set; } = "";
        public string Title { get; set; } = "";
        public string Monitor { get; set; } = "";
        public int[] MonitorBounds { get; set; } = new int[4];
        public int[] Rect { get; set; } = new int[4];
        /// <summary>normal, max, min</summary>
        public string State { get; set; } = "normal";
    }

    /// <summary>시스템 정보 칸(CPU·메모리·네트워크). 오른쪽 사용량 칸 위에 보인다.</summary>
    public sealed class SystemInfoConfig
    {
        public bool Enabled { get; set; } = true;
    }

    /// <summary>오른쪽 사용량 칸. 각 칸을 false로 끌 수 있다.</summary>
    public sealed class UsageConfig
    {
        /// <summary>Claude 구독 한도(Claude Code 상태줄로 받음, 공식 방식).</summary>
        public bool Claude { get; set; } = true;
        /// <summary>Claude 사용량을 Claude Code 로그인 정보로 5분마다 가져올지(비공식). Claude 데스크톱 앱은 상태줄을 실행하지 않아서 필요.</summary>
        public bool ClaudeOAuth { get; set; } = true;
        /// <summary>Claude 로그인이 끝나 가면, 이 PC의 Claude Code에게 스스로 새로 고치게 한다(대화를 보내지 않아 사용량을 쓰지 않음).</summary>
        public bool ClaudeAutoRenew { get; set; } = true;
        /// <summary>Codex 한도(Codex 로그인 정보로 가져옴, 비공식 방식).</summary>
        public bool Codex { get; set; } = true;
        /// <summary>Codex 사용량을 몇 분마다 가져올지. 최소 2분.</summary>
        public int CodexRefreshMinutes { get; set; } = 5;
    }

    public sealed class DisplayConfig
    {
        /// <summary>"auto", 모니터 순번("2"), 또는 장치 이름("\\.\DISPLAY2").</summary>
        public string Monitor { get; set; } = "auto";
        /// <summary>고른 모니터를 다시 알아보는 표시(장치 이름|크기|위치). 비어 있으면 처음 제자리에 뜰 때 채운다.</summary>
        public string MonitorKey { get; set; } = "";
        public bool Topmost { get; set; } = true;
        /// <summary>그 화면에서 쓸 부분: "full"(전체), "bottom"(아래쪽에 붙이기), "top"(위쪽에 붙이기).</summary>
        public string Area { get; set; } = "full";
        /// <summary>위·아래에 붙일 때 높이(화면 높이의 %, 10~90). 예: 2880x1800에서 50 → 2880x900.</summary>
        public int HeightPercent { get; set; } = 50;
        /// <summary>위·아래에 붙일 때 너비(화면 너비의 %, 30~100). 100보다 작으면 가운데에 놓는다.</summary>
        public int WidthPercent { get; set; } = 100;
        /// <summary>글씨 크기(%, 80~160). 양쪽 칸 글씨와 버튼 이름·아이콘이 함께 커진다.</summary>
        public int TextScale { get; set; } = 100;
        /// <summary>Area가 "free"일 때 덱 자리(화면 좌표, 실제 픽셀: 왼쪽, 위, 오른쪽, 아래). 마우스로 옮기거나 크기를 바꾸면 채워진다.</summary>
        public int[]? FreeRect { get; set; }
        /// <summary>true면 덱을 마우스로 옮기거나 크기를 바꿀 수 없다(실수 방지). 트레이 메뉴·편집 화면에서 푼다.</summary>
        public bool Locked { get; set; } = true;

        /// <summary>버튼판이 차지하는 자리(실제 픽셀).</summary>
        internal Native.RECT AreaOf(Native.RECT bounds)
        {
            if (IsFree && FreeRect is { Length: 4 } f && f[2] - f[0] >= 200 && f[3] - f[1] >= 100)
                return new Native.RECT { Left = f[0], Top = f[1], Right = f[2], Bottom = f[3] };
            if (!IsHalf) return bounds;
            var r = bounds;
            int h = (int)Math.Round(bounds.Height * Math.Clamp(HeightPercent, 10, 90) / 100.0);
            int w = (int)Math.Round(bounds.Width * Math.Clamp(WidthPercent, 30, 100) / 100.0);
            r.Left = bounds.Left + (bounds.Width - w) / 2;
            r.Right = r.Left + w;
            if (string.Equals(Area, "bottom", StringComparison.OrdinalIgnoreCase)) r.Top = bounds.Bottom - h;
            else r.Bottom = bounds.Top + h;
            return r;
        }

        /// <summary>마우스로 정한 자리("free"). 다른 창이 그 자리를 피하지는 않는다.</summary>
        internal bool IsFree => string.Equals(Area, "free", StringComparison.OrdinalIgnoreCase);
        internal bool IsHalf => string.Equals(Area, "bottom", StringComparison.OrdinalIgnoreCase) || string.Equals(Area, "top", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>덱 안 위젯 한 개의 자리. X·Y·W·H는 24칸 판 기준(0~24).</summary>
    public sealed class WidgetPlace
    {
        /// <summary>clock(시계·날짜·교시), calendar(달력), buttons(버튼판), system(skondeck 제목·시스템 정보), codex, claude, memo(메모)</summary>
        public string Id { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; } = 6;
        public int H { get; set; } = 6;

        public const int Grid = 24;
        public static readonly string[] Ids = { "clock", "calendar", "buttons", "system", "codex", "claude", "memo" };

        /// <summary>지금 기본 가로 배치와 같은 자리.</summary>
        public static List<WidgetPlace> Classic() => new()
        {
            new() { Id = "clock", X = 0, Y = 0, W = 5, H = 8 },
            new() { Id = "calendar", X = 0, Y = 8, W = 5, H = 16 },
            new() { Id = "buttons", X = 5, Y = 0, W = 13, H = 24 },
            new() { Id = "system", X = 18, Y = 0, W = 6, H = 6 },
            new() { Id = "codex", X = 18, Y = 6, W = 6, H = 6 },
            new() { Id = "claude", X = 18, Y = 12, W = 6, H = 6 },
            new() { Id = "memo", X = 18, Y = 18, W = 6, H = 6 },
        };

        /// <summary>세로로 긴 자리에 맞춘 배치: 위에 시계·달력·시스템, 가운데 버튼, 아래 사용량.</summary>
        public static List<WidgetPlace> Stacked() => new()
        {
            new() { Id = "clock", X = 0, Y = 0, W = 8, H = 8 },
            new() { Id = "calendar", X = 8, Y = 0, W = 8, H = 8 },
            new() { Id = "system", X = 16, Y = 0, W = 8, H = 8 },
            new() { Id = "buttons", X = 0, Y = 8, W = 24, H = 10 },
            new() { Id = "codex", X = 0, Y = 18, W = 8, H = 6 },
            new() { Id = "claude", X = 8, Y = 18, W = 8, H = 6 },
            new() { Id = "memo", X = 16, Y = 18, W = 8, H = 6 },
        };

        /// <summary>빠진 위젯은 기본 자리로 채우고, 판 밖으로 나간 값은 안으로 맞춘다.</summary>
        public static List<WidgetPlace> Normalize(List<WidgetPlace> list)
        {
            var result = new List<WidgetPlace>();
            var classic = Classic();
            foreach (var id in Ids)
            {
                var w = list.Find(x => x.Id == id) ?? classic.Find(x => x.Id == id)!;
                int ww = Math.Clamp(w.W, 2, Grid), hh = Math.Clamp(w.H, 2, Grid);
                result.Add(new WidgetPlace { Id = id, W = ww, H = hh, X = Math.Clamp(w.X, 0, Grid - ww), Y = Math.Clamp(w.Y, 0, Grid - hh) });
            }
            return result;
        }
    }

    public sealed class ProfileConfig
    {
        public string Name { get; set; } = "학교";
        public List<PageConfig> Pages { get; set; } = new();
    }

    public sealed class PageConfig
    {
        public string Id { get; set; } = "main";
        public string Name { get; set; } = "메인";
        public GridConfig Grid { get; set; } = new();
        public List<ButtonConfig> Buttons { get; set; } = new();
    }

    public sealed class GridConfig
    {
        public int Cols { get; set; } = 6;
        public int Rows { get; set; } = 3;
    }

    public sealed class ButtonConfig
    {
        /// <summary>[가로 칸, 세로 줄], 0부터 센다.</summary>
        public int[] Pos { get; set; } = new[] { 0, 0 };
        /// <summary>[가로 칸 수, 세로 줄 수]. 없으면 1x1.</summary>
        public int[]? Span { get; set; }
        public string Label { get; set; } = "";
        /// <summary>아이콘 파일(png, jpg, ico, exe). 설정 폴더 기준 상대 경로도 된다.</summary>
        public string? Icon { get; set; }
        /// <summary>아이콘 파일이 없을 때 쓰는 Segoe MDL2 Assets 글자.</summary>
        public string? Glyph { get; set; }
        /// <summary>버튼 배경색 "#2A3B5C" 형식.</summary>
        public string? Color { get; set; }
        public ActionConfig Action { get; set; } = new();
    }

    public sealed class ActionConfig
    {
        /// <summary>launch, openUrl, openPath, hotkey, openPage, paste(글 붙여넣기), multi(여러 동작 한 번에),
        /// window(지금 창 보내기), tile(바둑판 정렬), layoutSave(창 배치 저장), layoutRestore(창 배치 불러오기)</summary>
        public string Type { get; set; } = "launch";
        public string? Target { get; set; }
        public string? Args { get; set; }
        public string? Url { get; set; }
        /// <summary>openUrl 전용. 비우면 기본 브라우저, "chrome"이면 크롬.</summary>
        public string? Browser { get; set; }
        public string? Path { get; set; }
        public string? Page { get; set; }
        /// <summary>hotkey 전용. "Ctrl+Shift+S" 형식.</summary>
        public string? Keys { get; set; }
        /// <summary>paste 전용. 누르면 쓰던 창에 이 글을 붙여 넣는다(줄바꿈 포함).</summary>
        public string? Text { get; set; }
        /// <summary>multi 전용. launch/openUrl/openPath 동작을 차례로 실행한다.</summary>
        public List<ActionConfig>? Steps { get; set; }
        /// <summary>window 전용. toMonitor, nextMonitor, left, right, maximize</summary>
        public string? Window { get; set; }
        /// <summary>window(toMonitor)·tile 전용. 엣지를 뺀 모니터 번호(1부터, 왼쪽부터). tile에서 0=지금 창의 모니터, -1=모든 모니터.</summary>
        public int? Monitor { get; set; }
        /// <summary>layoutSave·layoutRestore 전용. 배치 이름.</summary>
        public string? Layout { get; set; }
        /// <summary>layoutRestore 전용. 안 열린 프로그램을 열어서 배치할지.</summary>
        public bool? LaunchMissing { get; set; }
        /// <summary>audio 전용. volUp, volDown, mute(스피커 켜고 끄기), micMute(마이크 켜고 끄기).</summary>
        public string? Audio { get; set; }
    }

    internal static class ConfigStore
    {
        public static string Dir { get; } = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "skondeck");

        public static string FilePath => System.IO.Path.Combine(Dir, "config.json");
        public static string BackupDir => System.IO.Path.Combine(Dir, "backups");

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>설정을 읽는다. 파일이 없으면 기본 설정을 만들어 저장한다. 읽기에 실패하면 error에 이유를 담는다.</summary>
        public static DeckConfig? Load(out string? error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(Dir);
                if (!File.Exists(FilePath))
                {
                    File.WriteAllText(FilePath, DefaultJson, new System.Text.UTF8Encoding(false));
                    Log.Write("기본 설정 파일을 만들었어요: " + FilePath);
                }

                string text = File.ReadAllText(FilePath);
                var cfg = JsonSerializer.Deserialize<DeckConfig>(text, Options);
                if (cfg == null || cfg.Profiles.Count == 0)
                {
                    error = "설정 파일에 profiles가 비어 있어요.";
                    return null;
                }
                Backup(text);
                return cfg;
            }
            catch (JsonException ex)
            {
                error = $"설정 파일 형식 오류 ({(ex.LineNumber ?? 0) + 1}번째 줄 근처)";
                Log.Write(error + ": " + ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                error = "설정 파일을 읽지 못했어요: " + ex.Message;
                Log.Write(error);
                return null;
            }
        }

        /// <summary>내보낸 파일 등에서 읽은 글을 설정으로 바꾼다. 잘못되면 null과 이유.</summary>
        public static DeckConfig? Parse(string text, out string? error)
        {
            error = null;
            try
            {
                var cfg = JsonSerializer.Deserialize<DeckConfig>(text, Options);
                if (cfg == null || cfg.Profiles.Count == 0) { error = "버튼 설정(profiles)이 비어 있어요."; return null; }
                return cfg;
            }
            catch (JsonException ex)
            {
                error = $"설정 형식 오류 ({(ex.LineNumber ?? 0) + 1}번째 줄 근처)";
                return null;
            }
        }

        public static string Serialize(DeckConfig cfg) => JsonSerializer.Serialize(cfg, Options);

        /// <summary>편집 화면용 복사본을 만든다.</summary>
        public static DeckConfig Clone(DeckConfig cfg) =>
            JsonSerializer.Deserialize<DeckConfig>(JsonSerializer.Serialize(cfg, Options), Options)!;

        /// <summary>설정을 저장한다. 저장 전 지금 파일을 백업한다.</summary>
        public static void Save(DeckConfig cfg)
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(FilePath)) Backup(File.ReadAllText(FilePath));
            string json = JsonSerializer.Serialize(cfg, Options);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            File.Move(tmp, FilePath, true);
            Log.Write("편집 화면에서 설정을 저장했어요.");
        }

        /// <summary>제대로 읽힌 설정을 날짜별로 최근 10개까지 남긴다.</summary>
        private static void Backup(string text)
        {
            try
            {
                Directory.CreateDirectory(BackupDir);
                var files = new List<string>(Directory.GetFiles(BackupDir, "config-*.json"));
                files.Sort(StringComparer.Ordinal);
                if (files.Count > 0 && File.ReadAllText(files[^1]) == text) return;

                File.WriteAllText(System.IO.Path.Combine(BackupDir, $"config-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"),
                    text, new System.Text.UTF8Encoding(false));
                files = new List<string>(Directory.GetFiles(BackupDir, "config-*.json"));
                files.Sort(StringComparer.Ordinal);
                for (int i = 0; i < files.Count - 10; i++) File.Delete(files[i]);
            }
            catch (Exception ex)
            {
                Log.Write("백업 실패: " + ex.Message);
            }
        }

        public static string ResolveRelative(string path)
        {
            path = Environment.ExpandEnvironmentVariables(path);
            return System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(Dir, path);
        }

        /// <summary>처음 실행할 때 만드는 설정. 1단계 시험 버튼 4개.</summary>
        public const string DefaultJson = @"{
  ""version"": 1,
  ""activeProfile"": ""학교"",
  ""display"": { ""monitor"": ""auto"", ""topmost"": true },
  ""usage"": { ""claude"": true, ""codex"": true, ""codexRefreshMinutes"": 5 },
  ""calendar"": { ""enabled"": true, ""position"": ""left"", ""extraHolidays"": [], ""icsUrls"": [], ""scheduleRefreshMinutes"": 15 },
  ""profiles"": [
    {
      ""name"": ""학교"",
      ""pages"": [
        {
          ""id"": ""main"",
          ""name"": ""메인"",
          ""grid"": { ""cols"": 6, ""rows"": 3 },
          ""buttons"": [
            { ""pos"": [0, 0], ""label"": ""크롬 새 창"",
              ""action"": { ""type"": ""launch"", ""target"": ""chrome.exe"", ""args"": ""--new-window"" } },
            { ""pos"": [1, 0], ""label"": ""링크 열기"", ""glyph"": ""\uE71B"",
              ""action"": { ""type"": ""openUrl"", ""url"": ""https://www.google.com"" } },
            { ""pos"": [2, 0], ""label"": ""한글"",
              ""action"": { ""type"": ""launch"", ""target"": ""Hwp.exe"" } },
            { ""pos"": [3, 0], ""label"": ""엑셀"",
              ""action"": { ""type"": ""launch"", ""target"": ""excel.exe"" } }
          ]
        }
      ]
    }
  ]
}
";
    }

    internal static class Log
    {
        private static readonly object Gate = new();
        public static string FilePath => System.IO.Path.Combine(ConfigStore.Dir, "skondeck.log");

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(ConfigStore.Dir);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // 로그 실패는 무시
            }
        }
    }
}
