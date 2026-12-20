using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkonDeck
{
    /// <summary>창 정리에 쓰는 모니터 번호를 각 모니터 가운데에 3초 동안 크게 띄운다.</summary>
    internal static class MonitorBadges
    {
        public static void Show(DeckConfig? cfg)
        {
            var mons = WindowTools.UserMonitors(cfg);
            var windows = new List<Window>();
            for (int i = 0; i < mons.Count; i++)
            {
                var m = mons[i];
                var w = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                    Topmost = true, Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x27)),
                    Width = 300, Height = 220, Left = 0, Top = 0,
                    Content = new Viewbox
                    {
                        Margin = new Thickness(16),
                        Child = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = $"{i + 1}번", FontSize = 96, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                                new TextBlock { Text = $"{m.Bounds.Width}x{m.Bounds.Height}{(m.IsPrimary ? " · 주 모니터" : "")}", FontSize = 26, Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAA)), HorizontalAlignment = HorizontalAlignment.Center },
                            },
                        },
                    },
                };
                int pw = Math.Min(420, m.Bounds.Width / 3), ph = pw * 3 / 4;
                w.SourceInitialized += (_, _) =>
                {
                    var h = new WindowInteropHelper(w).Handle;
                    Native.SetWindowPos(h, Native.HWND_TOPMOST, m.Bounds.Left + (m.Bounds.Width - pw) / 2, m.Bounds.Top + (m.Bounds.Height - ph) / 2,
                        pw, ph, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                };
                w.Show();
                windows.Add(w);
            }
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { t.Stop(); foreach (var w in windows) w.Close(); };
            t.Start();
        }
    }
}
