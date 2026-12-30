using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace StatusBar
{
    // A break at a certain time of its time zone, the same on all working days.
    [DataContract(Namespace = "")]
    class FixedBreak
    {
        [DataMember] public string Name;
        [DataMember] public int Start; // minutes after midnight
        [DataMember] public string Zone;
        [DataMember] public int Minutes;

        public const int MinMinutes = 1, MaxMinutes = 240;

        public int ShownStart { get { return (int)PlanClock.Show(DateTime.Today.AddMinutes(Start), Zone).TimeOfDay.TotalMinutes; } }
    }

    // The rest the user has to take now.
    class RestDue
    {
        public string Key;       // one reminder has one key
        public string Break;     // set for a fixed break
        public string Name;
        public int Minutes;      // the length of the rest
        public TimeSpan Waiting; // time at the PC since the moment the rest was due
    }

    // Decides when it is time to rest. Only a rest started by the user counts, a locked or idle PC is not a rest.
    class RestTracker
    {
        public const int RemindMinutes = 2, RedMinutes = 10;

        readonly WorkTracker work;
        string announced;
        bool resting, reminded;

        public event Action<RestDue> Came, Ignored; // Ignored: the rest is due, not started, and nobody has touched the PC for RemindMinutes
        public event Action Ended;

        public RestTracker(WorkTracker tracker) { work = tracker; }

        public RestDue Due { get; private set; }

        public TimeSpan Worked { get { return work.ActiveSince(work.RestedAt); } }

        // Null when the user is not resting.
        public Rest Current { get { return work.CurrentRest(DateTime.UtcNow); } }

        public static string BreakKey(DateTime start) { return start.ToString("yyyy-MM-dd HH:mm'Z'", CultureInfo.InvariantCulture); }

        // The fixed break going on now. One that started before midnight is found too. All times are UTC.
        public static FixedBreak BreakAt(Settings s, DateTime now, Func<string, bool> taken, out DateTime start)
        {
            foreach (var item in s.Breaks)
                for (int back = 0; back < 2; back++)
                {
                    var date = TimeZoneInfo.ConvertTimeFromUtc(now, PlanClock.Find(item.Zone)).Date.AddDays(-back);
                    start = PlanClock.ToUtc(date.AddMinutes(item.Start), item.Zone);
                    if (s.WorkWeek.Contains(date.DayOfWeek) && now >= start && now < start.AddMinutes(item.Minutes) && !taken(BreakKey(start))) return item;
                }
            start = DateTime.MinValue;
            return null;
        }

        // The next one of the same day.
        public static FixedBreak NextBreak(Settings s, DateTime now, out TimeSpan left)
        {
            FixedBreak next = null;
            left = TimeSpan.MaxValue;
            foreach (var item in s.Breaks)
            {
                var date = TimeZoneInfo.ConvertTimeFromUtc(now, PlanClock.Find(item.Zone)).Date;
                var wait = PlanClock.ToUtc(date.AddMinutes(item.Start), item.Zone) - now;
                if (!s.WorkWeek.Contains(date.DayOfWeek) || wait <= TimeSpan.Zero || wait >= left) continue;
                next = item;
                left = wait;
            }
            return next;
        }

        RestDue Find()
        {
            var s = Settings.Current;
            var late = Worked - TimeSpan.FromMinutes(s.RestEvery);
            DateTime start;
            var item = BreakAt(s, DateTime.UtcNow, work.HasRest, out start);
            if (item != null)
            {
                string key = BreakKey(start);
                return new RestDue { Key = key, Break = key, Name = item.Name, Minutes = item.Minutes, Waiting = work.ActiveSince(start) };
            }
            return late < TimeSpan.Zero ? null : new RestDue { Key = work.RestedAt.Ticks.ToString(), Minutes = s.RestLength, Waiting = late };
        }

        // Called several times a second.
        public void Update()
        {
            bool now = Current != null, ended = resting && !now;
            resting = now;
            Due = now || !Settings.Current.ShowRest ? null : Find();
            if (!Settings.Current.ShowRest) return;
            if (ended && Ended != null) Ended();
            // Idle time is used only for this reminder, it never changes the time at the PC. One reminder for one idle period.
            bool idle = Native.Idle().TotalMinutes >= RemindMinutes && !work.Locked;
            if (!idle) reminded = false;
            if (Due == null) return;
            if (announced != Due.Key)
            {
                announced = Due.Key;
                if (Came != null) Came(Due);
            }
            if (idle && !reminded)
            {
                reminded = true;
                if (Ignored != null) Ignored(Due);
            }
        }

        public void Begin()
        {
            if (Current != null) return;
            work.StartRest(Due == null ? Settings.Current.RestLength : Due.Minutes, Due == null ? null : Due.Break);
            Due = null;
            resting = true;
        }

        // Ended by hand: it counts only when it was not shorter than the usual rest.
        public void Finish()
        {
            work.StopRest(Settings.Current.RestLength);
            resting = false;
            Update();
        }
    }

    static class RestText
    {
        public static string Left(Rest rest) { return WorkText.Duration(TimeSpan.FromMinutes(MinutesLeft(rest))); }

        public static int MinutesLeft(Rest rest) { return (int)Math.Ceiling(Math.Max(0, (rest.End - DateTime.UtcNow).TotalMinutes)); }

        public static double Share(Rest rest) { return (rest.End - DateTime.UtcNow).TotalSeconds / (rest.End - rest.Start).TotalSeconds; }

        public static string Title(RestDue due) { return string.IsNullOrWhiteSpace(due.Name) ? "Пора отдохнуть" : "Пора на перерыв: " + due.Name; }

        public static TimeSpan ToRest(TimeSpan worked) { return TimeSpan.FromMinutes(Math.Ceiling(Math.Max(0, Settings.Current.RestEvery - worked.TotalMinutes))); }

        public static Color Blue(bool light) { return light ? Color.FromRgb(0x00, 0x78, 0xD4) : Color.FromRgb(0x4C, 0xC2, 0xFF); }

        public static Color Quiet(bool light) { return light ? Color.FromRgb(0x80, 0x80, 0x80) : Color.FromRgb(0xB4, 0xB4, 0xB4); }

        // From yellow to red while the user does not react.
        public static Color Alarm(TimeSpan waiting, bool light)
        {
            return WorkText.Mix(light ? Color.FromRgb(0xD8, 0x8A, 0x00) : Color.FromRgb(0xFF, 0xC8, 0x3D), Color.FromRgb(0xF0, 0x38, 0x3B), Math.Max(0, Math.Min(1, waiting.TotalMinutes / RestTracker.RedMinutes)));
        }
    }
}
