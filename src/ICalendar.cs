using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace StatusBar
{
    // Reads meetings from the iCalendar format (RFC 5545), repeated ones included.
    class ICalendar
    {
        class Property
        {
            public string Name, Value;
            public Dictionary<string, string> Parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        class Block : List<Property>
        {
            public Property Find(string name) { return this.FirstOrDefault(p => p.Name == name); }
            public string Text(string name)
            {
                var property = Find(name);
                return property == null ? "" : Regex.Replace(property.Value, @"\\(.)", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? "\n" : m.Groups[1].Value, RegexOptions.Singleline).Trim();
            }
        }

        // A date without time, or a time of some zone.
        struct Moment
        {
            public DateTime Local;
            public TimeZoneInfo Zone;
            public bool DateOnly;
            public DateTime Utc { get { return DateOnly ? Local : TimeZoneInfo.ConvertTimeToUtc(Zone.IsInvalidTime(Local) ? Local.AddHours(1) : Local, Zone); } }
            public Moment At(DateTime local) { return new Moment { Local = local, Zone = Zone, DateOnly = DateOnly }; }
        }

        const int MaxSteps = 50000;

        readonly List<Block> events = new List<Block>();
        readonly Dictionary<string, TimeZoneInfo> zones = new Dictionary<string, TimeZoneInfo>();
        readonly string user;
        DateTime from, to;

        // user: the address whose refusals hide a meeting; may be null.
        public static List<Meeting> Read(string text, DateTime from, DateTime to, string user)
        {
            var calendar = new ICalendar(user) { from = from, to = to };
            calendar.Parse(text);
            return calendar.Meetings();
        }

        ICalendar(string address) { user = address; }

        void Parse(string text)
        {
            var open = new Stack<string>();
            Block block = null;
            string zone = null, offset = null;
            foreach (var line in Regex.Replace(text, "\r?\n[ \t]", "").Split('\n'))
            {
                var property = ParseLine(line.TrimEnd('\r'));
                if (property == null) continue;
                string value = property.Value.ToUpperInvariant();
                if (property.Name == "BEGIN")
                {
                    open.Push(value);
                    if (value == "VEVENT") block = new Block();
                    if (value == "VTIMEZONE") zone = offset = null;
                }
                else if (property.Name == "END")
                {
                    if (open.Count > 0) open.Pop();
                    if (value == "VEVENT" && block != null) { events.Add(block); block = null; }
                    if (value == "VTIMEZONE" && zone != null) zones[zone] = FindZone(zone) ?? FixedZone(zone, offset);
                }
                else if (open.Count > 0 && open.Peek() == "VEVENT" && block != null) block.Add(property);
                else if (property.Name == "TZID") zone = property.Value;
                else if (property.Name == "TZOFFSETTO" && open.Count > 0 && (open.Peek() == "STANDARD" || offset == null)) offset = property.Value;
            }
        }

        // NAME;PARAMETER="value":value
        static Property ParseLine(string line)
        {
            var match = Regex.Match(line, "^([A-Za-z0-9-]+)((?:;[^=;:]+=(?:\"[^\"]*\"|[^\";:,]*)(?:,(?:\"[^\"]*\"|[^\";:,]*))*)*):(.*)$", RegexOptions.Singleline);
            if (!match.Success) return null;
            var property = new Property { Name = match.Groups[1].Value.ToUpperInvariant(), Value = match.Groups[3].Value };
            foreach (Match p in Regex.Matches(match.Groups[2].Value, ";([^=;:]+)=((?:\"[^\"]*\"|[^\";:])*)")) property.Parameters[p.Groups[1].Value] = p.Groups[2].Value.Trim('"');
            return property;
        }

        // "Europe/Moscow", "Russian Standard Time" or "/some.site/2024a/Europe/Moscow".
        static TimeZoneInfo FindZone(string id)
        {
            var parts = id.Split('/');
            foreach (var name in new[] { id, parts.Length > 2 ? parts[parts.Length - 2] + "/" + parts[parts.Length - 1] : id })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(Native.WindowsZone(name) ?? name); }
                catch (TimeZoneNotFoundException) { }
                catch (InvalidTimeZoneException) { }
                catch (System.Security.SecurityException) { }
            }
            return null;
        }

        static TimeZoneInfo FixedZone(string id, string offset)
        {
            var match = Regex.Match(offset ?? "", @"^([+-])(\d\d)(\d\d)");
            if (!match.Success) return TimeZoneInfo.Local;
            var shift = new TimeSpan(int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), 0);
            return TimeZoneInfo.CreateCustomTimeZone("status-bar " + id, match.Groups[1].Value == "-" ? -shift : shift, id, id);
        }

        bool Read(Property property, string value, out Moment moment)
        {
            moment = new Moment();
            value = value.Trim();
            if (Regex.IsMatch(value, @"^\d{8}$"))
            {
                moment.DateOnly = true;
                return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out moment.Local);
            }
            moment.Zone = TimeZoneInfo.Local; // a time without a zone is the time of this PC
            string id;
            if (value.EndsWith("Z")) moment.Zone = TimeZoneInfo.Utc;
            else if (property.Parameters.TryGetValue("TZID", out id))
            {
                TimeZoneInfo zone;
                if (!zones.TryGetValue(id, out zone)) zones[id] = zone = FindZone(id) ?? TimeZoneInfo.Local;
                moment.Zone = zone;
            }
            return DateTime.TryParseExact(value.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out moment.Local);
        }

        IEnumerable<Moment> ReadAll(Block block, string name)
        {
            foreach (var property in block.Where(p => p.Name == name))
                foreach (var value in property.Value.Split(','))
                {
                    Moment moment;
                    if (Read(property, value.Split('/')[0], out moment)) yield return moment;
                }
        }

        List<Meeting> Meetings()
        {
            var found = new List<Meeting>();
            // Occurrences changed separately replace those of the series.
            var changed = new HashSet<string>(events.SelectMany(e => ReadAll(e, "RECURRENCE-ID").Select(m => e.Text("UID") + m.Utc.Ticks)));
            foreach (var block in events)
            {
                Moment start, end;
                var property = block.Find("DTSTART");
                if (property == null || !Read(property, property.Value, out start) || block.Text("STATUS").ToUpperInvariant() == "CANCELLED" || Refused(block)) continue;
                TimeSpan length = start.DateOnly ? TimeSpan.FromDays(1) : TimeSpan.Zero;
                property = block.Find("DTEND");
                if (property != null && Read(property, property.Value, out end)) length = end.Utc - start.Utc;
                else if (block.Find("DURATION") != null) length = Duration(block.Text("DURATION"));
                if (length < TimeSpan.Zero) length = TimeSpan.Zero;

                bool single = block.Find("RECURRENCE-ID") != null;
                var rule = block.Find("RRULE");
                IEnumerable<Moment> times = single || rule == null ? new[] { start } : Repeat(start, rule.Value);
                var skipped = new HashSet<long>(ReadAll(block, "EXDATE").Select(m => m.Utc.Ticks));
                // Some calendars exclude a day of a timed series by its date.
                var days = new HashSet<DateTime>(ReadAll(block, "EXDATE").Where(m => m.DateOnly).Select(m => m.Local));
                foreach (var time in times.Concat(ReadAll(block, "RDATE")).GroupBy(t => t.Utc).Select(g => g.First()))
                {
                    var utc = time.Utc;
                    if (utc >= to || utc + length < from || skipped.Contains(utc.Ticks) || days.Contains(time.Local.Date) || (!single && changed.Contains(block.Text("UID") + utc.Ticks))) continue;
                    found.Add(Create(block, utc, length, time.DateOnly));
                }
            }
            return found;
        }

        static Meeting Create(Block block, DateTime start, TimeSpan length, bool allDay)
        {
            string name = block.Text("SUMMARY"), place = block.Text("LOCATION");
            var meeting = new Meeting { Key = block.Text("UID") + " " + start.Ticks, Name = name == "" ? "Без темы" : name, Place = place, AllDay = allDay, Start = start, End = start + length };
            foreach (var field in new[] { "X-GOOGLE-CONFERENCE", "X-MICROSOFT-SKYPETEAMSMEETINGURL", "X-TELEMOST-CONFERENCE", "LOCATION", "DESCRIPTION", "URL" })
                if (meeting.Link == null) meeting.Link = Meeting.FindLink(block.Text(field));
            return meeting;
        }

        bool Refused(Block block)
        {
            return !string.IsNullOrEmpty(user) && block.Any(p => p.Name == "ATTENDEE" && p.Parameters.ContainsKey("PARTSTAT") && p.Parameters["PARTSTAT"].ToUpperInvariant() == "DECLINED"
                && string.Equals(Regex.Replace(p.Value.Trim(), "^mailto:", "", RegexOptions.IgnoreCase), user, StringComparison.OrdinalIgnoreCase));
        }

        static TimeSpan Duration(string text)
        {
            var match = Regex.Match(text, @"^\+?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
            Func<int, int> part = i => match.Groups[i].Success ? int.Parse(match.Groups[i].Value) : 0;
            return match.Success ? new TimeSpan(part(1) * 7 + part(2), part(3), part(4), part(5)) : TimeSpan.Zero;
        }

        struct WeekDay { public int Number; public DayOfWeek Day; }

        static readonly string[] DayNames = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

        // The occurrences of a series up to the end of the needed period.
        IEnumerable<Moment> Repeat(Moment start, string rule)
        {
            var parts = rule.ToUpperInvariant().Split(';').Select(p => p.Split('=')).Where(p => p.Length == 2).GroupBy(p => p[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            Func<string, string> get = name => { string value; return parts.TryGetValue(name, out value) ? value : ""; };
            Func<string, List<int>> numbers = name => get(name).Split(',').Where(v => v != "").Select(int.Parse).ToList();
            string frequency = get("FREQ");
            if (!new[] { "DAILY", "WEEKLY", "MONTHLY", "YEARLY" }.Contains(frequency) || parts.ContainsKey("BYWEEKNO") || parts.ContainsKey("BYYEARDAY")) { yield return start; yield break; }

            int interval = Math.Max(1, get("INTERVAL") == "" ? 1 : int.Parse(get("INTERVAL"))), count = get("COUNT") == "" ? int.MaxValue : int.Parse(get("COUNT"));
            List<int> months = numbers("BYMONTH"), monthDays = numbers("BYMONTHDAY"), positions = numbers("BYSETPOS");
            var weekDays = Regex.Matches(get("BYDAY"), @"([+-]?\d+)?(SU|MO|TU|WE|TH|FR|SA)").Cast<Match>().Select(m => new WeekDay { Number = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0, Day = (DayOfWeek)Array.IndexOf(DayNames, m.Groups[2].Value) }).ToList();
            int firstDay = Math.Max(0, Array.IndexOf(DayNames, get("WKST") == "" ? "MO" : get("WKST")));
            Moment until;
            bool limited = Read(new Property(), get("UNTIL"), out until);
            if (!get("UNTIL").EndsWith("Z")) until.Zone = start.Zone;

            DateTime day = start.Local.Date, month = new DateTime(day.Year, day.Month, 1), last = to.AddDays(2);
            for (int step = 0; step < MaxSteps; step++)
            {
                DateTime begin;
                IEnumerable<DateTime> set;
                if (frequency == "DAILY")
                {
                    begin = day.AddDays((long)step * interval);
                    set = new[] { begin }.Where(d => (monthDays.Count == 0 || OnMonthDay(d, monthDays)) && (weekDays.Count == 0 || weekDays.Any(w => w.Day == d.DayOfWeek)));
                }
                else if (frequency == "WEEKLY")
                {
                    begin = day.AddDays(-(((int)day.DayOfWeek - firstDay + 7) % 7) + (long)step * interval * 7);
                    set = Enumerable.Range(0, 7).Select(i => begin.AddDays(i)).Where(d => weekDays.Count == 0 ? d.DayOfWeek == day.DayOfWeek : weekDays.Any(w => w.Day == d.DayOfWeek));
                }
                else if (frequency == "MONTHLY")
                {
                    if (month.Year + (long)step * interval / 12 > 9990) yield break;
                    begin = month.AddMonths(step * interval);
                    set = InPeriod(begin, begin.AddMonths(1), monthDays, weekDays, day.Day);
                }
                else
                {
                    if (day.Year + (long)step * interval > 9990) yield break;
                    begin = new DateTime(day.Year + step * interval, 1, 1);
                    if (months.Count > 0) set = months.SelectMany(m => InPeriod(begin.AddMonths(m - 1), begin.AddMonths(m), monthDays, weekDays, day.Day));
                    else if (monthDays.Count > 0 || weekDays.Count > 0) set = InPeriod(begin, begin.AddYears(1), monthDays, weekDays, day.Day);
                    else set = InPeriod(begin.AddMonths(day.Month - 1), begin.AddMonths(day.Month), monthDays, weekDays, day.Day);
                }
                if (begin > last) yield break;
                if (months.Count > 0) set = set.Where(d => months.Contains(d.Month));
                var dates = set.Distinct().OrderBy(d => d).ToList();
                if (positions.Count > 0) dates = positions.Select(p => p > 0 ? p - 1 : dates.Count + p).Where(p => p >= 0 && p < dates.Count).Distinct().OrderBy(p => p).Select(p => dates[p]).ToList();
                foreach (var date in dates)
                {
                    if (date < day) continue;
                    var time = start.At(date + start.Local.TimeOfDay);
                    if (limited && (until.DateOnly || start.DateOnly ? date > until.Local.Date : time.Utc > until.Utc)) yield break;
                    if (count-- <= 0) yield break;
                    yield return time;
                }
            }
        }

        static bool OnMonthDay(DateTime date, List<int> days) { return days.Contains(date.Day) || days.Contains(date.Day - DateTime.DaysInMonth(date.Year, date.Month) - 1); }

        // Days of a month or a year. "2MO" is the second Monday, "-1FR" the last Friday.
        static IEnumerable<DateTime> InPeriod(DateTime begin, DateTime end, List<int> monthDays, List<WeekDay> weekDays, int usualDay)
        {
            for (var date = begin; date < end; date = date.AddDays(1))
            {
                if (monthDays.Count == 0 && weekDays.Count == 0) { if (date.Day == usualDay) yield return date; continue; }
                if (monthDays.Count > 0 && !OnMonthDay(date, monthDays)) continue;
                int number = (date - begin).Days / 7 + 1, fromEnd = -(((end - date).Days - 1) / 7 + 1);
                if (weekDays.Count == 0 || weekDays.Any(w => w.Day == date.DayOfWeek && (w.Number == 0 || w.Number == number || w.Number == fromEnd))) yield return date;
            }
        }
    }
}
