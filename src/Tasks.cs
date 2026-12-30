using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace StatusBar
{
    // A task of the plan: weekly (Days) or for one date (Date).
    [DataContract(Namespace = "")]
    class PlanTask
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N");
        [DataMember] public string Name = "";
        [DataMember] public string Text; // the description

        public const int MaxText = 4000;

        [DataMember] public int Until = -1; // minutes after midnight; -1: any time of the day
        [DataMember] public string Zone;    // Until, Days and Date belong to it
        [DataMember] public List<DayOfWeek> Days = new List<DayOfWeek>();
        [DataMember] public DateTime? Date;

        bool IsOn(DateTime day) { return !string.IsNullOrWhiteSpace(Name) && (Date == null ? Days.Contains(day.DayOfWeek) : Date.Value.Date == day.Date); }

        // The limit on the given day of the chosen clock, null when the task is not on that day. Another zone can move it over midnight.
        public int? LimitOn(DateTime day)
        {
            if (Until < 0) return IsOn(day) ? -1 : (int?)null;
            for (int shift = -1; shift <= 1; shift++)
            {
                if (!IsOn(day.AddDays(shift))) continue;
                var time = PlanClock.Show(day.AddDays(shift).AddMinutes(Until), Zone);
                if (time.Date == day) return (int)time.TimeOfDay.TotalMinutes;
            }
            return null;
        }

        // A copy with the time, days and date of the chosen clock.
        public PlanTask View()
        {
            var view = new PlanTask { Id = Id, Name = Name, Until = Until, Days = new List<DayOfWeek>(Days), Date = Date, Zone = PlanClock.Zone.Id };
            if (Until < 0) return view;
            var day = Date ?? DateTime.Today;
            var time = PlanClock.Show(day.AddMinutes(Until), Zone);
            int shift = (time.Date - day).Days;
            view.Until = (int)time.TimeOfDay.TotalMinutes;
            view.Days = Days.Select(d => (DayOfWeek)(((int)d + shift + 7) % 7)).ToList();
            if (Date != null) view.Date = time.Date;
            return view;
        }

        // The user has changed the view: from now on the task belongs to the zone of the view.
        public void Take(PlanTask view)
        {
            Until = view.Until;
            Days = new List<DayOfWeek>(view.Days);
            Date = view.Date;
            Zone = view.Zone;
        }
    }

    // A task of one day. Past days keep their tasks even when the plan changes.
    [DataContract(Namespace = "")]
    class DayTask
    {
        [DataMember] public string Id;
        [DataMember] public string Name;
        [DataMember] public string Text;
        [DataMember] public int Until;
        [DataMember] public bool Done;
    }

    [DataContract(Namespace = "")]
    class TaskDay
    {
        [DataMember] public DateTime Date;
        [DataMember] public List<DayTask> Items = new List<DayTask>();
    }

    enum TaskState { Waiting, Done, Missed }

    class TaskList
    {
        const int KeepDays = 400, FillDays = 60;

        [DataContract(Namespace = "", Name = "Tasks")]
        class Data
        {
            [DataMember(IsRequired = true)] public List<PlanTask> Plan = new List<PlanTask>();
            [DataMember(IsRequired = true)] public List<TaskDay> Days = new List<TaskDay>();
        }

        readonly string path = Path.Combine(AppData.Folder, "tasks.xml");
        Data data = new Data();
        DateTime rolled;
        string zone;

        // Grows with every change, so that the windows know when to redraw.
        public int Version { get; private set; }
        public List<PlanTask> Plan { get { return data.Plan; } }
        public static DateTime Today { get { return PlanClock.Now.Date; } }
        public DateTime Oldest { get { return data.Days.Count == 0 ? Today : data.Days.Min(d => d.Date); } }

        public void Load()
        {
            data = AppData.Load<Data>(path, "Tasks are damaged, a copy is kept as .bad") ?? data;
            Update();
        }

        bool WasDone(PlanTask task, DateTime date)
        {
            // A one-time task can move to the next day together with the clock.
            return data.Days.Any(d => (d.Date == date || task.Date != null) && d.Items.Any(t => t.Id == task.Id && t.Done));
        }

        List<DayTask> Build(DateTime date)
        {
            return data.Plan.Select(p => new { Task = p, Until = p.LimitOn(date) }).Where(p => p.Until != null).Select(p => new DayTask { Id = p.Task.Id, Name = p.Task.Name.Trim(), Text = p.Task.Text, Until = p.Until.Value, Done = WasDone(p.Task, date) })
                .OrderBy(t => t.Until < 0 ? int.MaxValue : t.Until).ToList();
        }

        // Called several times a second: does something only when the date or the clock has changed.
        public void Update()
        {
            if (rolled == Today && zone == PlanClock.Zone.Id) return;
            rolled = Today;
            zone = PlanClock.Zone.Id;
            Roll(rolled);
            Save();
        }

        // Days without the program get the tasks they had in the plan. What was not done stays in its day.
        void Roll(DateTime today)
        {
            if (data.Days.Count > 0)
            {
                var last = data.Days.Max(d => d.Date);
                if (last < today.AddDays(-FillDays)) last = today.AddDays(-FillDays);
                for (var day = last.AddDays(1); day < today; day = day.AddDays(1)) data.Days.Add(new TaskDay { Date = day, Items = Build(day) });
            }
            data.Plan.RemoveAll(p => p.Date != null && p.Date < today.AddDays(-2)); // two days are kept for a change of the clock
            data.Days.RemoveAll(d => d.Date < today.AddDays(-KeepDays));
            Sync(today);
        }

        void Sync(DateTime today)
        {
            var day = data.Days.FirstOrDefault(d => d.Date == today);
            if (day == null) data.Days.Add(day = new TaskDay { Date = today });
            day.Items = Build(today);
            Version++;
        }

        public void PlanChanged()
        {
            Sync(Today);
            Save();
        }

        public List<DayTask> Get(DateTime date)
        {
            if (date > Today) return Build(date);
            var day = data.Days.FirstOrDefault(d => d.Date == date);
            return day == null ? new List<DayTask>() : day.Items;
        }

        public void SetDone(DayTask task, bool done)
        {
            task.Done = done;
            Version++;
            Save();
        }

        // Does not change Version: the window where the text is being typed must not be redrawn.
        public void SetText(string id, string text)
        {
            var today = data.Days.FirstOrDefault(d => d.Date == Today);
            foreach (var task in data.Plan.Where(p => p.Id == id)) task.Text = text;
            if (today != null) foreach (var task in today.Items.Where(t => t.Id == id)) task.Text = text;
            Save();
        }

        public static TaskState State(DayTask task, DateTime date, DateTime now)
        {
            return task.Done ? TaskState.Done : now >= date.AddMinutes(task.Until < 0 ? 24 * 60 : task.Until) ? TaskState.Missed : TaskState.Waiting;
        }

        void Save() { AppData.Save(path, data, "Tasks are not saved"); }
    }

    static class TaskText
    {
        public static Color Green(bool light) { return WorkText.Shade(0, 1, light); }

        public static readonly Color Red = Color.FromRgb(0xF0, 0x38, 0x3B);

        public static string Summary(List<DayTask> tasks, DateTime now)
        {
            if (tasks.Count == 0) return "На сегодня задач нет";
            int missed = tasks.Count(t => TaskList.State(t, now.Date, now) == TaskState.Missed);
            var next = tasks.FirstOrDefault(t => TaskList.State(t, now.Date, now) == TaskState.Waiting);
            return "Задачи: " + tasks.Count(t => t.Done) + " из " + tasks.Count + (missed == 0 ? "" : ", просрочено " + missed)
                + (next == null ? "" : "\nДальше: " + next.Name + (next.Until < 0 ? "" : " до " + Ui.ClockText(next.Until)));
        }
    }
}
