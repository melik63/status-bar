using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace StatusBar
{
    class App : Application
    {
        const string OpenEvent = @"Local\status-bar-open";

        readonly Dictionary<IntPtr, Bar> bars = new Dictionary<IntPtr, Bar>();
        readonly TaskbarWatcher watcher = new TaskbarWatcher();
        readonly WeatherService weather = new WeatherService();
        readonly WorkTracker work = new WorkTracker();
        readonly TaskList tasks = new TaskList();
        TaskFlyout taskFlyout;
        Action onBalloon;
        RestTracker rest;
        bool restShown;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        Native.WinEventProc onForeground; // kept alive for the hook
        IntPtr hook;
        long shownSecond;
        int shownVersion;
        Flyout flyout;
        ContextMenu menu;
        HwndSource menuOwner;

        public static BitmapFrame Icon { get; private set; }
        public static readonly MeetingService Meetings = new MeetingService();

        [STAThread]
        static void Main(string[] arguments)
        {
            if (arguments.Contains("/forget")) { Secret.DeleteAll(); return; } // the uninstaller removes the passwords
            bool first;
            using (new Mutex(true, @"Local\status-bar", out first))
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEvent))
            {
                if (!first)
                {
                    Native.AllowSetForegroundWindow(-1);
                    signal.Set();
                    return;
                }
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Crash", e.ExceptionObject as Exception);
                new App().Launch(signal);
            }
        }

        void Launch(EventWaitHandle signal)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // the drivers of the video cards would take most of the memory
            DispatcherUnhandledException += (s, e) => { Log.Error("Interface", e.Exception); e.Handled = true; };
            Resources.MergedDictionaries.Add((ResourceDictionary)Theme.Load("Styles.xaml"));
            using (var stream = Resource("status-bar.ico")) Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Settings.Load();
            weather.LoadCache();
            work.Start();
            tasks.Load();
            Meetings.Start();
            rest = new RestTracker(work);
            restShown = Settings.Current.ShowRest;

            // A window that takes the foreground so that the menu closes on a click elsewhere.
            menuOwner = new HwndSource(new HwndSourceParameters("status-bar-menu") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW });
            menuOwner.AddHook(OnMessage);
            flyout = new Flyout(weather, work, rest);
            taskFlyout = new TaskFlyout(tasks, Meetings);
            menu = new ContextMenu { Placement = PlacementMode.MousePoint };
            menu.Items.Add(Item("План задач", () => PlanWindow.Open(tasks)));
            menu.Items.Add(Item("Настройки", SettingsWindow.Open));
            menu.Items.Add(Item("Выход", Shutdown));

            using (var stream = Resource("status-bar.ico")) tray.Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            tray.Text = "status-bar";
            tray.MouseUp += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Right) ShowMenu();
                if (e.Button == Forms.MouseButtons.Left) { Native.Point p; Native.GetCursorPos(out p); flyout.Toggle(p.X - 202); }
            };
            tray.Visible = true;
            tray.BalloonTipClicked += (s, e) => { if (onBalloon != null) onBalloon(); };
            rest.Came += due => { if (Settings.Current.RestSound) SystemSounds.Asterisk.Play(); if (Settings.Current.RestNotify) Notify(due); };
            rest.Ignored += due => { if (Settings.Current.RestRemind) Notify(due); };
            Meetings.Soon += Notify;
            rest.Ended += () =>
            {
                if (Settings.Current.RestSound) SystemSounds.Asterisk.Play();
                if (Settings.Current.RestNotify) { onBalloon = null; Native.Balloon(tray, "Отдых закончен", "Отсчёт работы пошёл."); }
            };

            Settings.Changed += weather.SettingsChanged;
            Settings.Changed += work.SettingsChanged;
            Settings.Changed += () =>
            {
                if (Settings.Current.ShowRest && !restShown) work.WatchRests();
                restShown = Settings.Current.ShowRest;
                rest.Update();
                tasks.Update();
                PlanWindow.ClockChanged();
                SettingsWindow.ClockChanged();
            };
            Settings.Changed += () => Refresh(true);
            SystemEvents.UserPreferenceChanged += (s, e) => { if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke((Action)ApplyTheme); };
            ApplyTheme();
            watcher.Start();
            onForeground = (h, ev, w, o, c, t, ms) => { watcher.Hurry(); foreach (var bar in bars.Values) bar.KeepAbove(); };
            hook = Native.SetWinEventHook(3, 3, IntPtr.Zero, onForeground, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            timer.Tick += (s, e) => Tick();
            timer.Start();
            new Thread(() => { while (signal.WaitOne()) Dispatcher.BeginInvoke((Action)SettingsWindow.Open); }) { IsBackground = true }.Start();

            SessionEnding += (s, e) => work.Close();
            Exit += (s, e) => { work.Close(); Native.UnhookWinEvent(hook); tray.Visible = false; tray.Dispose(); };
            Run();
        }

        // The place of the bar is checked on every tick, its content once a second or while the user is looking at it.
        void Tick()
        {
            long second = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
            int version = tasks.Version + Meetings.Version;
            bool full = second != shownSecond || version != shownVersion || flyout.IsOpen || taskFlyout.IsOpen || bars.Values.Any(b => b.IsMouseOver);
            if (full)
            {
                shownSecond = second;
                shownVersion = version;
                work.Update();
                rest.Update();
                tasks.Update();
                Meetings.Update();
                weather.Update();
            }
            Refresh(full);
            if (!full) return;
            flyout.Update();
            taskFlyout.Update();
        }

        void Notify(Meeting meeting)
        {
            if (Settings.Current.MeetingSound) SystemSounds.Asterisk.Play();
            string link = meeting.Link ?? meeting.Site;
            onBalloon = () => Ui.Go(link);
            int minutes = (int)Math.Ceiling((meeting.Start - DateTime.UtcNow).TotalMinutes);
            Native.Balloon(tray, meeting.Name, (minutes > 0 ? "Через " + minutes + " мин, " : "Сейчас, ") + meeting.Time + (string.IsNullOrWhiteSpace(meeting.Place) || meeting.Place.Trim() == meeting.Link ? "" : "\n" + meeting.Place.Trim())
                + (meeting.Link == null ? "" : "\nНажмите, чтобы подключиться."));
        }

        void Notify(RestDue due)
        {
            onBalloon = () => { if (rest.Due != null) rest.Begin(); };
            Native.Balloon(tray, RestText.Title(due), "Отдохните " + WorkText.Duration(TimeSpan.FromMinutes(due.Minutes)) + ". Нажмите, чтобы начать отдых.");
        }

        static System.IO.Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        // The installer closes the program with WM_CLOSE.
        IntPtr OnMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == 0x0010) { handled = true; Shutdown(); }
            return IntPtr.Zero;
        }

        static MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (s, e) => action();
            return item;
        }

        void ShowMenu()
        {
            Native.SetForegroundWindow(menuOwner.Handle);
            menu.IsOpen = true;
        }

        void ApplyTheme()
        {
            Theme.Reset();
            Theme.Apply(menu, Theme.SystemLight);
            flyout.ApplyTheme();
            taskFlyout.ApplyTheme();
            PlanWindow.ApplyTheme();
            SettingsWindow.ApplyTheme();
            foreach (var bar in bars.Values) bar.ApplyTheme();
        }

        void Refresh(bool full)
        {
            var wanted = Native.Taskbars();
            if (!Settings.Current.AllMonitors) wanted = wanted.Take(1).ToList();
            foreach (var gone in bars.Keys.Except(wanted).ToList())
            {
                bars[gone].Close();
                bars.Remove(gone);
            }
            foreach (var taskbar in wanted)
            {
                Bar bar;
                if (!bars.TryGetValue(taskbar, out bar))
                {
                    bars[taskbar] = bar = new Bar(taskbar, weather, work, rest, tasks, Meetings);
                    bar.Clicked += b => flyout.Toggle(b.Bounds.Left - 12);
                    bar.TasksClicked += b => taskFlyout.Toggle(b.Bounds.Left - 12);
                    bar.MenuRequested += b => ShowMenu();
                }
                bar.Refresh(watcher.Get(taskbar), full);
            }
        }
    }
}
