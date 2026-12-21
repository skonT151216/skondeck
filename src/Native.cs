using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SkonDeck
{
    /// <summary>윈도우 API 호출 모음.</summary>
    internal static class Native
    {
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;

        public const int WM_DISPLAYCHANGE = 0x007E;
        public const int WM_DPICHANGED = 0x02E0;

        public const int WM_POINTERUPDATE = 0x0245;
        public const int WM_POINTERDOWN = 0x0246;
        public const int WM_POINTERUP = 0x0247;
        public const int WM_POINTERENTER = 0x0249;
        public const int WM_POINTERLEAVE = 0x024A;
        public const int WM_POINTERACTIVATE = 0x024B;
        public const int WM_POINTERCAPTURECHANGED = 0x024C;
        public const int WM_POINTERWHEEL = 0x024E;
        public const int WM_POINTERHWHEEL = 0x024F;
        public const int PA_NOACTIVATE = 3;

        public const uint PT_MOUSE = 4;

        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOOLWINDOW = 0x00000080L;
        public const long WS_EX_APPWINDOW = 0x00040000L;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetPointerType(uint pointerId, out uint pointerType);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint PrivateExtractIcons(string file, int iconIndex, int cx, int cy,
            IntPtr[] icons, uint[] iconIds, uint count, uint flags);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        // ── 키 입력 보내기(단축키 버튼) ──
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion U; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);

        public static uint PointerId(IntPtr wParam) => (uint)(wParam.ToInt64() & 0xFFFF);
        public static int LowX(IntPtr lParam) => (short)(lParam.ToInt64() & 0xFFFF);
        public static int HighY(IntPtr lParam) => (short)((lParam.ToInt64() >> 16) & 0xFFFF);
    }

    /// <summary>앱바(작업 표시줄처럼 화면 한쪽을 차지하는 창) 등록.</summary>
    internal static class AppBar
    {
        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
        public const uint ABE_TOP = 1, ABE_BOTTOM = 3;
        public const long ABN_POSCHANGED = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public Native.RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string name);
    }

    /// <summary>연결된 모니터 하나의 정보(실제 픽셀 단위).</summary>
    internal sealed record MonitorInfo(int Index, string Device, Native.RECT Bounds, Native.RECT Work, bool IsPrimary)
    {
        public double Ratio => Bounds.Height == 0 ? 0 : Math.Max(Bounds.Width, Bounds.Height) / (double)Math.Min(Bounds.Width, Bounds.Height);
        /// <summary>모니터를 다시 알아보는 표시: 장치 이름|크기|위치. 켜지는 순서가 바뀌어도 같은 모니터를 찾는 데 쓴다.</summary>
        public string Key => $"{Device}|{Bounds.Width}x{Bounds.Height}|{Bounds.Left},{Bounds.Top}";
        public override string ToString() =>
            $"{Index}번 {Device} {Bounds.Width}x{Bounds.Height} 위치({Bounds.Left},{Bounds.Top}){(IsPrimary ? " 주 모니터" : "")}";
    }

    internal static class Monitors
    {
        public static List<MonitorInfo> All()
        {
            var list = new List<MonitorInfo>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>(), szDevice = "" };
                if (Native.GetMonitorInfo(h, ref mi))
                    list.Add(new MonitorInfo(list.Count + 1, mi.szDevice, mi.rcMonitor, mi.rcWork, (mi.dwFlags & 1) != 0));
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>
        /// 설정의 monitor 값으로 엣지 화면을 고른다.
        /// "auto": 가로세로 비율이 3 이상인(2560x720 같은) 화면, 주 모니터가 아닌 것을 먼저.
        /// "2" 같은 숫자: 위 목록의 순번. "\\.\DISPLAY2" 같은 장치 이름도 된다.
        /// </summary>
        public static MonitorInfo? Pick(List<MonitorInfo> all, DisplayConfig? d) => Pick(all, d?.Monitor, d?.MonitorKey);

        /// <summary>
        /// 화면이 꺼졌다 켜지면 윈도우가 모니터 순번을 바꿔 매길 때가 있다. 그래서 고를 때 적어 둔 표시(key)로 먼저 찾고,
        /// 표시가 있는데 맞는 모니터가 없으면(아직 안 켜졌거나 다른 순서) 크기가 같은 경우에만 순번을 믿는다.
        /// </summary>
        public static MonitorInfo? Pick(List<MonitorInfo> all, string? setting, string? key)
        {
            setting = (setting ?? "auto").Trim();
            if (!string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(key))
            {
                var parts = key.Split('|');
                string dev = parts.Length > 0 ? parts[0] : "", size = parts.Length > 1 ? parts[1] : "", pos = parts.Length > 2 ? parts[2] : "";
                string Size(MonitorInfo m) => $"{m.Bounds.Width}x{m.Bounds.Height}";
                string Pos(MonitorInfo m) => $"{m.Bounds.Left},{m.Bounds.Top}";
                bool Dev(MonitorInfo m) => string.Equals(m.Device, dev, StringComparison.OrdinalIgnoreCase);
                var hit = all.Find(m => Dev(m) && Size(m) == size && Pos(m) == pos)
                       ?? all.Find(m => Size(m) == size && Pos(m) == pos)
                       ?? all.Find(m => Dev(m) && Size(m) == size)
                       ?? all.Find(m => Dev(m));
                if (hit != null) return hit;
                var byNumber = Pick(all, setting, null);
                return byNumber != null && Size(byNumber) == size ? byNumber : null;
            }
            if (!string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(setting, out int n))
                    return all.Find(m => m.Index == n);
                return all.Find(m => string.Equals(m.Device, setting, StringComparison.OrdinalIgnoreCase));
            }

            MonitorInfo? best = null;
            foreach (var m in all)
            {
                if (m.Ratio < 3.0) continue;
                if (best == null || (best.IsPrimary && !m.IsPrimary)) best = m;
            }
            return best;
        }
    }
}
