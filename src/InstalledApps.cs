using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SkonDeck
{
    /// <summary>시작 메뉴·바탕 화면에 있는 프로그램 바로 가기를 모아 "설치된 프로그램" 목록을 만든다.</summary>
    internal static class InstalledApps
    {
        internal sealed record App(string Name, string Shortcut, string? Exe, string? Args, string Folder);

        private static readonly string[] Skip =
        {
            "uninstall", "제거", "삭제", "readme", "read me", "도움말", "help", "license", "라이선스", "release notes",
            "웹 사이트", "website", "홈페이지", "설명서", "manual", "documentation", "업데이트 확인", "repair", "복구",
        };

        public static List<App> List()
        {
            var roots = new List<string>();
            void Add(Environment.SpecialFolder f, string sub = "")
            {
                try { string p = Path.Combine(Environment.GetFolderPath(f), sub); if (Directory.Exists(p)) roots.Add(p); } catch { }
            }
            Add(Environment.SpecialFolder.CommonStartMenu, "Programs");
            Add(Environment.SpecialFolder.StartMenu, "Programs");
            Add(Environment.SpecialFolder.CommonDesktopDirectory);
            Add(Environment.SpecialFolder.DesktopDirectory);

            var byName = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }); }
                catch { continue; }
                foreach (var f in files)
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    string low = name.ToLowerInvariant();
                    if (Skip.Any(s => low.Contains(s))) continue;
                    if (byName.ContainsKey(name)) continue;
                    var (exe, args) = ShellLink.Read(f);
                    // 바로 가기가 웹 주소나 폴더를 가리키면 프로그램이 아니므로 뺀다
                    if (exe != null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string folder = Path.GetDirectoryName(Path.GetRelativePath(root, f)) ?? "";
                    byName[name] = new App(name, f, exe, args, folder);
                }
            }
            return byName.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    /// <summary>.lnk 바로 가기가 가리키는 프로그램과 옵션을 읽는다. 읽지 못하면 (null, null).</summary>
    internal static class ShellLink
    {
        public static (string? Exe, string? Args) Read(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new CShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string path = Environment.ExpandEnvironmentVariables(sb.ToString());
                var ab = new StringBuilder(2048);
                link.GetArguments(ab, ab.Capacity);
                string? args = string.IsNullOrWhiteSpace(ab.ToString()) ? null : ab.ToString();
                if (string.IsNullOrWhiteSpace(path)) return (null, null); // 앱 설치 관리자 방식 바로 가기: .lnk 그대로 실행
                // 윈도우 설치 관리자 캐시를 가리키면 진짜 프로그램이 아니므로 .lnk로 실행한다
                if (path.Contains(@"\Installer\", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return (null, null);
                return (path, args);
            }
            catch
            {
                return (null, null);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }
    }
}
