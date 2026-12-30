using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace StatusBar
{
    [DataContract(Namespace = "")]
    struct Span
    {
        [DataMember] public DateTime Start; // UTC
        [DataMember] public DateTime End;
        public Span(DateTime start, DateTime end) { Start = start; End = end; }
    }

    // A rest started by the user. End is planned in advance, so a closed program does not lose it.
    [DataContract(Namespace = "")]
    class Rest
    {
        [DataMember] public DateTime Start; // UTC
        [DataMember] public DateTime End;
        [DataMember] public bool Counts;    // false: ended too early
        [DataMember] public string Break;   // the fixed break it was taken for
    }

    enum PcEventKind { On, Off, Boot, Lock, Unlock, Sleep }

    class PcEvent
    {
        public PcEventKind Kind;
        public DateTime Time; // UTC
        public DateTime End;  // Sleep: the wake time. Boot: the last moment the PC was alive before it.
    }

    // Reads sign-in, shutdown, sleep and lock records of the current user from the Windows event logs. No administrator rights needed.
    static class PcLog
    {
        const string Winlogon = "Microsoft-Windows-Winlogon", Kernel = "Microsoft-Windows-Kernel-General", Power = "Microsoft-Windows-Power-Troubleshooter";

        static string After(DateTime utc) { return "TimeCreated[@SystemTime>='" + utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']"; }

        static IEnumerable<EventRecord> Query(string log, string filter, bool newestFirst)
        {
            using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, filter) { ReverseDirection = newestFirst }))
                for (EventRecord record; (record = reader.ReadEvent()) != null;)
                    using (record) yield return record;
        }

        public static List<PcEvent> Read(DateTime since)
        {
            var events = new List<PcEvent>();
            var crashes = new List<PcEvent>();
            var me = WindowsIdentity.GetCurrent().User;
            string filter = "*[System[" + After(since) + " and ((Provider[@Name='" + Winlogon + "'] and (EventID=7001 or EventID=7002)) or (Provider[@Name='" + Kernel
                + "'] and (EventID=12 or EventID=13)) or (Provider[@Name='" + Power + "'] and EventID=1) or (Provider[@Name='EventLog'] and EventID=6008))]]";
            foreach (var r in Query("System", filter, false))
            {
                var time = r.TimeCreated.Value.ToUniversalTime();
                if (r.ProviderName == Winlogon)
                {
                    if (me.Equals(r.Properties[1].Value as SecurityIdentifier)) events.Add(new PcEvent { Kind = r.Id == 7001 ? PcEventKind.On : PcEventKind.Off, Time = time });
                }
                else if (r.ProviderName == Kernel) events.Add(new PcEvent { Kind = r.Id == 12 ? PcEventKind.Boot : PcEventKind.Off, Time = time });
                else if (r.ProviderName == Power)
                {
                    DateTime sleep = ((DateTime)r.Properties[0].Value).ToUniversalTime(), wake = ((DateTime)r.Properties[1].Value).ToUniversalTime();
                    if (sleep < wake) events.Add(new PcEvent { Kind = PcEventKind.Sleep, Time = sleep, End = wake });
                }
                else crashes.Add(new PcEvent { Time = time, End = CrashTime(r) });
            }
            foreach (var boot in events.Where(e => e.Kind == PcEventKind.Boot))
            {
                var crash = crashes.FirstOrDefault(c => c.Time >= boot.Time && (c.Time - boot.Time).TotalMinutes < 15);
                if (crash == null) continue; // a clean shutdown has its own record
                boot.End = crash.End < boot.Time ? crash.End : DateTime.MinValue;
                var last = Query("System", "*[System[TimeCreated[@SystemTime<'" + boot.Time.AddSeconds(-1).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']]]", true).Select(r => r.TimeCreated.Value.ToUniversalTime()).FirstOrDefault();
                if (last > boot.End) boot.End = last;
            }
            // Winlogon notifies the "Sens" subscriber about every lock (4) and unlock (5).
            foreach (var r in Query("Microsoft-Windows-Winlogon/Operational", "*[System[" + After(since) + " and EventID=811]]", false))
            {
                int type = Convert.ToInt32(r.Properties[0].Value);
                if ((type == 4 || type == 5) && "Sens".Equals(r.Properties[1].Value))
                    events.Add(new PcEvent { Kind = type == 4 ? PcEventKind.Lock : PcEventKind.Unlock, Time = r.TimeCreated.Value.ToUniversalTime() });
            }
            return events.OrderBy(e => e.Time).ToList();
        }

        // "The previous shutdown at <time> on <date> was unexpected": both parts are text in the system format.
        static DateTime CrashTime(EventRecord r)
        {
            DateTime time;
            string text = (r.Properties[1].Value + " " + r.Properties[0].Value).Replace("\u200e", "").Replace("\u200f", "");
            return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out time) ? time.ToUniversalTime() : DateTime.MinValue;
        }
    }

    // Working days made of the periods at the PC.
    class WorkDays
    {
        public DateTime Now;      // UTC, the moment of the calculation
        public DateTime First;    // the first day may be incomplete
        public DateTime Today;    // the current working day
        public DateTime Start;    // UTC, when it began
        public List<Span> Periods = new List<Span>();
        public Dictionary<DateTime, double> Seconds = new Dictionary<DateTime, double>();

        // away: extra periods noticed by the program itself.
        public static List<Span> Active(IEnumerable<PcEvent> events, IEnumerable<Span> away, DateTime since, DateTime appStart, DateTime now)
        {
            var sessions = new List<Span>();
            var gaps = new List<Span>(away);
            DateTime? on = null, locked = null;
            bool first = true;
            foreach (var e in events)
            {
                // No sign-in yet: the user has been signed in since before the period.
                if (first && e.Kind != PcEventKind.On && e.Kind != PcEventKind.Boot) on = since;
                first = false;
                if (e.Kind == PcEventKind.Sleep) { gaps.Add(new Span(e.Time, e.End)); continue; }
                if (e.Kind == PcEventKind.Lock) { if (locked == null) locked = e.Time; continue; }
                if (locked != null) { gaps.Add(new Span(locked.Value, e.Time)); locked = null; }
                if (e.Kind == PcEventKind.On && on == null) on = e.Time;
                if ((e.Kind == PcEventKind.Off || e.Kind == PcEventKind.Boot) && on != null)
                {
                    var end = e.Kind == PcEventKind.Off ? e.Time : e.End;
                    if (end > on.Value) sessions.Add(new Span(on.Value, end));
                    on = null;
                }
            }
            if (first) on = since;
            if (locked != null) gaps.Add(new Span(locked.Value, now));
            sessions.Add(new Span(on ?? appStart, now)); // the program is running, so the user is signed in

            var result = new List<Span>();
            var sorted = gaps.OrderBy(g => g.Start).ToList();
            foreach (var session in sessions.OrderBy(x => x.Start))
            {
                var start = session.Start;
                foreach (var gap in sorted)
                {
                    if (gap.End <= start) continue;
                    if (gap.Start >= session.End) break;
                    if (gap.Start > start) result.Add(new Span(start, gap.Start));
                    start = gap.End;
                }
                if (start < session.End) result.Add(new Span(start, session.End));
            }
            return result;
        }

        // Midnight alone does not start a new day: without a long rest the previous day goes on.
        public static WorkDays Split(List<Span> active, double restHours, DateTime now)
        {
            var result = new WorkDays { Now = now, Start = now, Periods = active };
            var last = DateTime.MinValue;
            foreach (var span in active)
            {
                var date = DateTime.SpecifyKind(span.Start.ToLocalTime().Date, DateTimeKind.Unspecified);
                bool first = result.Seconds.Count == 0;
                if (first) result.First = date;
                if (first || (date > result.Today && (span.Start - last).TotalHours >= restHours)) { result.Today = date; result.Start = span.Start; }
                double seconds;
                result.Seconds.TryGetValue(result.Today, out seconds);
                result.Seconds[result.Today] = seconds + (span.End - span.Start).TotalSeconds;
                last = span.End;
            }
            // Back after a long rest, but nothing is counted yet.
            var today = DateTime.SpecifyKind(now.ToLocalTime().Date, DateTimeKind.Unspecified);
            if (result.Seconds.Count == 0 || (today > result.Today && (now - last).TotalHours >= restHours)) { result.Today = today; result.Start = now; }
            return result;
        }
    }

    // Time at the PC: signed in, not locked, not asleep. Watching and waiting is work too.
    // The Windows event logs are the source, so the time is right even when the program was not running.
    class WorkTracker
    {
        const int LogDays = 45, KeepDays = 400, RefreshSeconds = 60, LogMinutes = 10;
        const double SleepGap = 60; // a longer pause between ticks means that the PC was asleep

        [CollectionDataContract(Namespace = "", ItemName = "Day", KeyName = "Date", ValueName = "Seconds")]
        class SavedDays : Dictionary<string, double> { }

        [DataContract(Namespace = "", Name = "WorkTime")]
        class Data
        {
            [DataMember(IsRequired = true)] public SavedDays Days = new SavedDays();
            [DataMember] public List<Span> Away;
            [DataMember] public List<Rest> Rests;
            [DataMember] public DateTime RestFrom; // UTC, rests are watched since this moment
        }

        readonly string path = Path.Combine(AppData.Folder, "worktime.xml");
        readonly DateTime appStart = DateTime.UtcNow;
        readonly object gate = new object();
        Data data = new Data();
        WorkDays days = new WorkDays { Now = DateTime.UtcNow, Today = DateTime.Today, Start = DateTime.UtcNow };
        DateTime lastTick = DateTime.UtcNow, refreshAt = DateTime.MinValue;
        DateTime? lockedAt;
        bool logFailed;
        List<PcEvent> events;   // the last reading of the logs
        DateTime eventsSince, logAt = DateTime.MinValue;
        int logReads;           // a lock or sleep has just happened: its record can appear a little later, so the logs are read twice
        volatile bool refreshing;

        static string Key(DateTime day) { return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        public DateTime Today { get { return days.Today; } }

        public bool Locked { get { return lockedAt != null; } }

        public TimeSpan Get(DateTime day)
        {
            lock (gate)
            {
                double seconds;
                if (!days.Seconds.TryGetValue(day, out seconds)) data.Days.TryGetValue(Key(day), out seconds);
                if (day == days.Today) seconds += Fresh(days.Now);
                return TimeSpan.FromSeconds(seconds);
            }
        }

        static double Overlap(DateTime start, DateTime end, DateTime from, DateTime to)
        {
            return Math.Max(0, ((end < to ? end : to) - (start > from ? start : from)).TotalSeconds);
        }

        // Seconds at the PC after the last calculation.
        double Fresh(DateTime since)
        {
            DateTime from = since > days.Now ? since : days.Now, to = lockedAt ?? DateTime.UtcNow;
            return Math.Max(0, (to - from).TotalSeconds) - data.Rests.Sum(r => Overlap(r.Start, r.End, from, to));
        }

        public TimeSpan ActiveSince(DateTime since)
        {
            lock (gate)
            {
                double seconds = Fresh(since);
                for (int i = days.Periods.Count - 1; i >= 0 && days.Periods[i].End > since; i--) seconds += Overlap(days.Periods[i].Start, days.Periods[i].End, since, DateTime.MaxValue);
                return TimeSpan.FromSeconds(seconds);
            }
        }

        // The end of the last rest, or the beginning of the working day.
        public DateTime RestedAt
        {
            get
            {
                lock (gate)
                {
                    var now = DateTime.UtcNow;
                    var at = days.Start > data.RestFrom ? days.Start : data.RestFrom;
                    foreach (var rest in data.Rests) if (rest.Counts && rest.End <= now && rest.End > at) at = rest.End;
                    return at;
                }
            }
        }

        public Rest CurrentRest(DateTime now) { lock (gate) return data.Rests.FirstOrDefault(r => r.Start <= now && r.End > now); }

        public bool HasRest(string fixedBreak) { lock (gate) return data.Rests.Any(r => r.Counts && r.Break == fixedBreak); }

        public void StartRest(int minutes, string fixedBreak)
        {
            var now = DateTime.UtcNow;
            lock (gate) data.Rests.Add(new Rest { Start = now, End = now.AddMinutes(minutes), Counts = true, Break = fixedBreak });
            Save();
        }

        public void StopRest(int minutes)
        {
            lock (gate)
            {
                var now = DateTime.UtcNow;
                var rest = CurrentRest(now);
                if (rest == null) return;
                rest.End = now;
                rest.Counts = (now - rest.Start).TotalMinutes >= minutes;
                refreshAt = DateTime.MinValue;
            }
            Save();
        }

        // Turned on: the hours before it are not a missed rest.
        public void WatchRests() { lock (gate) data.RestFrom = DateTime.UtcNow; }

        public void Start()
        {
            Load();
            SystemEvents.SessionSwitch += (s, e) =>
            {
                if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect || e.Reason == SessionSwitchReason.RemoteDisconnect) SetLocked(true);
                if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect || e.Reason == SessionSwitchReason.RemoteConnect) SetLocked(false);
            };
            SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) lock (gate) { logReads = 2; refreshAt = DateTime.MinValue; } };
        }

        void SetLocked(bool on)
        {
            lock (gate)
            {
                var now = DateTime.UtcNow;
                if (on && lockedAt == null) lockedAt = now;
                if (!on && lockedAt != null) { data.Away.Add(new Span(lockedAt.Value, now)); lockedAt = null; }
                logReads = 2;
                refreshAt = DateTime.MinValue;
            }
        }

        public void SettingsChanged() { refreshAt = DateTime.MinValue; }

        // Called several times a second.
        public void Update()
        {
            var now = DateTime.UtcNow;
            lock (gate)
            {
                if ((now - lastTick).TotalSeconds > SleepGap) { data.Away.Add(new Span(lastTick, now)); logReads = 2; refreshAt = DateTime.MinValue; }
                lastTick = now;
            }
            if (refreshing || now < refreshAt) return;
            refreshAt = now.AddSeconds(RefreshSeconds);
            refreshing = true;
            Task.Run(() => { try { Refresh(); } catch (Exception e) { Log.Error("Work time", e); } finally { refreshing = false; } });
        }

        // Reading takes much more time than the calculation, and nothing new appears there without a lock, sleep or restart.
        void ReadLog()
        {
            eventsSince = DateTime.UtcNow.AddDays(-LogDays);
            try
            {
                events = PcLog.Read(eventsSince);
                logFailed = false;
                logAt = DateTime.UtcNow.AddMinutes(LogMinutes);
            }
            catch (Exception e)
            {
                if (!logFailed) Log.Error("Windows event log", e);
                logFailed = true;
                events = new List<PcEvent> { new PcEvent { Kind = PcEventKind.On, Time = appStart } };
                logAt = DateTime.MinValue;
            }
        }

        void Refresh()
        {
            bool read;
            lock (gate)
            {
                read = logReads > 0 || DateTime.UtcNow >= logAt;
                if (logReads > 0) logReads--;
            }
            if (read) ReadLog();
            lock (gate)
            {
                var now = DateTime.UtcNow;
                var away = new List<Span>(data.Away);
                if (lockedAt != null) away.Add(new Span(lockedAt.Value, now));
                away.AddRange(data.Rests.Select(r => new Span(r.Start, r.End < now ? r.End : now)));
                days = WorkDays.Split(WorkDays.Active(events, away, eventsSince, appStart, now), Settings.Current.RestHours, now);
                foreach (var day in days.Seconds)
                {
                    double saved;
                    data.Days.TryGetValue(Key(day.Key), out saved);
                    data.Days[Key(day.Key)] = day.Key == days.First || logFailed ? Math.Max(saved, day.Value) : day.Value;
                }
            }
            Save();
        }

        void Load()
        {
            data = AppData.Load<Data>(path, "Work time history is damaged, a copy is kept as .bad") ?? data;
            if (data.Away == null) data.Away = new List<Span>();
            if (data.Rests == null) data.Rests = new List<Rest>();
            if (data.RestFrom == DateTime.MinValue) WatchRests();
        }

        // On exit: a lock that has not ended yet must not be lost.
        public void Close()
        {
            lock (gate) if (lockedAt != null) { data.Away.Add(new Span(lockedAt.Value, DateTime.UtcNow)); lockedAt = DateTime.UtcNow; }
            Save();
        }

        void Save()
        {
            lock (gate)
            {
                string oldest = Key(DateTime.Today.AddDays(-KeepDays));
                foreach (var key in data.Days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) data.Days.Remove(key);
                data.Away.RemoveAll(a => a.End < DateTime.UtcNow.AddDays(-LogDays));
                data.Rests.RemoveAll(r => r.End < DateTime.UtcNow.AddDays(-LogDays));
                AppData.Save(path, data, "Work time is not saved");
            }
        }
    }

    static class WorkText
    {
        const double RedAfterHours = 2;

        public static string Duration(TimeSpan time)
        {
            int minutes = (int)time.TotalMinutes, hours = minutes / 60;
            minutes %= 60;
            return hours == 0 ? minutes + " мин" : minutes == 0 ? hours + " ч" : hours + " ч " + minutes + " мин";
        }

        public static string NoRest(DateTime day) { return "Без отдыха с " + day.ToString("d MMMM") + ", день продолжается"; }

        // Green up to the norm, then through orange to red.
        public static Color Shade(double hours, double norm, bool light)
        {
            Color green = light ? Color.FromRgb(0x2E, 0x9E, 0x3A) : Color.FromRgb(0x6C, 0xCB, 0x5F), orange = Color.FromRgb(0xFF, 0x9F, 0x1C), red = Color.FromRgb(0xF0, 0x38, 0x3B);
            double over = Math.Max(0, Math.Min(1, (hours - norm) / RedAfterHours));
            return over < 0.5 ? Mix(green, orange, over * 2) : Mix(orange, red, over * 2 - 1);
        }

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
        }
    }
}
