using System;
using System.Collections.Generic;
using System.Globalization;

namespace SkonDeck
{
    /// <summary>지금 시정표에서 어디쯤인지.</summary>
    internal sealed record BellState(string Title, string Detail, double Progress, bool Active);

    internal static class Bell
    {
        public static bool TryTime(string? text, out TimeSpan t)
        {
            t = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return TimeSpan.TryParseExact(text.Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out t)
                && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
        }

        /// <summary>오늘 요일에 맞는 시정표의 교시들(시각 순). 없으면 빈 목록.</summary>
        public static List<(string Name, TimeSpan Start, TimeSpan End)> Today(BellConfig cfg, DateTime now)
        {
            var list = new List<(string, TimeSpan, TimeSpan)>();
            int dow = (int)now.DayOfWeek;
            foreach (var set in cfg.Sets)
            {
                if (!set.Days.Contains(dow)) continue;
                foreach (var p in set.Periods)
                    if (TryTime(p.Start, out var s) && TryTime(p.End, out var e) && e > s)
                        list.Add((string.IsNullOrWhiteSpace(p.Name) ? "수업" : p.Name.Trim(), s, e));
                break;
            }
            list.Sort((a, b) => a.Item2.CompareTo(b.Item2));
            return list;
        }

        /// <summary>교시 타이머에 보일 내용. holidayName이 있으면 쉬는 날로 본다.</summary>
        public static BellState? State(BellConfig cfg, DateTime now, string? holidayName)
        {
            if (!cfg.Enabled) return null;
            var periods = Today(cfg, now);
            if (holidayName != null) return new BellState("오늘은 쉬는 날", holidayName, 0, false);
            if (periods.Count == 0) return new BellState("오늘은 수업 없음", "", 0, false);

            var t = now.TimeOfDay;
            for (int i = 0; i < periods.Count; i++)
            {
                var (name, s, e) = periods[i];
                if (t < s)
                {
                    var prevEnd = i == 0 ? TimeSpan.Zero : periods[i - 1].End;
                    double prog = i == 0 ? 0 : (t - prevEnd).TotalSeconds / Math.Max(1, (s - prevEnd).TotalSeconds);
                    string title = i == 0 ? "수업 전" : "쉬는 시간";
                    return new BellState(title, $"{name}까지 {Minutes(s - t)}", Math.Clamp(prog, 0, 1), i != 0);
                }
                if (t < e)
                {
                    double prog = (t - s).TotalSeconds / (e - s).TotalSeconds;
                    // 조회·점심처럼 수업이 아닌 시간에는 다음 교시까지 남은 시간을 보여 준다
                    if (!IsClass(name) && i + 1 < periods.Count)
                    {
                        var (nextName, nextStart, _) = periods[i + 1];
                        return new BellState($"{name} · {Clock(s)}~{Clock(e)}", $"{nextName}까지 {Minutes(nextStart - t)}", Math.Clamp(prog, 0, 1), true);
                    }
                    return new BellState($"{name} · {Clock(s)}~{Clock(e)}", $"종까지 {Minutes(e - t)}", Math.Clamp(prog, 0, 1), true);
                }
            }
            return new BellState("오늘 수업 끝", $"마지막 {periods[^1].Name} {Clock(periods[^1].End)} 끝", 1, false);
        }

        /// <summary>자동 전환용: "class"(교시·수업 중), "break"(쉬는 시간·조회·점심), null(수업 전·후, 쉬는 날).</summary>
        public static string? Mode(BellConfig cfg, DateTime now, string? holidayName)
        {
            if (holidayName != null) return null;
            var periods = Today(cfg, now);
            if (periods.Count == 0) return null;
            var t = now.TimeOfDay;
            if (t < periods[0].Start || t >= periods[^1].End) return null;
            foreach (var (name, s, e) in periods)
                if (t >= s && t < e) return IsClass(name) ? "class" : "break";
            return "break";
        }

        private static bool IsClass(string name) => name.Contains("교시") || name.Contains("수업");

        private static string Minutes(TimeSpan left)
        {
            int m = (int)Math.Ceiling(left.TotalMinutes);
            return m >= 60 ? $"{m / 60}시간 {m % 60}분" : $"{m}분";
        }

        private static string Clock(TimeSpan t) => $"{t.Hours}:{t.Minutes:00}";
    }
}
