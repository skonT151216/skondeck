using System;
using Microsoft.Win32;

namespace SkonDeck
{
    /// <summary>Windows를 켤 때 skondeck도 켜기: 이 사용자의 시작 프로그램(HKCU Run의 "skondeck")에 지금 실행 파일을 적는다.
    /// 설치 프로그램의 같은 선택 항목도 같은 이름을 쓰고, 자동 업데이트(조용한 설치)는 이 값을 건드리지 않는다.</summary>
    internal static class AutoStart
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "skondeck";

        public static bool IsOn
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(Key);
                    return k?.GetValue(Name) is string v && v.Trim().Length > 0;
                }
                catch { return false; }
            }
        }

        /// <summary>켜거나 끈다. 실패하면 이유 문장.</summary>
        public static string? Set(bool on)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key, true);
                if (on)
                {
                    string exe = Environment.ProcessPath ?? "";
                    if (exe.Length == 0) return "실행 파일 위치를 알 수 없어요.";
                    k.SetValue(Name, $"\"{exe}\"");
                }
                else if (k.GetValue(Name) != null) k.DeleteValue(Name, false);
                Log.Write("Windows 시작 때 켜기: " + (on ? "켬" : "끔"));
                return null;
            }
            catch (Exception ex)
            {
                Log.Write("Windows 시작 때 켜기 바꾸기 실패: " + ex.GetType().Name);
                return "바꾸지 못했어요: " + ex.Message;
            }
        }

        /// <summary>켜져 있는데 예전 자리를 가리키면 지금 실행 파일로 고친다(설치 위치가 바뀐 경우).</summary>
        public static void FixPath()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key, true);
                if (k?.GetValue(Name) is not string v || v.Trim().Length == 0) return;
                string exe = Environment.ProcessPath ?? "";
                if (exe.Length == 0) return;
                string want = $"\"{exe}\"";
                if (!string.Equals(v.Trim(), want, StringComparison.OrdinalIgnoreCase) && !exe.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase)
                    && exe.EndsWith("skondeck.exe", StringComparison.OrdinalIgnoreCase) && exe.Contains(@"\Programs\skondeck\", StringComparison.OrdinalIgnoreCase))
                {
                    k.SetValue(Name, want);
                    Log.Write("Windows 시작 때 켜기: 실행 파일 위치를 고침");
                }
            }
            catch { }
        }
    }
}
