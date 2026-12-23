using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SkonDeck
{
    /// <summary>버튼 동작을 실행한다.</summary>
    internal static class ActionRunner
    {
        /// <summary>동작을 실행하고, 실패하면 화면에 보여 줄 문장을 돌려준다.</summary>
        public static string? Run(ButtonConfig button, Action<string> openPage) => RunAction(button.Action, button.Label, openPage);

        /// <summary>묶음 실행처럼 나중에 생긴 오류를 버튼판에 알리는 곳.</summary>
        public static Action<string>? LateError { get; set; }

        /// <summary>창 정리처럼 설정을 읽고 쓰는 동작에 쓰는 지금 설정과 저장 함수(버튼판이 넣어 준다).</summary>
        public static Func<DeckConfig?>? CurrentConfig { get; set; }
        public static Action<DeckConfig>? PersistConfig { get; set; }

        /// <summary>결과를 버튼판에 잠깐 보여 주는 곳.</summary>
        public static Action<string>? Notify { get; set; }
        /// <summary>소리·마이크를 바꾼 뒤 버튼 색을 다시 맞추게 알린다.</summary>
        public static Action? AudioChanged { get; set; }

        /// <summary>묶음 실행에 넣을 수 있는 동작.</summary>
        public static readonly string[] StepTypes = { "launch", "openUrl", "openPath" };

        public static string? RunAction(ActionConfig a, string label, Action<string> openPage)
        {
            string type = (a.Type ?? "").Trim();
            try
            {
                switch (type.ToLowerInvariant())
                {
                    case "launch":
                        if (string.IsNullOrWhiteSpace(a.Target)) return $"'{label}' 버튼에 실행할 프로그램(target)이 없어요.";
                        Start(ExeResolver.Resolve(a.Target) ?? Environment.ExpandEnvironmentVariables(a.Target), a.Args);
                        Log.Write($"실행: {label} → {a.Target} {a.Args}");
                        return null;

                    case "openurl":
                        if (string.IsNullOrWhiteSpace(a.Url)) return $"'{label}' 버튼에 주소(url)가 없어요.";
                        if (string.Equals(a.Browser, "chrome", StringComparison.OrdinalIgnoreCase))
                            Start(ExeResolver.Resolve("chrome.exe") ?? "chrome.exe", Quote(a.Url));
                        else
                            Start(a.Url, null);
                        Log.Write($"주소 열기: {label} → {a.Url}");
                        return null;

                    case "openpath":
                        if (string.IsNullOrWhiteSpace(a.Path)) return $"'{label}' 버튼에 경로(path)가 없어요.";
                        string path = Environment.ExpandEnvironmentVariables(a.Path);
                        if (!File.Exists(path) && !Directory.Exists(path)) return $"경로를 찾지 못했어요: {path}";
                        Start(path, null);
                        Log.Write($"경로 열기: {label} → {path}");
                        return null;

                    case "hotkey":
                        if (string.IsNullOrWhiteSpace(a.Keys)) return $"'{label}' 버튼에 단축키(keys)가 없어요.";
                        string? keyError = Hotkey.Send(a.Keys);
                        if (keyError != null) return keyError;
                        Log.Write($"단축키: {label} → {a.Keys}");
                        return null;

                    case "openpage":
                        if (string.IsNullOrWhiteSpace(a.Page)) return $"'{label}' 버튼에 페이지(page)가 없어요.";
                        openPage(a.Page);
                        return null;

                    case "paste":
                        if (string.IsNullOrEmpty(a.Text)) return $"'{label}' 버튼에 붙여 넣을 글이 없어요.";
                        string? pasteError = TextPaste.Send(a.Text);
                        if (pasteError != null) return pasteError;
                        Log.Write($"글 붙여넣기: {label} ({a.Text.Length}자)");
                        return null;

                    case "window":
                        return WindowTools.MoveForeground(CurrentConfig?.Invoke(), a.Window ?? "toMonitor", a.Monitor);

                    case "tile":
                        Notify?.Invoke(WindowTools.Tile(CurrentConfig?.Invoke(), a.Monitor ?? 0));
                        return null;

                    case "layoutsave":
                    {
                        var cfg = CurrentConfig?.Invoke();
                        if (cfg == null || PersistConfig == null) return "설정을 읽지 못해서 배치를 저장할 수 없어요.";
                        string name = string.IsNullOrWhiteSpace(a.Layout) ? "배치 1" : a.Layout.Trim();
                        var layout = WindowTools.Capture(cfg, name);
                        var copy = ConfigStore.Clone(cfg);
                        copy.WindowLayouts.RemoveAll(x => x.Name == name);
                        copy.WindowLayouts.Add(layout);
                        PersistConfig(copy);
                        Log.Write($"창 배치 저장: {name} ({layout.Windows.Count}개)");
                        Notify?.Invoke($"'{name}' 배치에 창 {layout.Windows.Count}개의 자리를 저장했어요.");
                        return null;
                    }

                    case "layoutrestore":
                    {
                        var cfg = CurrentConfig?.Invoke();
                        string name = (a.Layout ?? "").Trim();
                        var layout = cfg?.WindowLayouts.Find(x => x.Name == name);
                        if (layout == null) return $"'{name}' 배치가 아직 없어요. 먼저 '창 배치 저장' 버튼으로 저장해 주세요.";
                        _ = RestoreLayoutAsync(cfg, layout, a.LaunchMissing ?? false);
                        return null;
                    }

                    case "pinwindow":
                    {
                        var cfg = CurrentConfig?.Invoke();
                        if (cfg == null || PersistConfig == null) return "설정을 읽지 못해서 창을 고정할 수 없어요.";
                        Notify?.Invoke(WindowTools.TogglePin(cfg, PersistConfig));
                        return null;
                    }

                    case "audio":
                        Notify?.Invoke(Audio.Run(a.Audio));
                        AudioChanged?.Invoke();
                        return null;

                    case "multi":
                        var steps = (a.Steps ?? new List<ActionConfig>()).FindAll(x =>
                            Array.Exists(StepTypes, t => string.Equals(t, x.Type, StringComparison.OrdinalIgnoreCase)));
                        if (steps.Count == 0) return $"'{label}' 버튼에 실행할 동작이 없어요.";
                        Log.Write($"묶음 실행: {label} ({steps.Count}개)");
                        _ = RunStepsAsync(steps, label, openPage);
                        return null;

                    default:
                        return $"'{label}' 버튼의 동작 종류 '{a.Type}'는 아직 지원하지 않아요.";
                }
            }
            catch (Win32Exception ex)
            {
                Log.Write($"실행 실패: {label}: {ex.Message}");
                return $"'{label}'을(를) 실행하지 못했어요. 프로그램 위치를 확인해 주세요.";
            }
            catch (Exception ex)
            {
                Log.Write($"실행 실패: {label}: {ex}");
                return $"'{label}' 실행 중 오류: {ex.Message}";
            }
        }

        /// <summary>묶음 실행: 동작을 0.6초 간격으로 차례로 실행한다. 하나가 실패해도 나머지는 계속한다.</summary>
        private static async System.Threading.Tasks.Task RunStepsAsync(List<ActionConfig> steps, string label, Action<string> openPage)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (i > 0) await System.Threading.Tasks.Task.Delay(600);
                string? err = RunAction(steps[i], $"{label} {i + 1}번째", openPage);
                if (err != null) LateError?.Invoke(err);
            }
        }

        private static async System.Threading.Tasks.Task RestoreLayoutAsync(DeckConfig? cfg, WindowLayout layout, bool launch)
        {
            try
            {
                string msg = await WindowTools.RestoreAsync(cfg, layout, launch);
                Log.Write("창 배치 불러오기: " + msg);
                Notify?.Invoke(msg);
            }
            catch (Exception ex)
            {
                Log.Write("창 배치 불러오기 실패: " + ex);
                LateError?.Invoke("창 배치를 불러오지 못했어요.");
            }
        }

        private static void Start(string fileOrUrl, string? args)
        {
            var psi = new ProcessStartInfo(fileOrUrl) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
            Process.Start(psi);
        }

        private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
    }

    /// <summary>글을 쓰던 창에 붙여 넣는다. 클립보드에 잠깐 넣고 Ctrl+V를 보낸 뒤, 원래 클립보드로 되돌린다.
    /// 한글(IME)과 상관없이 들어가고, 한/글·엑셀·크롬 모두 Ctrl+V를 받는다.</summary>
    internal static class TextPaste
    {
        public static string? Send(string text)
        {
            text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            IDataObject? saved = Snapshot();
            if (!Retry(() => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true)))
                return "클립보드를 쓰지 못했어요. 잠시 뒤 다시 눌러 주세요.";

            string? err = Hotkey.Send("Ctrl+V");
            if (err != null) { Restore(saved, text); return err; }

            // 붙여 넣는 프로그램이 클립보드를 읽을 시간을 준 뒤 되돌린다.
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            timer.Tick += (_, _) => { timer.Stop(); Restore(saved, text); };
            timer.Start();
            return null;
        }

        /// <summary>지금 클립보드 내용을 형식별로 복사해 둔다. 읽지 못한 형식은 건너뛴다.</summary>
        private static IDataObject? Snapshot()
        {
            try
            {
                var src = Clipboard.GetDataObject();
                if (src == null) return null;
                var copy = new DataObject();
                int n = 0;
                foreach (var fmt in src.GetFormats(false))
                {
                    try
                    {
                        var data = src.GetData(fmt, false);
                        if (data != null) { copy.SetData(fmt, data, false); n++; }
                    }
                    catch { }
                }
                return n > 0 ? copy : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>그사이 사용자가 다른 것을 복사하지 않았을 때만 되돌린다.</summary>
        private static void Restore(IDataObject? saved, string text)
        {
            try
            {
                if (!Clipboard.ContainsText() || Clipboard.GetText() != text) return;
                if (saved == null) Retry(Clipboard.Clear);
                else if (!Retry(() => Clipboard.SetDataObject(saved, true))) Log.Write("클립보드를 되돌리지 못했어요.");
            }
            catch (Exception ex)
            {
                Log.Write("클립보드 되돌리기 실패: " + ex.GetType().Name);
            }
        }

        private static bool Retry(Action act)
        {
            for (int i = 0; i < 5; i++)
            {
                try { act(); return true; }
                catch (System.Runtime.InteropServices.COMException) { System.Threading.Thread.Sleep(40); }
                catch (System.Runtime.InteropServices.ExternalException) { System.Threading.Thread.Sleep(40); }
            }
            return false;
        }
    }

    /// <summary>"Ctrl+Shift+S" 같은 단축키를 지금 쓰는 창에 보낸다(skondeck 창은 포커스를 가져가지 않으므로).</summary>
    internal static class Hotkey
    {
        private static readonly HashSet<ushort> Extended = new() { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x6F, 0x90 };

        public static bool TryParse(string text, out List<ushort> mods, out ushort key)
        {
            mods = new List<ushort>();
            key = 0;
            foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                switch (raw.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods.Add(0x11); continue;
                    case "shift": mods.Add(0x10); continue;
                    case "alt": mods.Add(0x12); continue;
                    case "win": case "windows": mods.Add(0x5B); continue;
                }
                if (key != 0) return false;
                string t = raw;
                if (t.Length == 1 && char.IsDigit(t[0])) t = "D" + t;
                if (string.Equals(t, "Esc", StringComparison.OrdinalIgnoreCase)) t = "Escape";
                if (string.Equals(t, "Del", StringComparison.OrdinalIgnoreCase)) t = "Delete";
                if (!Enum.TryParse(t, true, out System.Windows.Input.Key k) || k == System.Windows.Input.Key.None) return false;
                key = (ushort)System.Windows.Input.KeyInterop.VirtualKeyFromKey(k);
            }
            return key != 0;
        }

        /// <summary>편집 화면에서 누른 키를 "Ctrl+Shift+S" 글자로 만든다.</summary>
        public static string? Format(System.Windows.Input.ModifierKeys mods, System.Windows.Input.Key key)
        {
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftShift
                or System.Windows.Input.Key.RightShift or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin or System.Windows.Input.Key.None)
                return null;
            var parts = new List<string>();
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift)) parts.Add("Shift");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt)) parts.Add("Alt");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Windows)) parts.Add("Win");
            string name = key.ToString();
            if (key >= System.Windows.Input.Key.D0 && key <= System.Windows.Input.Key.D9) name = name.Substring(1);
            if (key == System.Windows.Input.Key.Return) name = "Enter";
            if (key == System.Windows.Input.Key.Escape) name = "Esc";
            parts.Add(name);
            return string.Join("+", parts);
        }

        public static string? Send(string text)
        {
            if (!TryParse(text, out var mods, out var key)) return $"단축키 '{text}'를 이해하지 못했어요.";
            var list = new List<Native.INPUT>();
            foreach (var m in mods) list.Add(Key(m, false));
            list.Add(Key(key, false));
            list.Add(Key(key, true));
            for (int i = mods.Count - 1; i >= 0; i--) list.Add(Key(mods[i], true));
            uint sent = Native.SendInput((uint)list.Count, list.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
            return sent == list.Count ? null : "단축키를 보내지 못했어요. 관리자 권한으로 켠 프로그램에는 보낼 수 없어요.";
        }

        private static Native.INPUT Key(ushort vk, bool up)
        {
            uint flags = (up ? Native.KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? Native.KEYEVENTF_EXTENDEDKEY : 0);
            return new Native.INPUT { type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = flags } } };
        }
    }

    /// <summary>"chrome.exe", "Hwp.exe" 같은 이름을 실제 실행 파일 경로로 찾는다.</summary>
    internal static class ExeResolver
    {
        private static readonly Dictionary<string, string?> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static string? Resolve(string target)
        {
            if (Cache.TryGetValue(target, out var cached)) return cached;
            string? found = Find(target);
            Cache[target] = found;
            Log.Write($"경로 찾기: {target} → {found ?? "(못 찾음)"}");
            return found;
        }

        public static void ClearCache() => Cache.Clear();

        private static string? Find(string target)
        {
            string t = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
            if (Path.IsPathRooted(t)) return File.Exists(t) ? t : null;

            string name = t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : t + ".exe";

            // 1) 윈도우에 등록된 앱 경로(App Paths)
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                    if (key?.GetValue(null) is string p)
                    {
                        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
                        if (File.Exists(p)) return p;
                    }
                }
                catch
                {
                    // 레지스트리를 못 읽어도 다음 방법으로
                }
            }

            // 2) PATH
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    if (dir.Length == 0) continue;
                    string p = Path.Combine(dir.Trim(), name);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }

            // 3) 자주 쓰는 설치 위치
            var roots = new List<string>();
            foreach (var sf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
            {
                string r = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(r)) roots.Add(r);
            }

            string[] subdirs = name.ToLowerInvariant() switch
            {
                "chrome.exe" => new[] { @"Google\Chrome\Application" },
                "excel.exe" => new[] { @"Microsoft Office\root\Office16", @"Microsoft Office\Office16" },
                "hwp.exe" => new[] { "HNC" },
                _ => Array.Empty<string>(),
            };

            foreach (var r in roots)
            foreach (var sub in subdirs)
            {
                string dir = Path.Combine(r, sub);
                if (!Directory.Exists(dir)) continue;
                string direct = Path.Combine(dir, name);
                if (File.Exists(direct)) return direct;
                try
                {
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
                    foreach (var f in Directory.EnumerateFiles(dir, name, opts)) return f;
                }
                catch { }
            }
            return null;
        }
    }

    /// <summary>버튼 아이콘을 만든다.</summary>
    internal static class IconLoader
    {
        public static ImageSource? Load(ButtonConfig b)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(b.Icon))
                {
                    string p = ConfigStore.ResolveRelative(b.Icon);
                    if (!File.Exists(p)) return null;
                    if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        return FromExe(p);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(p);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }

                var a = b.Action;
                if (string.Equals(a.Type, "launch", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(a.Target))
                {
                    string? exe = ExeResolver.Resolve(a.Target);
                    if (exe != null && exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) exe = ShellLink.Read(exe).Exe;
                    return exe == null ? null : FromExe(exe);
                }
                if (string.Equals(a.Type, "openUrl", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.Browser, "chrome", StringComparison.OrdinalIgnoreCase))
                {
                    string? exe = ExeResolver.Resolve("chrome.exe");
                    return exe == null ? null : FromExe(exe);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"아이콘 실패: {b.Label}: {ex.Message}");
            }
            return null;
        }

        private static ImageSource? FromExe(string path)
        {
            var handles = new IntPtr[1];
            var ids = new uint[1];
            uint n = Native.PrivateExtractIcons(path, 0, 128, 128, handles, ids, 1, 0);
            if (n == 0 || n == 0xFFFFFFFF || handles[0] == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                Native.DestroyIcon(handles[0]);
            }
        }
    }
}
