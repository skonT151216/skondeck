using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SkonDeck
{
    /// <summary>
    /// 한국 공휴일 계산. 양력 공휴일은 고정, 설날·추석·부처님오신날은 음력을 양력으로 바꿔 구한다.
    /// 대체공휴일 규칙(설날·추석: 일요일이나 다른 공휴일과 겹칠 때, 어린이날: 토·일·겹칠 때,
    /// 3·1절·광복절·개천절·한글날·부처님오신날·성탄절: 토·일·겹칠 때 다음 평일)을 따른다.
    /// 선거일·임시공휴일은 아래 표와 설정의 extraHolidays로 더한다.
    /// </summary>
    internal static class KoreanHolidays
    {
        private static readonly KoreanLunisolarCalendar Lunar = new();
        private static readonly Dictionary<int, Dictionary<DateTime, string>> Cache = new();

        /// <summary>정해진 날짜가 아닌 공휴일(선거일 등). 한국천문연구원 월력 자료 기준.</summary>
        private static readonly (string Date, string Name)[] Special =
        {
            ("2026-06-03", "지방선거"),
        };

        public static Dictionary<DateTime, string> ForYear(int year, IEnumerable<string>? extra = null)
        {
            if (!Cache.TryGetValue(year, out var map))
            {
                map = Compute(year);
                Cache[year] = map;
            }
            var result = new Dictionary<DateTime, string>(map);
            foreach (var s in extra ?? Array.Empty<string>())
            {
                // "2026-06-03" 또는 "2026-06-03 학교 재량휴업일"
                var parts = s.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0 && DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year == year)
                    result[d.Date] = parts.Length > 1 ? parts[1] : "휴일";
            }
            return result;
        }

        private static Dictionary<DateTime, string> Compute(int year)
        {
            // 날짜별로 겹친 공휴일을 모두 담는다(겹침 판단용)
            var days = new Dictionary<DateTime, List<string>>();
            void Add(DateTime d, string name)
            {
                if (!days.TryGetValue(d.Date, out var l)) days[d.Date] = l = new List<string>();
                l.Add(name);
            }

            Add(new DateTime(year, 1, 1), "신정");
            Add(new DateTime(year, 3, 1), "3·1절");
            Add(new DateTime(year, 5, 5), "어린이날");
            Add(new DateTime(year, 6, 6), "현충일");
            Add(new DateTime(year, 8, 15), "광복절");
            Add(new DateTime(year, 10, 3), "개천절");
            Add(new DateTime(year, 10, 9), "한글날");
            Add(new DateTime(year, 12, 25), "성탄절");

            DateTime? seol = FromLunar(year, 1, 1);
            DateTime? chuseok = FromLunar(year, 8, 15);
            DateTime? buddha = FromLunar(year, 4, 8);
            if (seol is { } s) { Add(s.AddDays(-1), "설날 연휴"); Add(s, "설날"); Add(s.AddDays(1), "설날 연휴"); }
            if (chuseok is { } c) { Add(c.AddDays(-1), "추석 연휴"); Add(c, "추석"); Add(c.AddDays(1), "추석 연휴"); }
            if (buddha is { } b) Add(b, "부처님오신날");
            // 섣달그믐이 전년도 12월 31일에 걸치는 해의 설날 연휴(다음 해 설날 전날)
            DateTime? nextSeol = FromLunar(year + 1, 1, 1);
            if (nextSeol is { } ns && ns.AddDays(-1).Year == year) Add(ns.AddDays(-1), "설날 연휴");

            foreach (var (date, name) in Special)
                if (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year == year) Add(d, name);

            var holidays = days.Keys.ToHashSet();
            var substitutes = new List<(DateTime, string)>();

            DateTime NextFree(DateTime from)
            {
                var d = from.AddDays(1);
                while (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday || holidays.Contains(d)) d = d.AddDays(1);
                holidays.Add(d);
                return d;
            }

            // 설날·추석: 연휴 중 일요일이 있거나 다른 공휴일과 겹치면 연휴 다음 첫 평일
            foreach (var center in new[] { seol, chuseok })
            {
                if (center is not { } ctr || ctr.Year != year) continue;
                var block = new[] { ctr.AddDays(-1), ctr, ctr.AddDays(1) };
                bool need = block.Any(d => d.DayOfWeek == DayOfWeek.Sunday || (days.TryGetValue(d, out var l) && l.Count > 1));
                if (need) substitutes.Add((NextFree(block[2]), "대체공휴일"));
            }

            // 토·일 또는 겹침이면 다음 평일
            var subbed = new HashSet<DateTime>();
            foreach (var (m, dd, name) in new[] { (5, 5, "어린이날"), (3, 1, "3·1절"), (8, 15, "광복절"), (10, 3, "개천절"), (10, 9, "한글날"), (12, 25, "성탄절") })
                Check(new DateTime(year, m, dd));
            if (buddha is { } bd && bd.Year == year) Check(bd);

            void Check(DateTime d)
            {
                if (!subbed.Add(d)) return; // 같은 날 겹친 공휴일은 대체공휴일 하루만
                bool weekend = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                bool overlap = days.TryGetValue(d, out var l) && l.Count > 1;
                if (weekend || overlap) substitutes.Add((NextFree(d), "대체공휴일"));
            }

            var map = new Dictionary<DateTime, string>();
            foreach (var kv in days)
                if (kv.Key.Year == year) map[kv.Key] = string.Join("·", kv.Value.Distinct());
            foreach (var (d, name) in substitutes)
                if (d.Year == year && !map.ContainsKey(d)) map[d] = name;
            return map;
        }

        /// <summary>음력(윤달 아님) 날짜를 양력으로 바꾼다.</summary>
        private static DateTime? FromLunar(int year, int month, int day)
        {
            try
            {
                int leap = Lunar.GetLeapMonth(year);
                int m = leap > 0 && month >= leap ? month + 1 : month;
                return Lunar.ToDateTime(year, m, day, 0, 0, 0, 0).Date;
            }
            catch
            {
                return null;
            }
        }
    }
}
