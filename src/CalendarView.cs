using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SkonDeck
{
    /// <summary>버튼판의 달력 칸. 오늘 표시, 토요일 파란색, 일요일·공휴일 빨간색, 이전·다음 달 넘기기.</summary>
    internal static class CalendarView
    {
        private static readonly Brush Main = B("#F2F3F5");
        private static readonly Brush Quiet = B("#9AA0AA");
        private static readonly Brush Red = B("#FF7B7B");
        private static readonly Brush Blue = B("#7DB2FF");
        private static readonly Brush TodayBg = B("#4A6FA5");
        private static readonly Brush NavBg = B("#2A2E38");
        private static readonly Brush Dot = B("#8FC7FF");
        private static readonly string[] WeekNames = { "일", "월", "화", "수", "목", "금", "토" };

        /// <summary>
        /// 달력을 만든다. 넘기기 버튼은 Tag "cal:prev", "cal:next", 제목은 "cal:today"인 Border라서
        /// 버튼판의 터치·마우스 처리가 그대로 누름을 받는다.
        /// </summary>
        public static UIElement Build(DateTime month, DateTime today, DateTime selected, IEnumerable<string>? extraHolidays,
            Dictionary<DateTime, List<ScheduleItem>>? events, bool connected, string? scheduleError, Action<Border> hookMouse)
        {
            var first = new DateTime(month.Year, month.Month, 1);
            var holidays = KoreanHolidays.ForYear(first.Year, extraHolidays);

            var root = new StackPanel { Width = 420, HorizontalAlignment = HorizontalAlignment.Center };

            // 제목 줄: ◀  2026년 12월  ▶
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var prev = Nav("\uE76B", "cal:prev", hookMouse);
            var next = Nav("\uE76C", "cal:next", hookMouse);
            var title = new Border
            {
                Tag = "cal:today", Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = $"{first.Year}년 {first.Month}월", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Main, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            hookMouse(title);
            Grid.SetColumn(title, 1); Grid.SetColumn(next, 2);
            header.Children.Add(prev); header.Children.Add(title); header.Children.Add(next);
            root.Children.Add(header);

            // 요일 + 날짜
            int lead = (int)first.DayOfWeek;
            int daysIn = DateTime.DaysInMonth(first.Year, first.Month);
            int rows = (lead + daysIn + 6) / 7;
            var grid = new UniformGrid { Columns = 7, Rows = rows + 1 };
            for (int i = 0; i < 7; i++)
                grid.Children.Add(new TextBlock { Text = WeekNames[i], FontSize = 15, Foreground = i == 0 ? Red : i == 6 ? Blue : Quiet, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
            for (int i = 0; i < lead; i++) grid.Children.Add(new Border());
            for (int d = 1; d <= daysIn; d++)
            {
                var date = new DateTime(first.Year, first.Month, d);
                bool holiday = holidays.ContainsKey(date);
                Brush fg = date.DayOfWeek == DayOfWeek.Sunday || holiday ? Red : date.DayOfWeek == DayOfWeek.Saturday ? Blue : Main;
                bool isToday = date == today.Date;
                bool isSel = date == selected.Date && !isToday && connected;
                bool has = events != null && events.ContainsKey(date);
                var num = new TextBlock
                {
                    Text = d.ToString(), FontSize = 18, FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isToday ? Main : fg, HorizontalAlignment = HorizontalAlignment.Center,
                };
                var cellStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                cellStack.Children.Add(num);
                cellStack.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 6, Height = 6, Margin = new Thickness(0, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
                    Fill = has ? (isToday ? Main : Dot) : Brushes.Transparent,
                });
                var cell = new Border
                {
                    Width = 44, Height = 42, CornerRadius = new CornerRadius(12), Margin = new Thickness(1),
                    Background = isToday ? TodayBg : Brushes.Transparent,
                    BorderBrush = isSel ? Dot : Brushes.Transparent, BorderThickness = new Thickness(isSel ? 2 : 0),
                    Tag = "cal:day:" + date.ToString("yyyy-MM-dd"), Cursor = Cursors.Hand,
                    Child = cellStack,
                };
                hookMouse(cell);
                grid.Children.Add(cell);
            }
            root.Children.Add(grid);

            // 고른 날의 일정(구글 캘린더를 연결했을 때만)
            if (connected)
            {
                var box = new StackPanel { Margin = new Thickness(4, 10, 4, 0) };
                var sel = selected.Date;
                string head = sel.ToString("M월 d일 (ddd)", new System.Globalization.CultureInfo("ko-KR"));
                if (holidays.TryGetValue(sel, out var hname)) head += " · " + hname;
                box.Children.Add(new TextBlock { Text = head, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Main, Margin = new Thickness(0, 0, 0, 4) });
                var items = events != null && events.TryGetValue(sel, out var l) ? l : new List<ScheduleItem>();
                if (items.Count == 0)
                {
                    box.Children.Add(new TextBlock { Text = scheduleError ?? (events == null ? "일정을 불러오는 중…" : "일정이 없어요"), FontSize = 15, Foreground = Quiet });
                }
                else
                {
                    foreach (var it in items.Take(4))
                    {
                        string when = it.Start is { } t ? DateTime.Today.Add(t).ToString("tt h:mm", new System.Globalization.CultureInfo("ko-KR")) : "종일";
                        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                        var w = new TextBlock { Text = when, FontSize = 15, Foreground = Dot, Width = 86 };
                        DockPanel.SetDock(w, Dock.Left);
                        row.Children.Add(w);
                        row.Children.Add(new TextBlock { Text = it.Title, FontSize = 15, Foreground = Main, TextTrimming = TextTrimming.CharacterEllipsis });
                        box.Children.Add(row);
                    }
                    if (items.Count > 4) box.Children.Add(new TextBlock { Text = $"외 {items.Count - 4}개", FontSize = 14, Foreground = Quiet });
                }
                root.Children.Add(box);
            }

            // 이 달의 공휴일 이름
            var names = holidays.Where(h => h.Key.Year == first.Year && h.Key.Month == first.Month).OrderBy(h => h.Key)
                .Select(h => $"{h.Key.Day}일 {h.Value}").ToList();
            root.Children.Add(new TextBlock
            {
                Text = names.Count == 0 ? "이 달은 공휴일이 없어요" : string.Join(", ", names),
                FontSize = 14, Foreground = names.Count == 0 ? Quiet : Red, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 8, 4, 0), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
            });
            return root;
        }

        private static Border Nav(string glyph, string tag, Action<Border> hookMouse)
        {
            var b = new Border
            {
                Tag = tag, Width = 46, Height = 40, CornerRadius = new CornerRadius(10), Background = NavBg, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18, Foreground = Main, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            hookMouse(b);
            return b;
        }

        private static SolidColorBrush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}
