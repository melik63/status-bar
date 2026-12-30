using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace StatusBar
{
    // Horizontal layout of one taskbar in physical pixels.
    class TaskbarLayout
    {
        public int WidgetsRight = int.MinValue; // right edge of the Widgets button when it is on the left
        public int StartLeft = int.MaxValue;
        public int ButtonsRight = int.MinValue;
        public int TrayLeft = int.MaxValue;

        // Left edge for a bar of the given width; null when there is no room.
        public int? Place(BarPosition position, int left, int width, int gap)
        {
            int start = Math.Max(left, WidgetsRight) + gap;
            if (position == BarPosition.BeforeStart) start = StartLeft - width - gap;
            bool fits = start >= Math.Max(left, WidgetsRight) && start + width <= StartLeft;
            if (position != BarPosition.BeforeTray && fits) return start;
            // Also used when the taskbar is aligned to the left and there is nothing before Start.
            start = TrayLeft - width - gap;
            return start >= ButtonsRight ? start : (int?)null;
        }
    }

    // Reads the taskbar through UI Automation on its own thread: Explorer may answer slowly.
    class TaskbarWatcher
    {
        readonly object gate = new object();
        // The edges that the layout was made of. While they stay in place, the taskbar is not read again.
        class Known
        {
            public TaskbarLayout Layout;
            public AutomationElement[] Parts;
            public Rect[] Places;
            public DateTime ReadAt;
        }

        const int FullReadSeconds = 10, HurrySeconds = 3;

        readonly Dictionary<IntPtr, Known> layouts = new Dictionary<IntPtr, Known>();
        long hurryUntil;
        bool failed;

        // Another window has come to the front: a button may appear on the taskbar.
        public void Hurry() { Interlocked.Exchange(ref hurryUntil, DateTime.UtcNow.AddSeconds(HurrySeconds).Ticks); }

        public void Start() { new Thread(Run) { IsBackground = true, Name = "taskbar" }.Start(); }

        public TaskbarLayout Get(IntPtr taskbar)
        {
            lock (gate)
            {
                Known known;
                return layouts.TryGetValue(taskbar, out known) ? known.Layout : null;
            }
        }

        void Run()
        {
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.Full };
            request.Add(AutomationElement.AutomationIdProperty);
            request.Add(AutomationElement.ClassNameProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            while (true)
            {
                foreach (var taskbar in Native.Taskbars())
                {
                    try
                    {
                        Known known;
                        lock (gate) layouts.TryGetValue(taskbar, out known);
                        if (known != null && DateTime.UtcNow.Ticks > Interlocked.Read(ref hurryUntil) && DateTime.UtcNow < known.ReadAt.AddSeconds(FullReadSeconds) && !Moved(known)) continue;
                        known = Read(taskbar, request);
                        if (known.Layout.StartLeft == int.MaxValue) continue; // Explorer is still loading
                        lock (gate) layouts[taskbar] = known;
                        failed = false;
                    }
                    catch (Exception e)
                    {
                        if (!failed) Log.Error("Taskbar layout", e);
                        failed = true;
                    }
                }
                Thread.Sleep(1000);
            }
        }

        static bool Moved(Known known)
        {
            try
            {
                for (int i = 0; i < known.Parts.Length; i++) if (known.Parts[i].Current.BoundingRectangle != known.Places[i]) return true;
                return false;
            }
            catch (Exception) { return true; } // the button is gone
        }

        static Known Read(IntPtr taskbar, CacheRequest request)
        {
            var layout = new TaskbarLayout();
            AutomationElementCollection items;
            var root = AutomationElement.FromHandle(taskbar);
            using (request.Activate()) items = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
            double widgetsLeft = 0, widgetsRight = 0;
            AutomationElement start = null, widgets = null, tray = null, last = null;
            foreach (AutomationElement item in items)
            {
                var r = item.Cached.BoundingRectangle;
                if (r.IsEmpty || r.Width <= 0) continue;
                string id = item.Cached.AutomationId, type = item.Cached.ClassName;
                if (id == "StartButton") { layout.StartLeft = (int)r.Left; start = item; }
                if (id == "WidgetsButton") { widgetsLeft = r.Left; widgetsRight = r.Right; widgets = item; }
                if (type.StartsWith("SystemTray."))
                {
                    if ((int)r.Left >= layout.TrayLeft) continue;
                    layout.TrayLeft = (int)r.Left;
                    tray = item;
                }
                else if ((id == "StartButton" || id == "TaskViewButton" || id == "SearchButton" || type.Contains("TaskListButton")) && (int)r.Right > layout.ButtonsRight)
                {
                    layout.ButtonsRight = (int)r.Right;
                    last = item;
                }
            }
            if (widgetsRight > 0 && widgetsLeft < layout.StartLeft) layout.WidgetsRight = (int)widgetsRight;
            var parts = new[] { start, widgets, tray, last }.Where(p => p != null).Distinct().ToArray();
            return new Known { Layout = layout, Parts = parts, Places = parts.Select(p => p.Cached.BoundingRectangle).ToArray(), ReadAt = DateTime.UtcNow };
        }
    }
}
