using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace SkonDeck
{
    /// <summary>CPU·메모리·네트워크 사용량. 2초마다 Sample()을 부르면 직전 값과 비교해 계산한다.</summary>
    internal sealed class SystemStats
    {
        public double Cpu { get; private set; }          // 0~100
        public double MemPercent { get; private set; }   // 0~100
        public double MemUsedGb { get; private set; }
        public double MemTotalGb { get; private set; }
        public double DownBps { get; private set; }      // 바이트/초
        public double UpBps { get; private set; }

        private ulong _idle, _kernel, _user;
        private long _rx, _tx;
        private DateTime _netAt;

        public void Sample()
        {
            try
            {
                if (GetSystemTimes(out var idle, out var kernel, out var user))
                {
                    ulong i = idle.Value, k = kernel.Value, u = user.Value;
                    if (_kernel != 0)
                    {
                        ulong di = i - _idle, total = (k - _kernel) + (u - _user); // kernel에는 idle이 들어 있다
                        Cpu = total == 0 ? 0 : Math.Clamp(100.0 * (total - di) / total, 0, 100);
                    }
                    _idle = i; _kernel = k; _user = u;
                }
            }
            catch { }

            try
            {
                var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref ms))
                {
                    MemTotalGb = ms.ullTotalPhys / 1073741824.0;
                    MemUsedGb = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
                    MemPercent = ms.dwMemoryLoad;
                }
            }
            catch { }

            try
            {
                long rx = 0, tx = 0;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var st = ni.GetIPStatistics();
                    rx += st.BytesReceived; tx += st.BytesSent;
                }
                var now = DateTime.UtcNow;
                if (_netAt != default)
                {
                    double sec = Math.Max(0.5, (now - _netAt).TotalSeconds);
                    DownBps = Math.Max(0, (rx - _rx) / sec);
                    UpBps = Math.Max(0, (tx - _tx) / sec);
                }
                _rx = rx; _tx = tx; _netAt = now;
            }
            catch { }
        }

        public static string Speed(double bps)
        {
            double mbit = bps * 8 / 1_000_000;
            return mbit >= 10 ? $"{mbit:0} Mbps" : mbit >= 0.1 ? $"{mbit:0.0} Mbps" : $"{bps * 8 / 1000:0} kbps";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME64 { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME64 idle, out FILETIME64 kernel, out FILETIME64 user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);
    }
}
