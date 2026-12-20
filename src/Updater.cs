using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SkonDeck
{
    /// <summary>
    /// 자동 업데이트(SkonPDF와 같은 방식): GitHub 릴리스의 최신 버전을 확인하고,
    /// 설치 파일(skondeck_Setup_버전.exe)을 내려받아 조용히 설치한다. 설치가 끝나면 설치 프로그램이 skondeck을 다시 띄운다.
    /// 설정(%APPDATA%\skondeck)은 설치 폴더와 따로 있어서 업데이트해도 그대로 남는다.
    /// </summary>
    internal static class Updater
    {
        public const string Repo = "skonT151216/skondeck";
        private static readonly string Api = $"https://api.github.com/repos/{Repo}/releases";
        private static readonly string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";
        private static string StatePath => Path.Combine(ConfigStore.Dir, "update.json");

        public static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);
        public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Current.Build}";

        public sealed record Info(string Version, string Notes, string Url, long Size, string Page);

        private static HttpClient NewClient()
        {
            // 윈도우 인증서 저장소와 시스템 프록시를 쓴다(학교 보안 프록시 포함)
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"skondeck/{CurrentText}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return http;
        }

        private static Version Ver(string s)
        {
            var nums = Regex.Matches(s ?? "", @"\d+").Select(m => int.Parse(m.Value)).Take(3).ToList();
            while (nums.Count < 3) nums.Add(0);
            return new Version(nums[0], nums[1], nums[2]);
        }

        /// <summary>새 버전이 있으면 정보를, 없으면 null을 돌려준다. 실패하면 예외.</summary>
        public static async Task<Info?> CheckAsync()
        {
            using var http = NewClient();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(Api + "/latest"));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (Ver(tag) <= Ver(CurrentText)) return null;

            JsonElement? asset = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                { asset = a; break; }
            }
            if (asset is not { } found) return null;
            string url = found.GetProperty("browser_download_url").GetString() ?? "";
            if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) return null; // 이 저장소의 릴리스 파일만 받는다

            string notes = await NotesSinceAsync(http, root);
            return new Info(tag.TrimStart('v'), notes, url, found.GetProperty("size").GetInt64(),
                root.TryGetProperty("html_url", out var p) ? p.GetString() ?? "" : "");
        }

        /// <summary>지금 버전 다음부터 최신까지, 건너뛰는 버전의 바뀐 점을 모두 모은다(새 버전부터).</summary>
        private static async Task<string> NotesSinceAsync(HttpClient http, JsonElement latest)
        {
            var cur = Ver(CurrentText);
            var top = Ver(latest.GetProperty("tag_name").GetString() ?? "");
            var picked = new SortedDictionary<Version, string>(Comparer<Version>.Create((a, b) => b.CompareTo(a)));
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(Api + "?per_page=50"));
                foreach (var r in doc.RootElement.EnumerateArray())
                {
                    if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) continue;
                    var v = Ver(r.GetProperty("tag_name").GetString() ?? "");
                    if (v > cur && v <= top && !picked.ContainsKey(v))
                        picked[v] = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                }
            }
            catch { /* 목록을 못 받으면 최신 버전 안내만 */ }
            if (!picked.ContainsKey(top))
                picked[top] = latest.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            if (picked.Count == 1) return Clean(picked.First().Value);
            return string.Join("\n\n", picked.Select(kv => $"[{kv.Key}]\n{Clean(kv.Value)}"));
        }

        private static string Clean(string body)
        {
            body = (body ?? "").Replace("\r\n", "\n").Trim();
            return body.Length == 0 ? "- 개선 사항이 반영됐어요." : body;
        }

        public static async Task<string> DownloadAsync(Info info, IProgress<double> progress, CancellationToken ct)
        {
            string dest = Path.Combine(Path.GetTempPath(), $"skondeck_Setup_{info.Version}.exe");
            string part = dest + ".part";
            using var http = NewClient();
            http.Timeout = TimeSpan.FromMinutes(10);
            using var resp = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.Size;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var file = File.Create(part))
            {
                var buf = new byte[256 * 1024];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await file.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0) progress.Report(done / (double)total);
                }
            }
            if (total > 0 && new FileInfo(part).Length != total) throw new IOException("내려받은 파일이 완전하지 않아요. 다시 시도해 주세요.");
            File.Move(part, dest, true);
            return dest;
        }

        /// <summary>설치 파일을 조용히 실행하고 skondeck을 끝낸다. 설치가 끝나면 설치 프로그램이 다시 띄운다.</summary>
        public static void RunInstallerAndExit(string path)
        {
            Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
            Log.Write("업데이트 설치 파일 실행: " + Path.GetFileName(path));
            Application.Current.Shutdown();
        }

        // ── 같은 버전은 한 번만 안내 ──

        public static string? Dismissed()
        {
            try
            {
                if (!File.Exists(StatePath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
                return doc.RootElement.TryGetProperty("dismissed", out var d) ? d.GetString() : null;
            }
            catch { return null; }
        }

        public static void Dismiss(string version)
        {
            try
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                File.WriteAllText(StatePath, JsonSerializer.Serialize(new Dictionary<string, string> { ["dismissed"] = version }));
            }
            catch (Exception ex) { Log.Write("업데이트 기록 실패: " + ex.GetType().Name); }
        }

        /// <summary>자동 확인: 켠 뒤 30초, 그 뒤 6시간마다. 같은 버전은 '나중에'를 누르면 다시 묻지 않는다.</summary>
        public static void StartAutoCheck()
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += async (_, _) =>
            {
                timer.Interval = TimeSpan.FromHours(6);
                await CheckAndAskAsync(manual: false);
            };
            timer.Start();
        }

        private static bool _open;

        public static async Task CheckAndAskAsync(bool manual)
        {
            if (_open) return;
            Info? info;
            try { info = await CheckAsync(); }
            catch (Exception ex)
            {
                Log.Write("업데이트 확인 실패: " + ex.GetType().Name);
                if (manual) MessageBox.Show("업데이트를 확인하지 못했어요. 인터넷 연결을 확인한 뒤 다시 해 주세요.", "skondeck");
                return;
            }
            if (info == null)
            {
                if (manual) MessageBox.Show($"지금 쓰는 {CurrentText}이 최신 버전이에요.", "skondeck");
                return;
            }
            if (!manual && Dismissed() == info.Version) return;
            _open = true;
            try { new UpdateWindow(info).ShowDialog(); }
            finally { _open = false; }
        }
    }

    /// <summary>새 버전 안내 창: 바뀐 점(스크롤), 지금 업데이트 / 나중에.</summary>
    internal sealed class UpdateWindow : Window
    {
        private static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

        public UpdateWindow(Updater.Info info)
        {
            Title = "skondeck 업데이트";
            Icon = AppIcon.Window();
            Width = 560; Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            Background = B("#14161B");
            FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
            Foreground = B("#F2F3F5");

            var status = new TextBlock { FontSize = 14, Foreground = B("#9AA0AA"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
                Text = "설치가 끝나면 skondeck이 다시 켜져요. 버튼과 설정은 그대로 남아요. '나중에'를 누르면 이 버전 안내는 다시 띄우지 않아요(트레이 메뉴의 '업데이트 확인'으로 언제든 받을 수 있어요)." };
            var bar = new ProgressBar { Height = 10, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            var notes = new TextBox
            {
                Text = info.Notes, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15, Padding = new Thickness(10),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = B("#1D2027"), Foreground = B("#F2F3F5"), BorderBrush = B("#323743"),
            };
            var go = new Button { Content = "지금 업데이트", FontSize = 16, Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 0, 10, 0), Background = B("#4A6FA5"), Foreground = Brushes.White };
            var later = new Button { Content = "나중에", FontSize = 16, Padding = new Thickness(18, 8, 18, 8), Background = B("#2A2E38"), Foreground = B("#F2F3F5") };
            var cts = new CancellationTokenSource();
            bool installing = false;

            later.Click += (_, _) => { cts.Cancel(); Close(); };
            Closing += (_, _) => { if (!installing) Updater.Dismiss(info.Version); cts.Cancel(); };
            go.Click += async (_, _) =>
            {
                go.IsEnabled = false;
                bar.Visibility = Visibility.Visible;
                status.Text = "내려받는 중…";
                try
                {
                    string path = await Updater.DownloadAsync(info, new Progress<double>(p => bar.Value = p * 100), cts.Token);
                    installing = true;
                    status.Text = "설치를 시작해요. 잠시 뒤 skondeck이 다시 켜져요.";
                    Updater.RunInstallerAndExit(path);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Write("업데이트 받기 실패: " + ex.GetType().Name);
                    status.Text = "내려받지 못했어요. 인터넷 연결을 확인한 뒤 다시 눌러 주세요.";
                    go.IsEnabled = true;
                    bar.Visibility = Visibility.Collapsed;
                }
            };

            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            head.Children.Add(new TextBlock { Text = $"새 버전 {info.Version}이 나왔어요", FontSize = 22, FontWeight = FontWeights.Bold });
            head.Children.Add(new TextBlock { Text = $"지금 쓰는 버전: {Updater.CurrentText} · 바뀐 점", FontSize = 14, Foreground = B("#9AA0AA"), Margin = new Thickness(0, 4, 0, 0) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { go, later } };
            var bottom = new StackPanel { Children = { bar, status, buttons } };
            var root = new DockPanel { Margin = new Thickness(20) };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(head);
            root.Children.Add(bottom);
            root.Children.Add(notes);
            Content = root;
        }
    }
}
