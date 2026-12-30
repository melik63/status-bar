using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace StatusBar
{
    // Input fields shared by the windows.
    static class Ui
    {
        public static TextBox Field(string text, double width, int length, string name)
        {
            var box = new TextBox { Text = text, MaxLength = length, Margin = new Thickness(8, 0, 0, 0) };
            if (width > 0) box.Width = width;
            AutomationProperties.SetName(box, name);
            return box;
        }

        public static Button IconButton(string glyph, string name)
        {
            var button = new Button { Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons") }, Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), ToolTip = name };
            AutomationProperties.SetName(button, name);
            return button;
        }

        // The first element fills the row, the others stand to the right of it.
        public static DockPanel Row(FrameworkElement main, params FrameworkElement[] right)
        {
            var row = new DockPanel();
            foreach (var part in right.Reverse())
            {
                DockPanel.SetDock(part, Dock.Right);
                row.Children.Add(part);
            }
            row.Children.Add(main);
            return row;
        }

        public static void WeekDays(Panel panel, List<DayOfWeek> days, Action save)
        {
            for (int i = 1; i <= 7; i++)
            {
                var day = (DayOfWeek)(i % 7);
                var box = new ToggleButton { Content = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(day), IsChecked = days.Contains(day) };
                box.SetResourceReference(FrameworkElement.StyleProperty, "DayButton");
                RoutedEventHandler changed = (s, e) =>
                {
                    days.Remove(day);
                    if (box.IsChecked == true) days.Add(day);
                    save();
                };
                box.Checked += changed;
                box.Unchecked += changed;
                panel.Children.Add(box);
            }
        }

        public static string ClockText(int minutes) { return minutes < 0 ? "" : minutes / 60 + ":" + (minutes % 60).ToString("00"); }

        // "9:30", or only the hour when the text is complete. Empty text is -1.
        public static bool TryClock(string text, bool complete, out int minutes)
        {
            DateTime time;
            text = text.Trim();
            minutes = -1;
            if (text == "") return true;
            if (!DateTime.TryParseExact(text, complete ? new[] { "H:mm", "%H" } : new[] { "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return false;
            minutes = (int)time.TimeOfDay.TotalMinutes;
            return true;
        }

        public static void Clock(TextBox box, int value, bool canBeEmpty, Action<int> set)
        {
            box.Text = ClockText(value);
            box.PreviewTextInput += (s, e) => e.Handled = !e.Text.All(c => char.IsDigit(c) || c == ':');
            Action<bool> read = complete =>
            {
                int entered;
                if (!TryClock(box.Text, complete, out entered) || (entered < 0 && !canBeEmpty) || entered == value) return;
                value = entered;
                set(value);
            };
            box.TextChanged += (s, e) => read(false);
            box.LostKeyboardFocus += (s, e) => { read(true); box.Text = ClockText(value); };
        }
    }

    // The tasks of one day above the taskbar.
    class TaskFlyout : FlyoutBase
    {
        readonly TaskList tasks;
        readonly StackPanel list;
        readonly TextBox name, until;
        DateTime date;
        object shown;

        public TaskFlyout(TaskList taskList) : base("TaskFlyout.xaml")
        {
            tasks = taskList;
            list = Find<StackPanel>("List");
            name = Find<TextBox>("NewName");
            until = Find<TextBox>("NewUntil");
            Find<Button>("Back").Click += (s, e) => Go(date.AddDays(-1));
            Find<Button>("Forward").Click += (s, e) => Go(date.AddDays(1));
            Find<Button>("Plan").Click += (s, e) => { Hide(); PlanWindow.Open(tasks); };
            Find<Button>("Add").Click += (s, e) => Add();
            until.PreviewTextInput += (s, e) => e.Handled = !e.Text.All(c => char.IsDigit(c) || c == ':');
            foreach (var box in new[] { name, until }) box.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        }

        void Go(DateTime day)
        {
            date = day;
            Update();
        }

        void Add()
        {
            int minutes;
            if (string.IsNullOrWhiteSpace(name.Text)) { name.Focus(); return; }
            if (!Ui.TryClock(until.Text, true, out minutes)) { until.Focus(); until.SelectAll(); return; }
            tasks.Plan.Add(new PlanTask { Name = name.Text.Trim(), Until = minutes, Date = date, Zone = PlanClock.Zone.Id });
            tasks.PlanChanged();
            name.Text = until.Text = "";
            name.Focus();
            Update();
        }

        protected override void Opening() { date = TaskList.Today; }

        protected override void Fill()
        {
            var today = TaskList.Today;
            var now = PlanClock.Now;
            if (date < today && date < tasks.Oldest) date = today;
            var items = tasks.Get(date);
            bool light = Theme.SystemLight;
            var key = Tuple.Create(date, tasks.Version, light, today, items.Count(t => TaskList.State(t, date, now) == TaskState.Missed));
            if (key.Equals(shown)) return;
            shown = key;

            string prefix = date == today ? "Сегодня, " : date == today.AddDays(1) ? "Завтра, " : date == today.AddDays(-1) ? "Вчера, " : "";
            string text = prefix + date.ToString(prefix == "" ? "dddd, d MMMM" : "d MMMM");
            Find<TextBlock>("Title").Text = char.ToUpper(text[0]) + text.Substring(1);
            Find<TextBlock>("Count").Text = items.Count == 0 ? "Задач нет" : "Сделано " + items.Count(t => t.Done) + " из " + items.Count;
            Find<Button>("Back").IsEnabled = date > tasks.Oldest || date > today;
            Find<DockPanel>("New").Visibility = date < today ? Visibility.Collapsed : Visibility.Visible;

            int focused = list.Children.Cast<UIElement>().ToList().FindIndex(c => c.IsKeyboardFocusWithin);
            list.Children.Clear();
            foreach (var item in items)
            {
                var task = item;
                var state = TaskList.State(task, date, now);
                var title = new TextBlock { Text = task.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                if (task.Done) title.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                var time = new TextBlock { Text = task.Until < 0 ? "" : "до " + Ui.ClockText(task.Until), FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                time.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                if (state == TaskState.Missed)
                {
                    title.Foreground = time.Foreground = new SolidColorBrush(TaskText.Red);
                    if (task.Until < 0) time.Text = "не сделано";
                }
                var box = new CheckBox { Content = Ui.Row(title, time), IsChecked = task.Done, IsEnabled = date <= today };
                box.SetResourceReference(FrameworkElement.StyleProperty, "Check");
                AutomationProperties.SetName(box, task.Name);
                RoutedEventHandler changed = (s, e) => { tasks.SetDone(task, box.IsChecked == true); Update(); };
                box.Checked += changed;
                box.Unchecked += changed;
                list.Children.Add(box);
            }
            if (focused >= 0 && focused < list.Children.Count) list.Children[focused].Focus();
        }
    }

    // All tasks: weekly ones and those for one date.
    class PlanWindow
    {
        static PlanWindow open;

        readonly Window window = (Window)Theme.Load("Plan.xaml");
        readonly TaskList tasks;
        string zone;

        public static void Open(TaskList tasks)
        {
            if (open == null)
            {
                open = new PlanWindow(tasks);
                open.window.Closed += (s, e) => open = null;
                open.window.Show();
            }
            if (open.window.WindowState == WindowState.Minimized) open.window.WindowState = WindowState.Normal;
            open.window.Activate();
        }

        public static void ApplyTheme() { if (open != null) open.Paint(); }

        public static void ClockChanged() { if (open != null && open.zone != PlanClock.Zone.Id) open.ShowAll(); }

        void Paint()
        {
            Theme.Apply(window, Theme.AppsLight);
            Theme.TitleBar(window, Theme.AppsLight);
        }

        T Find<T>(string name) { return (T)window.FindName(name); }

        PlanWindow(TaskList taskList)
        {
            tasks = taskList;
            Paint();
            window.Icon = App.Icon;
            ShowAll();
            Find<Button>("AddWeekly").Click += (s, e) => Add(new PlanTask { Days = new List<DayOfWeek>(Settings.Current.WorkWeek) });
            Find<Button>("AddOnce").Click += (s, e) => Add(new PlanTask { Date = TaskList.Today });
            // Rows left without a name are of no use.
            window.Closed += (s, e) => { if (tasks.Plan.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name)) > 0) tasks.PlanChanged(); };
        }

        void ShowAll()
        {
            zone = PlanClock.Zone.Id;
            Find<TextBlock>("Clock").Text = "Время «до» указывается " + (Settings.Current.CityPlan && Settings.Current.City != null ? "по времени города " + Settings.Current.City.Name : "по часам этого ПК") + ". Если оно не задано, задачу можно сделать до конца дня.";
            Find<StackPanel>("Weekly").Children.Clear();
            Find<StackPanel>("Once").Children.Clear();
            foreach (var item in tasks.Plan.Select(t => new { Task = t, View = t.View() }).Where(i => i.View.Date == null || i.View.Date >= TaskList.Today)
                .OrderBy(i => i.View.Date).ThenBy(i => i.View.Until < 0 ? int.MaxValue : i.View.Until)) Show(item.Task);
        }

        void Add(PlanTask task)
        {
            task.Zone = PlanClock.Zone.Id;
            tasks.Plan.Add(task);
            Show(task).Focus();
        }

        TextBox Show(PlanTask task)
        {
            var view = task.View();
            Action changed = () => { task.Take(view); tasks.PlanChanged(); };
            var name = Ui.Field(task.Name, 0, 100, "Название задачи");
            name.Margin = new Thickness(0);
            name.Tag = "Название задачи";
            name.TextChanged += (s, e) => { task.Name = name.Text; tasks.PlanChanged(); };
            var until = Ui.Field("", 72, 5, "Сделать до");
            Ui.Clock(until, view.Until, true, v => { view.Until = v; changed(); });
            var label = new TextBlock { Text = "до", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var remove = Ui.IconButton("\uE74D", "Удалить задачу");
            var content = new StackPanel();
            var card = new Border { Child = content, Padding = new Thickness(16, 12, 16, 12) };
            card.SetResourceReference(FrameworkElement.StyleProperty, "CardBox");
            var list = Find<StackPanel>(task.Date == null ? "Weekly" : "Once");

            if (task.Date == null)
            {
                content.Children.Add(Ui.Row(name, label, until, remove));
                var days = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-4, 8, 0, 0) };
                Ui.WeekDays(days, view.Days, changed);
                content.Children.Add(days);
            }
            else
            {
                var date = Ui.Field(DateText(view), 108, 10, "Дата задачи");
                date.TextChanged += (s, e) => ReadDate(view, date.Text, changed);
                date.LostKeyboardFocus += (s, e) => date.Text = DateText(view);
                content.Children.Add(Ui.Row(name, date, label, until, remove));
            }
            remove.Click += (s, e) =>
            {
                tasks.Plan.Remove(task);
                tasks.PlanChanged();
                list.Children.Remove(card);
            };
            list.Children.Add(card);
            return name;
        }

        static string DateText(PlanTask view) { return view.Date.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture); }

        static void ReadDate(PlanTask view, string text, Action changed)
        {
            DateTime entered;
            if (!DateTime.TryParseExact(text.Trim(), new[] { "d.M.yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out entered) || entered < TaskList.Today || entered == view.Date) return;
            view.Date = entered;
            changed();
        }
    }
}
