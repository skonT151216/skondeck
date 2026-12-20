using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using IcsCalendar = Ical.Net.Calendar;

namespace SkonDeck
{
    internal sealed record ScheduleItem(DateTime Date, TimeSpan? Start, string Title);

    /// <summary>
    /// 구글 캘린더의 "iCal 형식의 비공개 주소"에서 일정을 읽기 전용으로 받아 온다.
    /// 주소는 설정 파일에만 두고 기록(로그)에는 남기지 않는다.
    /// </summary>
    internal static class Schedule
    {
        private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8) })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };

        /// <summary>https 주소만 받는다. webcal:// 은 https:// 로 바꾼다. 잘못된 주소는 null.</summary>
        public static string? Normalize(string url)
        {
            url = url.Trim();
            if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(9);
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.ToString() : null;
        }

        /// <summary>모든 주소에서 달력을 받아 온다. 하나라도 실패하면 error에 짧은 이유(주소는 넣지 않음).</summary>
        public static async Task<(List<IcsCalendar> Calendars, string? Error)> FetchAsync(IEnumerable<string> urls, CancellationToken ct)
        {
            var list = new List<IcsCalendar>();
            string? error = null;
            int n = 0;
            foreach (var raw in urls)
            {
                n++;
                string? url = Normalize(raw);
                if (url == null) { error = $"{n}번째 주소가 https 주소가 아니에요."; continue; }
                try
                {
                    using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        Log.Write($"일정 불러오기 실패({n}번째 달력): HTTP {(int)resp.StatusCode}");
                        error = (int)resp.StatusCode == 404 ? $"{n}번째 주소를 찾을 수 없어요(재설정됐을 수 있어요)." : "일정을 불러오지 못했어요.";
                        continue;
                    }
                    string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var cal = IcsCalendar.Load(text);
                    if (cal != null) list.Add(cal);
                }
                catch (Exception ex)
                {
                    // 예외 메시지에 주소가 들어갈 수 있으니 종류만 남긴다
                    Log.Write($"일정 불러오기 실패({n}번째 달력): {ex.GetType().Name}");
                    error = "일정을 불러오지 못했어요.";
                }
            }
            return (list, error);
        }

        /// <summary>[from, to) 기간의 일정을 날짜별로 모은다. 종일 일정은 걸친 날마다 넣는다.</summary>
        public static Dictionary<DateTime, List<ScheduleItem>> Occurrences(IEnumerable<IcsCalendar> calendars, DateTime from, DateTime to)
        {
            var map = new Dictionary<DateTime, List<ScheduleItem>>();
            void Add(ScheduleItem it)
            {
                if (it.Date < from.Date || it.Date >= to.Date) return;
                if (!map.TryGetValue(it.Date, out var l)) map[it.Date] = l = new List<ScheduleItem>();
                l.Add(it);
            }

            // 종일 일정이 기간 앞에서 시작해 걸쳐 있을 수 있어 조금 앞에서부터 본다
            var start = new CalDateTime(from.AddDays(-31).Year, from.AddDays(-31).Month, from.AddDays(-31).Day);
            foreach (var cal in calendars)
            {
                try
                {
                    int guard = 0;
                    foreach (var o in cal.GetOccurrences<CalendarEvent>(start, null))
                    {
                        if (++guard > 5000) break;
                        var s = o.Period.StartTime;
                        if (s == null) continue;
                        string title = (o.Source as CalendarEvent)?.Summary?.Trim() ?? "";
                        if (title.Length == 0) title = "(제목 없음)";

                        if (s.HasTime)
                        {
                            var local = s.AsUtc.ToLocalTime();
                            if (local >= to) break;
                            Add(new ScheduleItem(local.Date, local.TimeOfDay, title));
                        }
                        else
                        {
                            var d = s.Date.ToDateTime(TimeOnly.MinValue);
                            if (d >= to) break;
                            var end = o.Period.EffectiveEndTime;
                            var last = end != null && !end.HasTime ? end.Date.ToDateTime(TimeOnly.MinValue) : d.AddDays(1);
                            if (last <= d) last = d.AddDays(1);
                            for (var day = d; day < last && day < to; day = day.AddDays(1)) Add(new ScheduleItem(day, null, title));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("일정 계산 실패: " + ex.GetType().Name);
                }
            }

            foreach (var l in map.Values)
                l.Sort((a, b) => (a.Start ?? TimeSpan.MinValue).CompareTo(b.Start ?? TimeSpan.MinValue));
            return map;
        }
    }
}
