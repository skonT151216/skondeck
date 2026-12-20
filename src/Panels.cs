using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SkonDeck
{
    internal static class Bars
    {
        public static Brush Frozen(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static readonly Brush Main = Frozen("#F2F3F5");
        public static readonly Brush Quiet = Frozen("#9AA0AA");
        public static readonly Brush Track = Frozen("#2E333D");
        public static readonly Brush CardBg = Frozen("#252932");

        /// <summary>0~1 사이 값을 막대로 그린다.</summary>
        public static Grid Bar(double fraction, Brush color, double height = 10)
        {
            double pct = Math.Clamp(fraction, 0, 1) * 100;
            var bar = new Grid { Height = height };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pct, 0.001), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - pct, 0.001), GridUnitType.Star) });
            var track = new Border { Background = Track, CornerRadius = new CornerRadius(height / 2) };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            if (pct > 0) bar.Children.Add(new Border { Background = color, CornerRadius = new CornerRadius(height / 2) });
            return bar;
        }
    }

    /// <summary>왼쪽 시계 아래의 교시 타이머.</summary>
    internal sealed class BellView
    {
        private static readonly Brush Accent = Bars.Frozen("#8FC7FF");
        public Border Root { get; }
        private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Bars.Main, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _detail = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Accent };
        private readonly Border _barHost = new() { Margin = new Thickness(0, 8, 0, 0) };

        public BellView()
        {
            var top = new DockPanel();
            DockPanel.SetDock(_detail, Dock.Right);
            _detail.Margin = new Thickness(12, 0, 0, 0);
            top.Children.Add(_detail);
            top.Children.Add(_title);
            Root = new Border
            {
                Background = Bars.CardBg, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 10, 16, 12),
                Margin = new Thickness(0, 14, 0, 0),
                Child = new StackPanel { Children = { top, _barHost } },
            };
        }

        public void Show(BellState? s)
        {
            if (s == null) { Root.Visibility = Visibility.Collapsed; return; }
            Root.Visibility = Visibility.Visible;
            _title.Text = s.Title;
            _detail.Text = s.Detail;
            _detail.Foreground = s.Active ? Accent : Bars.Quiet;
            _barHost.Child = s.Active ? Bars.Bar(s.Progress, Accent, 8) : null;
            _barHost.Visibility = s.Active ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>오른쪽 사용량 위의 시스템 정보 칸.</summary>
    internal sealed class SystemCard
    {
        private static readonly Brush Cpu = Bars.Frozen("#7FD18B");
        private static readonly Brush Mem = Bars.Frozen("#C58BE8");
        private static readonly Brush Net = Bars.Frozen("#5BC8C8");
        public Border Root { get; }
        private readonly StackPanel _body = new();
        private double _netPeak = 1_250_000; // 10 Mbps에서 시작해 가장 빨랐던 값에 맞춘다

        public SystemCard()
        {
            Root = new Border
            {
                Background = Bars.CardBg, CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 12, 18, 14),
                Margin = new Thickness(0, 16, 0, 0), Child = _body,
            };
        }

        public void Show(SystemStats s)
        {
            _body.Children.Clear();
            Row("CPU", $"{s.Cpu:0}%", s.Cpu / 100, Cpu);
            Row("메모리", $"{s.MemPercent:0}%  ({s.MemUsedGb:0.0}/{s.MemTotalGb:0} GB)", s.MemPercent / 100, Mem);
            double now = Math.Max(s.DownBps, s.UpBps);
            _netPeak = Math.Max(_netPeak * 0.995, Math.Max(now, 125_000));
            Row("네트워크", $"↓ {SystemStats.Speed(s.DownBps)}  ↑ {SystemStats.Speed(s.UpBps)}", s.DownBps / _netPeak, Net);
        }

        private void Row(string label, string value, double fraction, Brush color)
        {
            var top = new DockPanel { Margin = new Thickness(0, _body.Children.Count == 0 ? 0 : 8, 0, 4) };
            var v = new TextBlock { Text = value, FontSize = 16, Foreground = Bars.Main };
            DockPanel.SetDock(v, Dock.Right);
            top.Children.Add(v);
            top.Children.Add(new TextBlock { Text = label, FontSize = 16, Foreground = Bars.Quiet });
            _body.Children.Add(top);
            _body.Children.Add(Bars.Bar(fraction, color, 8));
        }
    }
}

namespace SkonDeck
{
    /// <summary>skondeck 아이콘(app.ico, 프로그램 안에 넣어 둠).</summary>
    internal static class AppIcon
    {
        private static System.IO.Stream? Open() =>
            typeof(AppIcon).Assembly.GetManifestResourceStream("skondeck.app.ico");

        /// <summary>알림 영역용. 화면 배율에 맞는 크기를 고른다.</summary>
        public static System.Drawing.Icon Tray()
        {
            try
            {
                using var s = Open();
                if (s != null) return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }

        private static System.Windows.Media.ImageSource? _window;

        /// <summary>WPF 창(편집·업데이트) 제목 표시줄용.</summary>
        public static System.Windows.Media.ImageSource? Window()
        {
            if (_window != null) return _window;
            try
            {
                using var s = Open();
                if (s == null) return null;
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                frame.Freeze();
                _window = frame;
            }
            catch { }
            return _window;
        }
    }
}
