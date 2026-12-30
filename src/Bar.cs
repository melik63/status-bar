using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace StatusBar
{
    // One piece of the bar. New content is added as another block in the Bar constructor.
    abstract class Block
    {
        public abstract FrameworkElement View { get; }
        public abstract bool Enabled { get; }
        public abstract void Update();
        public virtual string Hint { get { return null; } }
        public virtual bool Click() { return false; } // true: the panel must not open

        // The text of the native taskbar clock.
        protected static TextBlock Line() { return new TextBlock { LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight }; }
    }

    // Time with small weather under it. When the date is shown, it takes the second line and the weather moves next to the time.
    class CityBlock : Block
    {
        readonly WeatherService weather;
        readonly Grid grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock time = Line(), date = Line(), temperature = Line();
        readonly Image icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 0) };
        readonly StackPanel weatherLine = new StackPanel { Orientation = Orientation.Horizontal, Height = 16 };

        public CityBlock(WeatherService service)
        {
            weather = service;
            weatherLine.Children.Add(icon);
            weatherLine.Children.Add(temperature);
            for (int i = 0; i < 2; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            }
            Grid.SetRow(date, 1);
            Grid.SetColumnSpan(date, 2);
            foreach (var part in new UIElement[] { time, date, weatherLine }) grid.Children.Add(part);
        }

        bool HasWeather { get { return Settings.Current.ShowWeather && (weather.Forecast != null || weather.Loading); } }

        public override FrameworkElement View { get { return grid; } }
        public override bool Enabled { get { return Settings.Current.ShowClock || HasWeather; } }

        static void Show(UIElement element, bool visible) { element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }

        public override void Update()
        {
            var s = Settings.Current;
            bool hasDate = s.ShowClock && s.DateStyle != DateStyle.None, beside = hasDate && HasWeather;
            var now = CityClock.Now(s.City);
            time.Text = CityClock.Time(now, s.TimeStyle, s.Seconds);
            date.Text = CityClock.Date(now, s.DateStyle);
            Show(time, s.ShowClock);
            Show(date, hasDate);
            Show(weatherLine, HasWeather);
            Grid.SetRow(weatherLine, beside ? 0 : 1);
            Grid.SetColumn(weatherLine, beside ? 1 : 0);
            weatherLine.Margin = new Thickness(beside ? 8 : 0, 0, 0, 0);
            time.HorizontalAlignment = date.HorizontalAlignment = weatherLine.HorizontalAlignment = grid.HorizontalAlignment =
                s.Position == BarPosition.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            if (!HasWeather) return;
            Show(icon, weather.Forecast != null);
            if (weather.Forecast == null)
            {
                temperature.Text = "…";
                weatherLine.Opacity = 1;
                return;
            }
            var current = weather.Forecast.Current;
            icon.Source = WeatherIcon.Get(current.Code, current.IsDay != 0);
            temperature.Text = WeatherText.Degrees(current.Temperature);
            weatherLine.Opacity = weather.Stale ? 0.5 : 1;
        }
    }

    class WorkBlock : Block
    {
        readonly WorkTracker work;
        readonly Ring ring = new Ring(30, 4.5) { VerticalAlignment = VerticalAlignment.Center };

        public WorkBlock(WorkTracker tracker) { work = tracker; }

        public override FrameworkElement View { get { return ring; } }
        public override bool Enabled { get { return Settings.Current.ShowWork; } }
        public override string Hint { get { return "За ПК: " + WorkText.Duration(work.Get(work.Today)) + " из " + WorkText.Duration(TimeSpan.FromHours(Settings.Current.WorkHours)) + (work.Today < DateTime.Today ? "\n" + WorkText.NoRest(work.Today) : ""); } }

        public override void Update()
        {
            double hours = work.Get(work.Today).TotalHours, norm = Settings.Current.WorkHours;
            ring.Set(hours / norm, WorkText.Shade(hours, norm, Theme.SystemLight));
        }
    }

    // Fills towards the next rest, then calls for it with "!", and counts the rest down.
    class RestBlock : Block
    {
        readonly RestTracker rest;
        readonly Ring ring = new Ring(22, 3.5);
        readonly TextBlock sign = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Grid grid = new Grid { VerticalAlignment = VerticalAlignment.Center };

        public RestBlock(RestTracker tracker)
        {
            rest = tracker;
            grid.Children.Add(ring);
            grid.Children.Add(sign);
        }

        public override FrameworkElement View { get { return grid; } }
        public override bool Enabled { get { return Settings.Current.ShowRest; } }

        public override string Hint
        {
            get
            {
                var current = rest.Current;
                return current != null ? "Отдых: осталось " + RestText.Left(current)
                    : rest.Due != null ? RestText.Title(rest.Due) + " (" + rest.Due.Minutes + " мин). Нажмите на «!»" : "До отдыха " + WorkText.Duration(RestText.ToRest(rest.Worked));
            }
        }

        public override bool Click()
        {
            if (rest.Due == null) return false;
            rest.Begin();
            return true;
        }

        void Show(double value, Color color, string text, double size)
        {
            ring.Set(value, color);
            if (sign.Text != text) sign.Text = text;
            sign.FontSize = size;
            sign.FontWeight = FontWeights.Bold;
            var brush = sign.Foreground as SolidColorBrush;
            if (brush == null || brush.Color != color) sign.Foreground = new SolidColorBrush(color);
        }

        public override void Update()
        {
            bool light = Theme.SystemLight;
            var current = rest.Current;
            if (current != null) Show(RestText.Share(current), RestText.Blue(light), RestText.MinutesLeft(current).ToString(), RestText.MinutesLeft(current) > 99 ? 7 : 9);
            else if (rest.Due != null) Show(1, RestText.Alarm(rest.Due.Waiting, light), "!", 13);
            else Show(rest.Worked.TotalMinutes / Settings.Current.RestEvery, RestText.Quiet(light), "", 13);
        }
    }

    // One part of the circle for each task of today: green is done, red is missed. A click opens the list.
    class TaskBlock : Block
    {
        readonly TaskList tasks;
        readonly MeetingService meetings;
        readonly Action open;
        readonly PartRing ring = new PartRing(22, 3.5);
        readonly TextBlock sign = new TextBlock { Text = "\uE73E", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Grid grid = new Grid { VerticalAlignment = VerticalAlignment.Center };

        public TaskBlock(TaskList list, MeetingService service, Action click)
        {
            tasks = list;
            meetings = service;
            open = click;
            sign.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            grid.Children.Add(ring);
            grid.Children.Add(sign);
        }

        public override FrameworkElement View { get { return grid; } }
        public override bool Enabled { get { return Settings.Current.ShowTasks; } }
        public override string Hint
        {
            get
            {
                var next = meetings.On(TaskList.Today).FirstOrDefault(m => !m.AllDay && !m.IsOver);
                return TaskText.Summary(tasks.Get(TaskList.Today), PlanClock.Now) + (next == null ? "" : "\nВстреча: " + next.Name + ", " + next.Time);
            }
        }

        public override bool Click()
        {
            open();
            return true;
        }

        public override void Update()
        {
            var now = PlanClock.Now;
            var green = TaskText.Green(Theme.SystemLight);
            var parts = tasks.Get(now.Date).Select(t => new { Time = t.Until < 0 ? int.MaxValue : t.Until, State = TaskList.State(t, now.Date, now) });
            // A meeting turns green by itself when it is over.
            if (Settings.Current.MeetingsInRing)
                parts = parts.Concat(meetings.On(now.Date).Where(m => !m.AllDay).Select(m => new { Time = (int)(m.To - now.Date).TotalMinutes, State = m.IsOver ? TaskState.Done : TaskState.Waiting })).OrderBy(p => p.Time);
            ring.Set(parts.Select(p => p.State).Select(s => s == TaskState.Done ? green : s == TaskState.Missed ? TaskText.Red : (Color?)null).ToArray());
        }
    }

    // Transparent window lying over one taskbar.
    class Bar : Window
    {
        readonly IntPtr taskbar;
        readonly List<Block> blocks;
        readonly Border plate = new Border { Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        readonly ToolTip tip = new ToolTip();
        IntPtr handle;
        Native.Rect placed;

        public event Action<Bar> Clicked, MenuRequested, TasksClicked;

        public Bar(IntPtr taskbar, WeatherService weather, WorkTracker work, RestTracker rest, TaskList tasks, MeetingService meetings)
        {
            blocks = new List<Block> { new CityBlock(weather), new WorkBlock(work), new RestBlock(rest), new TaskBlock(tasks, meetings, () => TasksClicked(this)) };
            this.taskbar = taskbar;
            Title = "status-bar";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // alpha 1 keeps the whole area clickable
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);
            SetResourceReference(ForegroundProperty, "Text");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) }; // the native clock sits 1 px above the centre
            foreach (var block in blocks) row.Children.Add(block.View);
            plate.Child = row;
            Content = plate;
            plate.ToolTip = tip;
            MouseEnter += (s, e) => { Paint(); ShowHint(); };
            MouseLeave += (s, e) => Paint();
            MouseLeftButtonDown += (s, e) => Paint();
            MouseLeftButtonUp += (s, e) => { Paint(); if (!BlockClicked(e)) Clicked(this); };
            MouseRightButtonUp += (s, e) => MenuRequested(this);
            ApplyTheme();
            Paint();
        }

        public Native.Rect Bounds { get { return placed; } }

        public void ApplyTheme() { Theme.Apply(this, Theme.SystemLight); }

        // The area of a block reaches half of the gap to its neighbour and the full height of the bar.
        bool BlockClicked(MouseEventArgs e)
        {
            foreach (var block in blocks)
            {
                double x = block.Enabled ? e.GetPosition(block.View).X : -100;
                if (x >= -6 && x <= block.View.ActualWidth + 8) return block.Click();
            }
            return false;
        }

        void Paint()
        {
            if (!IsMouseOver)
            {
                plate.Background = Brushes.Transparent;
                plate.BorderBrush = Brushes.Transparent;
                return;
            }
            plate.SetResourceReference(Border.BackgroundProperty, Mouse.LeftButton == MouseButtonState.Pressed ? "BarPressed" : "BarHover");
            plate.SetResourceReference(Border.BorderBrushProperty, "BarBorder");
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
        }

        void ShowHint()
        {
            var city = Settings.Current.City;
            string hint = (city == null ? "Город не выбран" : city.Name) + "\n" + CityClock.Now(city).ToString("D");
            foreach (var block in blocks) if (block.Enabled && block.Hint != null) hint += "\n" + block.Hint;
            if (!hint.Equals(tip.Content)) tip.Content = hint;
        }

        void Fill()
        {
            bool first = true;
            foreach (var block in blocks)
            {
                block.View.Visibility = block.Enabled ? Visibility.Visible : Visibility.Collapsed;
                if (!block.Enabled) continue;
                block.View.Margin = new Thickness(first ? 0 : 12, 0, 0, 0);
                first = false;
                block.Update();
            }
            if (IsMouseOver) ShowHint();
        }

        // Called several times a second. full: the content too, not only the place.
        public void Refresh(TaskbarLayout layout, bool full)
        {
            Native.Rect area;
            bool visible = layout != null && blocks.Any(b => b.Enabled) && Native.GetWindowRect(taskbar, out area) && OnScreen(area) && !Covered(area);
            if (!visible) { Hide(); return; }
            Native.GetWindowRect(taskbar, out area);

            double scale = Native.GetDpiForWindow(taskbar) / 96.0;
            Height = area.Height / scale;
            if (full || !IsVisible)
            {
                Fill();
                plate.Measure(new Size(double.PositiveInfinity, Height));
                Width = Math.Ceiling(plate.DesiredSize.Width);
            }
            int width = (int)Math.Ceiling(Width * scale);
            int? x = layout.Place(Settings.Current.Position, area.Left, width, (int)Math.Round(8 * scale));
            if (x == null) { Hide(); return; }
            if (!IsVisible) Show();

            Native.Rect now;
            Native.GetWindowRect(handle, out now);
            if (now.Left != x.Value || now.Top != area.Top)
                Native.SetWindowPos(handle, Native.HWND_TOPMOST, x.Value, area.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
            Native.GetWindowRect(handle, out placed);
            KeepAbove();
        }

        // Explorer raises the taskbar when it is clicked.
        public void KeepAbove()
        {
            if (handle == IntPtr.Zero || !IsVisible) return;
            for (var h = Native.GetWindow(taskbar, 3); h != IntPtr.Zero; h = Native.GetWindow(h, 3)) // GW_HWNDPREV
                if (h == handle) return;
            Native.SetWindowPos(handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        // An auto-hidden taskbar slides out of its monitor.
        bool OnScreen(Native.Rect area)
        {
            if (!Native.IsWindowVisible(taskbar)) return false;
            var monitor = Native.Monitor(Native.MonitorFromWindow(taskbar, 2)).Monitor;
            return area.Height > 0 && area.Bottom <= monitor.Bottom + 2 && area.Top >= monitor.Top - 2;
        }

        // A full screen window hides the taskbar completely; menus and tips hide only a part of it.
        bool Covered(Native.Rect area)
        {
            int y = area.Top + area.Height / 2;
            foreach (int x in new[] { area.Right - 4, area.Left + area.Width / 2, area.Left + 2 })
            {
                var top = Native.GetAncestor(Native.WindowFromPoint(new Native.Point { X = x, Y = y }), 2); // GA_ROOT
                if (top == taskbar) return false;
            }
            return true;
        }
    }
}
