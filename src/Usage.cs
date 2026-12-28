using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SkonDeck
{
    /// <summary>한도 하나(예: 5시간, 주간)의 사용 비율과 초기화 시각.</summary>
    internal sealed record UsageWindow(double Percent, DateTimeOffset? ResetsAt);

    internal sealed record UsageSnapshot(UsageWindow? FiveHour, UsageWindow? Weekly, DateTimeOffset UpdatedAt);

    // ───────────────────────── Claude (공식: Claude Code 상태줄) ─────────────────────────

    /// <summary>
    /// Claude Code 상태줄이 넘겨주는 rate_limits 값만 골라 파일로 저장하고, skondeck 화면이 그 파일을 읽는다.
    /// 로그인 정보는 읽지도 쓰지도 않는다.
    /// </summary>
    internal static class ClaudeUsage
    {
        public static string FilePath => Path.Combine(ConfigStore.Dir, "claude-usage.json");
        /// <summary>Claude Code가 skondeck 상태줄을 마지막으로 부른 때와, 그때 사용량 정보가 있었는지(내용은 남기지 않음).</summary>
        public static string CallPath => Path.Combine(ConfigStore.Dir, "claude-statusline-call.json");

        public static (DateTimeOffset At, bool HadLimits)? LastCall()
        {
            try
            {
                if (!File.Exists(CallPath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(CallPath));
                var r = doc.RootElement;
                return (DateTimeOffset.FromUnixTimeSeconds(r.GetProperty("at").GetInt64()), r.GetProperty("hadLimits").GetBoolean());
            }
            catch { return null; }
        }

        private static void RecordCall(bool hadLimits)
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                File.WriteAllText(CallPath, new JsonObject { ["at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["hadLimits"] = hadLimits }.ToJsonString());
            }
            catch { }
        }

        /// <summary>skondeck.exe --claude-statusline 으로 실행될 때. Claude Code가 표준 입력으로 JSON을 준다.</summary>
        public static int RunStatusline()
        {
            string line = "skondeck";
            bool hadLimits = false;
            try
            {
                string input;
                using (var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
                    input = stdin.ReadToEnd();

                using var doc = JsonDocument.Parse(input);
                if (doc.RootElement.TryGetProperty("rate_limits", out var rl) && rl.ValueKind == JsonValueKind.Object)
                {
                    var five = ReadWindow(rl, "five_hour");
                    var week = ReadWindow(rl, "seven_day");
                    if (five != null || week != null)
                    {
                        hadLimits = true;
                        // rate_limits의 숫자만 저장한다. 작업 폴더, 대화 정보 등 다른 값은 저장하지 않는다.
                        var obj = new JsonObject
                        {
                            ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        };
                        if (five != null) obj["fiveHour"] = ToJson(five);
                        if (week != null) obj["sevenDay"] = ToJson(week);
                        Directory.CreateDirectory(ConfigStore.Dir);
                        string tmp = FilePath + ".tmp";
                        File.WriteAllText(tmp, obj.ToJsonString(), new UTF8Encoding(false));
                        File.Move(tmp, FilePath, true);

                        line = "Claude"
                            + (five != null ? $" 5시간 {five.Percent:0}%" : "")
                            + (week != null ? $" · 주간 {week.Percent:0}%" : "");
                    }
                }
            }
            catch
            {
                // 상태줄은 조용히 넘어간다
            }
            RecordCall(hadLimits);

            try
            {
                using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                stdout.Write(line);
            }
            catch { }
            return 0;
        }

        private static UsageWindow? ReadWindow(JsonElement rl, string name)
        {
            if (!rl.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
            if (!w.TryGetProperty("used_percentage", out var p) || p.ValueKind != JsonValueKind.Number) return null;
            DateTimeOffset? reset = null;
            if (w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.Number)
                reset = DateTimeOffset.FromUnixTimeSeconds((long)r.GetDouble());
            return new UsageWindow(Math.Clamp(p.GetDouble(), 0, 100), reset);
        }

        private static JsonObject ToJson(UsageWindow w)
        {
            var o = new JsonObject { ["usedPercentage"] = w.Percent };
            if (w.ResetsAt is { } r) o["resetsAt"] = r.ToUnixTimeSeconds();
            return o;
        }

        /// <summary>저장된 값을 읽는다. 파일이 없으면 null.</summary>
        public static UsageSnapshot? Read()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var root = doc.RootElement;
                var updated = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("updatedAt").GetInt64());
                return new UsageSnapshot(Win(root, "fiveHour"), Win(root, "sevenDay"), updated);
            }
            catch
            {
                return null;
            }

            static UsageWindow? Win(JsonElement root, string name)
            {
                if (!root.TryGetProperty(name, out var w)) return null;
                double p = w.GetProperty("usedPercentage").GetDouble();
                DateTimeOffset? r = w.TryGetProperty("resetsAt", out var rr) ? DateTimeOffset.FromUnixTimeSeconds(rr.GetInt64()) : null;
                return new UsageWindow(p, r);
            }
        }
    }

    /// <summary>Claude Code 설정(사용자 폴더\.claude\settings.json)에 skondeck 상태줄을 연결한다. 사용자가 메뉴에서 눌렀을 때만.</summary>
    internal static class ClaudeCodeSetup
    {
        public static string SettingsPath
        {
            get
            {
                // Claude Code는 CLAUDE_CONFIG_DIR이 있으면 그 폴더의 설정을 쓴다
                string? dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                return Path.Combine(dir, "settings.json");
            }
        }

        /// <summary>윈도우 명령창과 Git Bash 양쪽에서 돌도록 경로를 / 로 적는다.</summary>
        /// <summary>
        /// Claude Code는 윈도우에서 상태줄을 Git Bash(없으면 PowerShell)로 실행한다. 두 곳 모두에서 돌도록
        /// 사용자 폴더 아래면 ~/ 로 시작하고 따옴표 없이 적는다(PowerShell은 따옴표로 시작하는 명령을 실행하지 않음).
        /// </summary>
        public static string Command
        {
            get
            {
                string exe = (Environment.ProcessPath ?? "skondeck.exe").Replace('\\', '/');
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/').TrimEnd('/');
                if (home.Length > 0 && exe.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase))
                {
                    string rest = exe.Substring(home.Length + 1);
                    if (!rest.Contains(' ')) return $"~/{rest} --claude-statusline";
                }
                return exe.Contains(' ') ? $"\"{exe}\" --claude-statusline" : $"{exe} --claude-statusline";
            }
        }

        private static string Norm(string cmd)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/').TrimEnd('/');
            string x = cmd.Replace('\\', '/').Replace("\"", "").Replace("& ", "").Trim();
            if (x.StartsWith("~/")) x = home + x.Substring(1);
            return x.ToLowerInvariant();
        }

        public enum Link { NotConnected, Here, OldPath, Other }

        /// <summary>지금 연결 상태: 연결 안 됨 / 이 skondeck과 연결됨 / 예전 위치의 skondeck과 연결됨 / 다른 상태줄이 있음.</summary>
        public static Link State()
        {
            IsConnected(out string? cmd);
            if (string.IsNullOrWhiteSpace(cmd)) return Link.NotConnected;
            if (!cmd.Contains("--claude-statusline", StringComparison.OrdinalIgnoreCase)) return Link.Other;
            return Norm(cmd) == Norm(Command) ? Link.Here : Link.OldPath;
        }

        /// <summary>skondeck 상태줄이 들어 있으면 true(위치가 달라도).</summary>
        public static bool IsConnected(out string? existing)
        {
            existing = null;
            try
            {
                if (!File.Exists(SettingsPath)) return false;
                var node = JsonNode.Parse(File.ReadAllText(SettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var cmd = node?["statusLine"]?["command"]?.GetValue<string>();
                existing = cmd;
                return cmd != null && cmd.Contains("--claude-statusline", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>설정 파일을 백업한 뒤 statusLine 항목을 넣는다. 다른 상태줄이 이미 있으면 바꾸지 않는다.</summary>
        public static string Connect()
        {
            try
            {
                if (IsConnected(out string? existing))
                {
                    if (State() == Link.Here) return "이미 연결돼 있어요. Claude Code(터미널)에서 대화를 한 번 하면 사용량이 떠요.";
                    // 예전 위치(zip 시험판 등)의 skondeck과 연결돼 있으면 지금 위치로 고친다
                }
                else if (existing != null)
                {
                    return "Claude Code에 다른 상태줄이 이미 설정돼 있어서 바꾸지 않았어요. 사용법.txt의 직접 연결 방법을 봐 주세요.";
                }

                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                JsonObject root;
                if (File.Exists(SettingsPath))
                {
                    string text = File.ReadAllText(SettingsPath);
                    File.Copy(SettingsPath, SettingsPath + $".skondeck-backup-{DateTime.Now:yyyyMMdd-HHmmss}", false);
                    root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                        ?? throw new InvalidDataException("settings.json이 객체가 아니에요.");
                }
                else
                {
                    root = new JsonObject();
                }

                root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = Command };
                File.WriteAllText(SettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
                Log.Write("Claude Code 상태줄 연결: " + SettingsPath);
                return "연결했어요. Claude Code에서 한 번 대화하면 엣지에 Claude 사용량이 떠요.";
            }
            catch (Exception ex)
            {
                Log.Write("Claude Code 상태줄 연결 실패: " + ex.Message);
                return "연결하지 못했어요: " + ex.Message;
            }
        }
    }

    // ───────────────────────── Codex (비공식: Codex 로그인 정보) ─────────────────────────

    /// <summary>
    /// Codex CLI가 저장한 로그인 정보(auth.json)를 읽어 OpenAI(chatgpt.com)의 사용량 주소에만 보낸다.
    /// 토큰은 메모리에서만 쓰고 기록·설정·화면 어디에도 남기지 않는다. 토큰을 새로 고치지도 않는다.
    /// 공식 문서에 없는 주소라 예고 없이 막힐 수 있다.
    /// </summary>
    /// <summary>
    /// Claude 구독 사용량(비공식): Claude Code 로그인 정보(사용자 폴더\.claude\.credentials.json)의 토큰으로
    /// Anthropic 사용량 주소에 묻는다. Claude 데스크톱 앱은 상태줄을 실행하지 않아서 사용자가 이 방법을 골랐다(2026-12-20).
    /// 토큰은 Anthropic 주소로만 보내고, 로그·설정·화면 어디에도 남기지 않는다. 토큰을 새로 받지(갱신하지) 않는다.
    /// </summary>
    internal static class ClaudeOAuthUsage
    {
        private static readonly Uri UsageUri = new("https://api.anthropic.com/api/oauth/usage");

        private static readonly HttpClient Http = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(12),
        };

        public static string CredentialsPath
        {
            get
            {
                string? dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (string.IsNullOrWhiteSpace(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                string a = Path.Combine(dir, ".credentials.json");
                return File.Exists(a) ? a : Path.Combine(dir, "credentials.json");
            }
        }

        /// <summary>로그인 정보의 상태만 본다(토큰 값은 꺼내지 않는다). 파일이 없으면 Exists=false.</summary>
        public static (bool Exists, bool ExpiresSoon, bool HasRefresh, DateTimeOffset? ExpiresAt) TokenState()
        {
            try
            {
                if (!File.Exists(CredentialsPath)) return (false, false, false, null);
                using var doc = JsonDocument.Parse(File.ReadAllText(CredentialsPath));
                if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object) return (true, false, false, null);
                bool hasRefresh = o.TryGetProperty("refreshToken", out var rt) && rt.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rt.GetString());
                DateTimeOffset? exp = null;
                if (o.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number)
                    exp = DateTimeOffset.FromUnixTimeMilliseconds((long)e.GetDouble());
                bool soon = exp != null && exp.Value < DateTimeOffset.UtcNow.AddMinutes(5);
                return (true, soon, hasRefresh, exp);
            }
            catch
            {
                return (false, false, false, null);
            }
        }

        public static async Task<(UsageSnapshot? Snapshot, string? Error)> FetchAsync(CancellationToken ct)
        {
            string? token = null;
            try
            {
                if (!File.Exists(CredentialsPath)) return (null, "Claude Code 로그인 정보 없음");
                using (var doc = JsonDocument.Parse(File.ReadAllText(CredentialsPath)))
                {
                    if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object)
                        return (null, "Claude 구독으로 로그인한 Claude Code가 아님");
                    if (o.TryGetProperty("accessToken", out var a) && a.ValueKind == JsonValueKind.String) token = a.GetString()?.Trim();
                    if (o.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number
                        && e.GetDouble() < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                        return (null, "로그인 만료");
                }
                if (string.IsNullOrEmpty(token)) return (null, "Claude 구독으로 로그인한 Claude Code가 아님");

                using var req = new HttpRequestMessage(HttpMethod.Get, UsageUri);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.1");

                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    Log.Write($"Claude 사용량 가져오기 실패: HTTP {(int)resp.StatusCode}");
                    return (null, resp.StatusCode == HttpStatusCode.Unauthorized ? "로그인 만료" : "가져오기 실패");
                }
                var snap = Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (snap == null)
                {
                    Log.Write("Claude 사용량 가져오기 실패: 응답 형식이 바뀜");
                    return (null, "가져오기 실패");
                }
                return (snap, null);
            }
            catch (OperationCanceledException)
            {
                return (null, "가져오기 실패");
            }
            catch (Exception ex)
            {
                Log.Write("Claude 사용량 가져오기 실패: " + ex.GetType().Name);
                return (null, "가져오기 실패");
            }
            finally
            {
                token = null;
            }
        }

        /// <summary>{"five_hour":{"utilization":12.0,"resets_at":"2026-…Z"},"seven_day":{…}} (0~100). 감싼 "usage"도 받는다.</summary>
        internal static UsageSnapshot? Parse(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object) root = u;

            UsageWindow? Win(string name)
            {
                if (!root.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
                if (!w.TryGetProperty("utilization", out var p) || p.ValueKind != JsonValueKind.Number) return null;
                DateTimeOffset? reset = null;
                if (w.TryGetProperty("resets_at", out var r))
                {
                    if (r.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(r.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) reset = t;
                    else if (r.ValueKind == JsonValueKind.Number)
                    {
                        double v = r.GetDouble();
                        reset = v < 10_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds((long)v) : DateTimeOffset.FromUnixTimeMilliseconds((long)v);
                    }
                }
                return new UsageWindow(Math.Clamp(p.GetDouble(), 0, 100), reset);
            }

            var five = Win("five_hour");
            var week = Win("seven_day");
            return five == null && week == null ? null : new UsageSnapshot(five, week, DateTimeOffset.UtcNow);
        }
    }

    internal static class CodexUsage
    {
        // 주소는 고정한다. 설정에서 바꿀 수 없게 해서 토큰이 다른 곳으로 가지 않게 한다.
        private static readonly Uri UsageUri = new("https://chatgpt.com/backend-api/wham/usage");

        private static readonly HttpClient Http = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // 다른 주소로 넘겨도 따라가지 않는다(토큰 보호)
            ConnectTimeout = TimeSpan.FromSeconds(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(12),
        };

        public static string AuthPath
        {
            get
            {
                string? home = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (string.IsNullOrWhiteSpace(home))
                    home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                return Path.Combine(home, "auth.json");
            }
        }

        /// <summary>성공하면 값, 실패하면 null과 짧은 이유(토큰 내용은 담지 않음).</summary>
        public static async Task<(UsageSnapshot? Snapshot, string? Error)> FetchAsync(CancellationToken ct)
        {
            string? token = null, account = null;
            try
            {
                if (!File.Exists(AuthPath)) return (null, "Codex 로그인 정보 없음");
                using (var doc = JsonDocument.Parse(File.ReadAllText(AuthPath)))
                {
                    if (doc.RootElement.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Object)
                    {
                        if (t.TryGetProperty("access_token", out var a) && a.ValueKind == JsonValueKind.String) token = a.GetString()?.Trim();
                        if (t.TryGetProperty("account_id", out var b) && b.ValueKind == JsonValueKind.String) account = b.GetString()?.Trim();
                    }
                }
                if (string.IsNullOrEmpty(token)) return (null, "ChatGPT로 로그인한 Codex가 아님");

                using var req = new HttpRequestMessage(HttpMethod.Get, UsageUri);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("User-Agent", "codex-cli");
                req.Headers.TryAddWithoutValidation("OAI-Product-Sku", "codex");
                if (!string.IsNullOrEmpty(account)) req.Headers.TryAddWithoutValidation("ChatGPT-Account-ID", account);

                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.StatusCode != HttpStatusCode.OK)
                {
                    Log.Write($"Codex 사용량 가져오기 실패: HTTP {(int)resp.StatusCode}");
                    return (null, resp.StatusCode == HttpStatusCode.Unauthorized ? "로그인 만료" : "가져오기 실패");
                }

                string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var snap = Parse(body);
                if (snap == null)
                {
                    Log.Write("Codex 사용량 가져오기 실패: 응답 형식이 바뀜");
                    return (null, "가져오기 실패");
                }
                return (snap, null);
            }
            catch (OperationCanceledException)
            {
                return (null, "가져오기 실패");
            }
            catch (Exception ex)
            {
                // 예외 메시지에 토큰이 들어갈 일은 없지만, 종류만 남긴다
                Log.Write("Codex 사용량 가져오기 실패: " + ex.GetType().Name);
                return (null, "가져오기 실패");
            }
            finally
            {
                token = null;
                account = null;
            }
        }

        /// <summary>응답에서 5시간(300분)·주간(10080분) 창을 찾는다. 두 가지 응답 모양을 모두 받는다.</summary>
        internal static UsageSnapshot? Parse(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            UsageWindow? five = null, week = null;

            void Take(JsonElement w)
            {
                if (w.ValueKind != JsonValueKind.Object) return;
                double? pct = Num(w, "used_percent", "usedPercent");
                if (pct == null) return;
                double? mins = Num(w, "window_duration_mins", "windowDurationMins");
                double? secs = Num(w, "limit_window_seconds", "limitWindowSeconds");
                if (mins == null && secs != null) mins = secs / 60.0;
                double? reset = Num(w, "resets_at", "resetsAt", "reset_at", "resetAt");
                double? resetAfter = Num(w, "reset_after_seconds", "resetAfterSeconds");
                DateTimeOffset? resetAt = reset != null ? DateTimeOffset.FromUnixTimeSeconds((long)reset.Value)
                    : resetAfter != null ? DateTimeOffset.UtcNow.AddSeconds(resetAfter.Value) : null;
                var uw = new UsageWindow(Math.Clamp(pct.Value, 0, 100), resetAt);
                if (mins is >= 250 and <= 350) five ??= uw;
                else if (mins is >= 9000 and <= 11000) week ??= uw;
            }

            void TakeDetails(JsonElement d)
            {
                if (d.ValueKind != JsonValueKind.Object) return;
                foreach (var n in new[] { "primary_window", "primaryWindow", "primary", "secondary_window", "secondaryWindow", "secondary" })
                    if (d.TryGetProperty(n, out var w)) Take(w);
            }

            // 1) rate_limits_by_limit_id.codex  2) rate_limits  3) rate_limit + additional_rate_limits(codex)
            foreach (var n in new[] { "rate_limits_by_limit_id", "rateLimitsByLimitId" })
                if (root.TryGetProperty(n, out var map) && map.ValueKind == JsonValueKind.Object && map.TryGetProperty("codex", out var cx))
                    TakeDetails(cx);
            foreach (var n in new[] { "rate_limits", "rateLimits", "rate_limit", "rateLimit" })
                if (root.TryGetProperty(n, out var d)) TakeDetails(d);
            foreach (var n in new[] { "additional_rate_limits", "additionalRateLimits" })
            {
                if (!root.TryGetProperty(n, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in arr.EnumerateArray())
                {
                    string? f = Str(item, "metered_feature", "meteredFeature");
                    string? l = Str(item, "limit_name", "limitName");
                    if (f != "codex" && l != "codex") continue;
                    foreach (var k in new[] { "rate_limit", "rateLimit" })
                        if (item.TryGetProperty(k, out var d)) TakeDetails(d);
                }
            }

            return five == null && week == null ? null : new UsageSnapshot(five, week, DateTimeOffset.UtcNow);
        }

        private static double? Num(JsonElement o, params string[] names)
        {
            foreach (var n in names)
                if (o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            return null;
        }

        private static string? Str(JsonElement o, params string[] names)
        {
            foreach (var n in names)
                if (o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString();
            return null;
        }
    }

    /// <summary>
    /// Claude Code 명령(claude)을 찾아, 로그인이 만료됐을 때 Claude Code가 스스로 새로 고치게 한다.
    /// "claude --init-only --safe-mode --strict-mcp-config"는 시작 준비만 하고 바로 끝나서 대화를 보내지 않고(사용량을 쓰지 않음),
    /// 그 준비 과정에서 Claude Code가 자기 로그인 파일을 새로 고친다. skondeck은 로그인 파일을 읽기만 하고 고쳐 쓰지 않는다.
    /// </summary>
    internal static class ClaudeCli
    {
        private static bool _running;
        private static DateTime _lastTry = DateTime.MinValue;
        private static TimeSpan _wait = TimeSpan.FromMinutes(30);

        private static (string? Path, DateTime At) _claudeFound, _codexFound;

        /// <summary>claude 명령의 자리(5분 동안 기억). 없으면 null.</summary>
        public static string? Find()
        {
            if (DateTime.Now - _claudeFound.At < TimeSpan.FromMinutes(5) && (_claudeFound.Path == null || File.Exists(_claudeFound.Path))) return _claudeFound.Path;
            _claudeFound = (FindClaude(), DateTime.Now);
            return _claudeFound.Path;
        }

        /// <summary>codex 명령의 자리(5분 동안 기억). 없으면 null.</summary>
        public static string? FindCodex()
        {
            if (DateTime.Now - _codexFound.At < TimeSpan.FromMinutes(5) && (_codexFound.Path == null || File.Exists(_codexFound.Path))) return _codexFound.Path;
            _codexFound = (FindCodexTool(), DateTime.Now);
            return _codexFound.Path;
        }

        private static string? FindClaude() => FindTool("claude", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd"),
        }, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code"));

        private static string? FindCodexTool() => FindTool("codex", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "codex.cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "codex.exe"),
        }, null);

        private static string? FindTool(string name, string[] fixedPaths, string? bundledRoot)
        {
            try
            {
                foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    foreach (var ext in new[] { ".exe", ".cmd" })
                    {
                        string p = Path.Combine(dir.Trim().Trim('"'), name + ext);
                        if (File.Exists(p)) return p;
                    }
            }
            catch { }
            foreach (var p in fixedPaths) if (File.Exists(p)) return p;
            // Claude 데스크톱 앱이 함께 내려받는 Claude Code(있으면 가장 새 버전)
            try
            {
                if (bundledRoot != null && Directory.Exists(bundledRoot))
                {
                    string? best = null;
                    foreach (var f in Directory.EnumerateFiles(bundledRoot, name + ".exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
                        if (best == null || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(best)) best = f;
                    return best;
                }
            }
            catch { }
            return null;
        }

        /// <summary>자동으로 해 볼 때인지: 처음엔 30분, 실패할수록 길게(최대 6시간) 쉰다.</summary>
        public static bool DueForAuto => !_running && DateTime.Now - _lastTry >= _wait;

        /// <summary>Claude Code에게 로그인을 새로 고치게 한다. 끝난 뒤 만료 시각이 늘었으면 true.</summary>
        public static async Task<bool> RenewAsync(bool manual)
        {
            if (_running) return false;
            string? exe = Find();
            if (exe == null) return false;
            _running = true;
            _lastTry = DateTime.Now;
            var before = ClaudeOAuthUsage.TokenState().ExpiresAt;
            try
            {
                // 빈 폴더에서 실행한다(대화 기록·프로젝트 설정이 생기지 않게)
                string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "skondeck", "claude-renew");
                if (Directory.Exists(work)) { try { Directory.Delete(work, true); } catch { } }
                Directory.CreateDirectory(work);

                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (var a in new[] { "--init-only", "--safe-mode", "--strict-mcp-config" }) psi.ArgumentList.Add(a);
                psi.Environment["DISABLE_AUTOUPDATER"] = "1";
                psi.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
                psi.Environment["CLAUDE_CODE_SKIP_PROMPT_HISTORY"] = "1";

                using var p = Process.Start(psi);
                if (p == null) return false;
                p.StandardInput.Close();
                // 출력은 읽어서 버린다(기록에 남기지 않음)
                var o1 = p.StandardOutput.ReadToEndAsync();
                var o2 = p.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { }
                    Log.Write("Claude 로그인 새로 고침: 45초 안에 끝나지 않아 멈춤");
                }
                try { await Task.WhenAll(o1, o2).ConfigureAwait(false); } catch { }

                var after = ClaudeOAuthUsage.TokenState().ExpiresAt;
                bool ok = after != null && (before == null || after > before) && after > DateTimeOffset.UtcNow;
                _wait = ok ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(Math.Min(_wait.TotalMinutes * 2, 360));
                Log.Write($"Claude 로그인 새로 고침 {(ok ? "됨" : "안 됨")} ({(manual ? "직접" : "자동")}, {Path.GetFileName(exe)})");
                return ok;
            }
            catch (Exception ex)
            {
                Log.Write("Claude 로그인 새로 고침 실패: " + ex.GetType().Name);
                _wait = TimeSpan.FromMinutes(Math.Min(_wait.TotalMinutes * 2, 360));
                return false;
            }
            finally
            {
                _running = false;
            }
        }

        /// <summary>로그인 창(터미널)을 연다: claude /login 또는 codex login.</summary>
        public static bool OpenLogin(bool codex)
        {
            string? exe = codex ? FindCodex() : Find();
            if (exe == null) return false;
            try
            {
                string cmd = codex ? $"& '{exe.Replace("'", "''")}' login" : $"& '{exe.Replace("'", "''")}' /login";
                var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
                psi.ArgumentList.Add("-NoExit");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(cmd);
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("로그인 창 열기 실패: " + ex.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>마지막으로 받은 사용량 숫자를 남겨 둔다(토큰은 넣지 않음). 다시 켜도, 가져오기에 실패해도 마지막 숫자와 시각을 보여 준다.</summary>
    internal static class UsageCache
    {
        private sealed class Win { public double Percent { get; set; } public DateTimeOffset? ResetsAt { get; set; } }
        private sealed class Snap { public Win? FiveHour { get; set; } public Win? Weekly { get; set; } public DateTimeOffset UpdatedAt { get; set; } }

        private static string FilePath(string name) => Path.Combine(ConfigStore.Dir, $"usage-last-{name}.json");

        public static void Save(string name, UsageSnapshot s)
        {
            try
            {
                Win? W(UsageWindow? w) => w == null ? null : new Win { Percent = w.Percent, ResetsAt = w.ResetsAt };
                Directory.CreateDirectory(ConfigStore.Dir);
                File.WriteAllText(FilePath(name), JsonSerializer.Serialize(new Snap { FiveHour = W(s.FiveHour), Weekly = W(s.Weekly), UpdatedAt = s.UpdatedAt }));
            }
            catch { }
        }

        public static UsageSnapshot? Load(string name)
        {
            try
            {
                if (!File.Exists(FilePath(name))) return null;
                var s = JsonSerializer.Deserialize<Snap>(File.ReadAllText(FilePath(name)));
                if (s == null) return null;
                UsageWindow? W(Win? w) => w == null ? null : new UsageWindow(w.Percent, w.ResetsAt);
                return new UsageSnapshot(W(s.FiveHour), W(s.Weekly), s.UpdatedAt);
            }
            catch
            {
                return null;
            }
        }
    }
}
