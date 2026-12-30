using System;
using System.Collections.Generic;
using System.Threading;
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
        readonly Dictionary<IntPtr, TaskbarLayout> layouts = new Dictionary<IntPtr, TaskbarLayout>();
        bool failed;

        public void Start() { new Thread(Run) { IsBackground = true, Name = "taskbar" }.Start(); }

        public TaskbarLayout Get(IntPtr taskbar)
        {
            lock (gate)
            {
                TaskbarLayout layout;
                return layouts.TryGetValue(taskbar, out layout) ? layout : null;
            }
        }

        void Run()
        {
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            request.Add(AutomationElement.AutomationIdProperty);
            request.Add(AutomationElement.ClassNameProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            while (true)
            {
                foreach (var taskbar in Native.Taskbars())
                {
                    try
                    {
                        var layout = Read(taskbar, request);
                        if (layout.StartLeft == int.MaxValue) continue; // Explorer is still loading
                        lock (gate) layouts[taskbar] = layout;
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

        static TaskbarLayout Read(IntPtr taskbar, CacheRequest request)
        {
            var layout = new TaskbarLayout();
            AutomationElementCollection items;
            var root = AutomationElement.FromHandle(taskbar);
            using (request.Activate()) items = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            double widgetsLeft = 0, widgetsRight = 0;
            foreach (AutomationElement item in items)
            {
                var r = item.Cached.BoundingRectangle;
                if (r.IsEmpty || r.Width <= 0) continue;
                string id = item.Cached.AutomationId, type = item.Cached.ClassName;
                if (id == "StartButton") layout.StartLeft = (int)r.Left;
                if (id == "WidgetsButton") { widgetsLeft = r.Left; widgetsRight = r.Right; }
                if (type.StartsWith("SystemTray.")) layout.TrayLeft = Math.Min(layout.TrayLeft, (int)r.Left);
                else if (id == "StartButton" || id == "TaskViewButton" || id == "SearchButton" || type.Contains("TaskListButton"))
                    layout.ButtonsRight = Math.Max(layout.ButtonsRight, (int)r.Right);
            }
            if (widgetsRight > 0 && widgetsLeft < layout.StartLeft) layout.WidgetsRight = (int)widgetsRight;
            return layout;
        }
    }
}
