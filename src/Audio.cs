using System;
using System.Runtime.InteropServices;

namespace SkonDeck
{
    /// <summary>윈도우 기본 스피커·마이크의 소리 크기와 음소거(Core Audio). 실패하면 이유 문장을 돌려준다.</summary>
    internal static class Audio
    {
        private const int eRender = 0, eCapture = 1;
        private const int eConsole = 0, eCommunications = 2;

        /// <summary>op: volUp, volDown, mute(스피커 켜고 끄기), micMute(마이크 켜고 끄기). 결과 문장.</summary>
        public static string Run(string? op)
        {
            try
            {
                switch ((op ?? "").ToLowerInvariant())
                {
                    case "volup":
                    case "voldown":
                    {
                        var v = Endpoint(eRender, eConsole);
                        if (v == null) return "스피커를 찾지 못했어요.";
                        var ctx = Guid.Empty;
                        v.GetMasterVolumeLevelScalar(out float now);
                        float next = Math.Clamp(now + (op!.Equals("volUp", StringComparison.OrdinalIgnoreCase) ? 0.05f : -0.05f), 0f, 1f);
                        v.SetMasterVolumeLevelScalar(next, ref ctx);
                        v.SetMute(false, ref ctx);
                        return $"소리 {Math.Round(next * 100)}%";
                    }
                    case "mute":
                    {
                        var v = Endpoint(eRender, eConsole);
                        if (v == null) return "스피커를 찾지 못했어요.";
                        var ctx = Guid.Empty;
                        v.GetMute(out bool m);
                        v.SetMute(!m, ref ctx);
                        return !m ? "소리를 껐어요." : "소리를 켰어요.";
                    }
                    case "micmute":
                    {
                        var main = Endpoint(eCapture, eConsole);
                        if (main == null) return "마이크를 찾지 못했어요.";
                        var ctx = Guid.Empty;
                        main.GetMute(out bool m);
                        main.SetMute(!m, ref ctx);
                        // 화상 수업 프로그램이 쓰는 '통신용 기본 마이크'가 따로 있으면 같이 맞춘다
                        var comm = Endpoint(eCapture, eCommunications);
                        comm?.SetMute(!m, ref ctx);
                        return !m ? "마이크를 껐어요." : "마이크를 켰어요.";
                    }
                    default:
                        return $"소리 동작 '{op}'는 지원하지 않아요.";
                }
            }
            catch (Exception ex)
            {
                Log.Write("소리 조절 실패: " + ex.GetType().Name + " " + ex.Message);
                return "소리를 바꾸지 못했어요.";
            }
        }

        /// <summary>지금 음소거인지(버튼 색 표시용). 모르면 null.</summary>
        public static bool? IsMuted(bool mic)
        {
            try
            {
                var v = Endpoint(mic ? eCapture : eRender, eConsole);
                if (v == null) return null;
                v.GetMute(out bool m);
                return m;
            }
            catch
            {
                return null;
            }
        }

        private static IAudioEndpointVolume? Endpoint(int flow, int role)
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(flow, role, out var dev) != 0 || dev == null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var obj) != 0) return null;
            return obj as IAudioEndpointVolume;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? iface);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            [PreserveSig] int GetVolumeStepInfo(out uint step, out uint count);
            [PreserveSig] int VolumeStepUp(ref Guid ctx);
            [PreserveSig] int VolumeStepDown(ref Guid ctx);
            [PreserveSig] int QueryHardwareSupport(out uint mask);
            [PreserveSig] int GetVolumeRange(out float min, out float max, out float increment);
        }
    }
}
