using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace StatusBar
{
    class CityItem
    {
        public City City;
        public string Title { get { return City.Name; } }
        public string Name { get { return City.Name + ", " + City.Details; } }
        public string Details { get { return City.Details + " · " + CityClock.Time(CityClock.Now(City), Settings.Current.TimeStyle, false); } }
    }

    class SettingsWindow
    {
        static SettingsWindow open;

        readonly Window window = (Window)Theme.Load("Settings.xaml");
        readonly DispatcherTimer delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly TextBox query;
        readonly ListBox results;
        readonly TextBlock status;
        int searches;
        string zone;

        public static void Open()
        {
            if (open == null)
            {
                open = new SettingsWindow();
                open.window.Closed += (s, e) => open = null;
                open.window.Show();
            }
            if (open.window.WindowState == WindowState.Minimized) open.window.WindowState = WindowState.Normal;
            open.window.Activate();
        }

        public static void ApplyTheme()
        {
            if (open == null) return;
            Theme.Apply(open.window, Theme.AppsLight);
            Theme.TitleBar(open.window, Theme.AppsLight);
        }

        T Find<T>(string name) { return (T)window.FindName(name); }

        SettingsWindow()
        {
            Theme.Apply(window, Theme.AppsLight);
            Theme.TitleBar(window, Theme.AppsLight);
            window.Icon = App.Icon;
            var s = Settings.Current;

            query = Find<TextBox>("CityQuery");
            results = Find<ListBox>("CityResults");
            status = Find<TextBlock>("CityStatus");
            query.TextChanged += (o, e) => { delay.Stop(); delay.Start(); };
            query.PreviewKeyDown += (o, e) =>
            {
                if (e.Key == Key.Down && results.Items.Count > 0) { results.SelectedIndex = -1; ((UIElement)results.ItemContainerGenerator.ContainerFromIndex(0)).Focus(); e.Handled = true; }
                if (e.Key == Key.Enter && results.Items.Count > 0) { Choose((CityItem)results.Items[0]); e.Handled = true; }
            };
            delay.Tick += (o, e) => { delay.Stop(); Search(); };
            results.PreviewMouseLeftButtonUp += (o, e) => Choose(results.SelectedItem as CityItem);
            results.PreviewKeyDown += (o, e) => { if (e.Key == Key.Enter) Choose((Keyboard.FocusedElement as ListBoxItem ?? new ListBoxItem()).Content as CityItem); };
            window.Closed += (o, e) => delay.Stop();
            ShowCity();

            var sample = new DateTime(DateTime.Today.Year, DateTime.Today.Month, DateTime.Today.Day, 15, 20, 0);
            Combo("TimeStyle", s.TimeStyle, v => s.TimeStyle = v,
                Option(TimeStyle.System, "Как в Windows (" + CityClock.Time(sample, TimeStyle.System, false) + ")"),
                Option(TimeStyle.H24, "24 часа (" + CityClock.Time(sample, TimeStyle.H24, false) + ")"),
                Option(TimeStyle.H12, "12 часов (" + CityClock.Time(sample, TimeStyle.H12, false) + ")"));
            Combo("DateStyle", s.DateStyle, v => s.DateStyle = v,
                Option(DateStyle.None, "Не показывать"),
                Option(DateStyle.Short, CityClock.Date(sample, DateStyle.Short)),
                Option(DateStyle.Weekday, CityClock.Date(sample, DateStyle.Weekday)),
                Option(DateStyle.Long, CityClock.Date(sample, DateStyle.Long)));
            Combo("Position", s.Position, v => s.Position = v,
                Option(BarPosition.Left, "У левого края"),
                Option(BarPosition.BeforeStart, "Рядом с «Пуском»"),
                Option(BarPosition.BeforeTray, "Справа, перед треем"));
            Toggle("ShowClock", s.ShowClock, v => s.ShowClock = v);
            Toggle("Seconds", s.Seconds, v => s.Seconds = v);
            Toggle("AllMonitors", s.AllMonitors, v => s.AllMonitors = v);
            Toggle("ShowWeather", s.ShowWeather, v => s.ShowWeather = v);
            Toggle("ShowWork", s.ShowWork, v => s.ShowWork = v);
            Toggle("ShowTasks", s.ShowTasks, v => s.ShowTasks = v);
            Toggle("MeetingRemind", s.MeetingRemind, v => s.MeetingRemind = v);
            Toggle("MeetingSound", s.MeetingSound, v => s.MeetingSound = v);
            Toggle("MeetingsInRing", s.MeetingsInRing, v => s.MeetingsInRing = v);
            Number("MeetingMinutes", Settings.MinMeetingMinutes, Settings.MaxMeetingMinutes, s.MeetingMinutes, false, v => s.MeetingMinutes = (int)v);
            ShowCalendars();
            Toggle("ShowRest", s.ShowRest, v => s.ShowRest = v);
            Toggle("RestRemind", s.RestRemind, v => s.RestRemind = v);
            Toggle("RestNotify", s.RestNotify, v => s.RestNotify = v);
            Toggle("RestSound", s.RestSound, v => s.RestSound = v);
            Number("RestEvery", Settings.MinRestEvery, Settings.MaxRestEvery, s.RestEvery, false, v => s.RestEvery = (int)v);
            Number("RestLength", Settings.MinRestLength, Settings.MaxRestLength, s.RestLength, false, v => s.RestLength = (int)v);
            Ui.WeekDays(Find<StackPanel>("WorkWeek"), s.WorkWeek, Settings.Save);
            Combo("PlanClock", s.CityPlan, v => s.CityPlan = v, Option(false, "Этот ПК"), Option(true, "Город виджета"));
            ShowBreaks();
            Find<Button>("AddBreak").Click += (o, e) =>
            {
                var item = new FixedBreak { Name = s.Breaks.Count == 0 ? "Обед" : "Перерыв", Start = s.Breaks.Count == 0 ? 13 * 60 : 16 * 60, Minutes = s.Breaks.Count == 0 ? 60 : 15, Zone = PlanClock.Zone.Id };
                s.Breaks.Add(item);
                Settings.Save();
                AddBreak(item);
            };
            Number("WeatherMinutes", Settings.MinWeatherMinutes, Settings.MaxWeatherMinutes, s.WeatherMinutes, false, v => s.WeatherMinutes = (int)v);
            Number("RestHours", Settings.MinRestHours, Settings.MaxRestHours, s.RestHours, true, v => s.RestHours = v);
            Number("WorkHours", Settings.MinWorkHours, Settings.MaxWorkHours, s.WorkHours, true, v => s.WorkHours = v);
        }

        public static void ClockChanged() { if (open != null && open.zone != PlanClock.Zone.Id) open.ShowBreaks(); }

        void ShowBreaks()
        {
            zone = PlanClock.Zone.Id;
            Find<StackPanel>("Breaks").Children.Clear();
            foreach (var item in Settings.Current.Breaks) AddBreak(item);
        }

        void AddBreak(FixedBreak item)
        {
            var s = Settings.Current;
            var list = Find<StackPanel>("Breaks");
            var name = Ui.Field(item.Name, 0, 30, "Название перерыва");
            var start = Ui.Field("", 72, 5, "Начало перерыва");
            var minutes = Ui.Field("", 60, 3, "Длительность перерыва, минут");
            var remove = Ui.IconButton("\uE74D", "Удалить перерыв");
            name.Margin = new Thickness(0);
            var row = Ui.Row(name, start, minutes, new TextBlock { Text = "мин", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, remove);
            row.Margin = new Thickness(0, 0, 0, 8);
            list.Children.Add(row);

            name.TextChanged += (o, e) => { item.Name = name.Text.Trim(); Settings.Save(); };
            Ui.Clock(start, item.ShownStart, false, v => { item.Start = v; item.Zone = PlanClock.Zone.Id; Settings.Save(); });
            Number(minutes, FixedBreak.MinMinutes, FixedBreak.MaxMinutes, item.Minutes, false, v => item.Minutes = (int)v);
            remove.Click += (o, e) =>
            {
                s.Breaks.Remove(item);
                Settings.Save();
                list.Children.Remove(row);
            };
        }

        void Number(string name, double min, double max, double value, bool fraction, Action<double> set) { Number(Find<TextBox>(name), min, max, value, fraction, set); }

        // The password stays only in its field until the connection, then in the Windows Credential Manager.
        void ShowCalendars()
        {
            var service = Find<ComboBox>("CalendarService");
            var address = Find<TextBox>("CalendarAddress");
            var user = Find<TextBox>("CalendarUser");
            var password = Find<PasswordBox>("CalendarPassword");
            var info = Find<TextBlock>("CalendarInfo");
            foreach (var item in CalendarService.All) service.Items.Add(new ComboBoxItem { Content = item.Title, Tag = item });
            Func<CalendarService> chosen = () => (CalendarService)((ComboBoxItem)service.SelectedItem).Tag;
            service.SelectionChanged += (s, e) =>
            {
                bool link = chosen().Kind == CalendarKind.Link;
                address.Visibility = chosen().Server == null ? Visibility.Visible : Visibility.Collapsed;
                address.Tag = link ? "Ссылка на календарь" : chosen().Kind == CalendarKind.Zimbra ? "Адрес веб-почты" : "Адрес сервера";
                user.Visibility = Find<Grid>("CalendarPasswordBox").Visibility = link ? Visibility.Collapsed : Visibility.Visible;
                Find<TextBlock>("CalendarHint").Text = chosen().Hint;
                info.Visibility = Visibility.Collapsed;
            };
            service.SelectedIndex = 0;
            password.PasswordChanged += (s, e) => Find<TextBlock>("CalendarPasswordHint").Visibility = password.Password == "" ? Visibility.Visible : Visibility.Collapsed;

            var list = Find<StackPanel>("Calendars");
            var states = new Dictionary<CalendarAccount, TextBlock>();
            Action show = null;
            show = () =>
            {
                list.Children.Clear();
                states.Clear();
                foreach (var item in Settings.Current.Calendars)
                {
                    var account = item;
                    var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 10, 0, 10) };
                    text.Children.Add(new TextBlock { Text = account.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                    var state = new TextBlock();
                    state.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
                    text.Children.Add(state);
                    states[account] = state;
                    var remove = new Button { Content = "Отключить", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                    remove.Click += (s, e) => { App.Meetings.Disconnect(account); show(); };
                    var card = new Border { Child = Ui.Row(text, remove) };
                    card.SetResourceReference(FrameworkElement.StyleProperty, "CardBox");
                    list.Children.Add(card);
                }
            };
            Action refresh = () => { foreach (var state in states) state.Value.Text = App.Meetings.Status(state.Key); };
            show();
            refresh();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, e) => refresh();
            timer.Start();
            window.Closed += (s, e) => { timer.Stop(); password.Clear(); };

            Action connect = () =>
            {
                bool link = chosen().Kind == CalendarKind.Link;
                var uri = MeetingService.Address(chosen().Server ?? address.Text);
                string problem = uri == null ? (link ? "Вставьте ссылку на календарь, она начинается с https://" : "Введите адрес, например mail.company.ru") : !link && (user.Text.Trim() == "" || password.Password == "") ? "Введите логин и пароль" : null;
                if (problem == null)
                {
                    try { App.Meetings.Connect(chosen(), uri, link ? "link" : user.Text.Trim(), link ? uri.AbsoluteUri : password.Password); }
                    catch (System.ComponentModel.Win32Exception e) { Log.Error("Credential Manager", e); problem = "Windows не сохранила пароль: " + e.Message; }
                }
                info.Text = problem ?? "";
                info.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
                if (problem != null) return;
                password.Clear();
                address.Text = user.Text = "";
                show();
                refresh();
            };
            Find<Button>("CalendarConnect").Click += (s, e) => connect();
            password.KeyDown += (s, e) => { if (e.Key == Key.Enter) connect(); };
        }

        // Saved as soon as the number is valid; a wrong one is replaced with the last valid number on leaving the field.
        static void Number(TextBox box, double min, double max, double value, bool fraction, Action<double> set)
        {
            box.Text = value.ToString();
            box.PreviewTextInput += (s, e) => e.Handled = !e.Text.All(c => char.IsDigit(c) || (fraction && (c == ',' || c == '.')));
            box.TextChanged += (s, e) =>
            {
                double entered;
                if (!double.TryParse(box.Text.Replace(',', '.'), fraction ? NumberStyles.AllowDecimalPoint : NumberStyles.None, CultureInfo.InvariantCulture, out entered) || entered < min || entered > max || entered == value) return;
                value = entered;
                set(value);
                Settings.Save();
            };
            box.LostKeyboardFocus += (s, e) => box.Text = value.ToString();
        }

        static KeyValuePair<T, string> Option<T>(T value, string text) { return new KeyValuePair<T, string>(value, text); }

        void Combo<T>(string name, T value, Action<T> set, params KeyValuePair<T, string>[] options)
        {
            var box = Find<ComboBox>(name);
            foreach (var option in options) box.Items.Add(new ComboBoxItem { Content = option.Value, Tag = option.Key });
            box.SelectedIndex = Array.FindIndex(options, o => o.Key.Equals(value));
            box.SelectionChanged += (s, e) => { set((T)((ComboBoxItem)box.SelectedItem).Tag); Settings.Save(); };
        }

        void Toggle(string name, bool value, Action<bool> set)
        {
            var box = Find<CheckBox>(name);
            box.IsChecked = value;
            RoutedEventHandler changed = (s, e) => { set(box.IsChecked == true); Settings.Save(); };
            box.Checked += changed;
            box.Unchecked += changed;
        }

        void ShowCity()
        {
            var city = Settings.Current.City;
            Find<TextBlock>("CityName").Text = city == null ? "Город не выбран" : city.Name;
            Find<TextBlock>("CityDetails").Text = city == null ? "Пока показывается время этого ПК" : city.Details + ". " + CityClock.Difference(city);
        }

        async void Search()
        {
            int id = ++searches;
            string text = query.Text.Trim();
            results.Visibility = Visibility.Collapsed;
            results.Items.Clear();
            if (text.Length < 2) { Status(null); return; }
            Status("Поиск...");
            List<City> cities = null;
            try { cities = await Task.Run(() => CitySearch.Find(text)); }
            catch (Exception e) { Log.Error("City search", e); }
            if (id != searches) return; // a newer search is running
            if (cities == null) { Status("Не удалось найти: нет связи с сервисом. Проверьте интернет и повторите."); return; }
            if (cities.Count == 0) { Status("Ничего не найдено. Проверьте название."); return; }
            Status(null);
            foreach (var city in cities) results.Items.Add(new CityItem { City = city });
            results.Visibility = Visibility.Visible;
        }

        void Status(string text)
        {
            status.Text = text ?? "";
            status.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void Choose(CityItem item)
        {
            if (item == null) return;
            Settings.Current.City = item.City;
            Settings.Save();
            query.Text = "";
            delay.Stop();
            searches++;
            results.Items.Clear();
            results.Visibility = Visibility.Collapsed;
            Status(null);
            ShowCity();
        }
    }

    // A panel above the taskbar.
    abstract class FlyoutBase
    {
        readonly Window window;
        DateTime hiddenAt;

        protected FlyoutBase(string xaml)
        {
            window = (Window)Theme.Load(xaml);
            window.Deactivated += (s, e) => Hide();
            window.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Hide(); };
            ApplyTheme();
        }

        protected T Find<T>(string name) { return (T)window.FindName(name); }

        public bool IsOpen { get { return window.IsVisible; } }

        protected abstract void Fill();
        protected virtual void Opening() { }

        public void ApplyTheme() { Theme.Apply(window, Theme.SystemLight); }

        protected void Hide()
        {
            if (!window.IsVisible) return;
            hiddenAt = DateTime.UtcNow;
            window.Hide();
        }

        public void Update()
        {
            if (!window.IsVisible) return;
            Fill();
            var work = Native.Monitor(Native.MonitorFromWindow(new WindowInteropHelper(window).Handle, 2)).Work;
            window.UpdateLayout();
            Native.Rect size;
            Native.GetWindowRect(new WindowInteropHelper(window).Handle, out size);
            // The panel grows upwards.
            if (window.Opacity == 1 && size.Bottom != work.Bottom)
                Native.SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, size.Left, work.Bottom - size.Height, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 4);
        }

        // Opens above the given point (physical pixels), inside the work area.
        public void Toggle(int x)
        {
            // The click that opened the panel again has already closed it.
            if (window.IsVisible || (DateTime.UtcNow - hiddenAt).TotalMilliseconds < 300) { Hide(); return; }
            Native.Point point;
            Native.GetCursorPos(out point);
            var work = Native.Monitor(Native.MonitorFromPoint(point, 2)).Work;
            var handle = new WindowInteropHelper(window).EnsureHandle();
            Native.SetWindowPos(handle, IntPtr.Zero, work.Left, work.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 4);
            window.Opacity = 0;
            Opening();
            window.Show();
            Update();
            window.UpdateLayout();
            Native.Rect size;
            Native.GetWindowRect(handle, out size);
            int left = Math.Max(work.Left, Math.Min(x, work.Right - size.Width));
            Native.SetWindowPos(handle, IntPtr.Zero, left, work.Bottom - size.Height, 0, 0, Native.SWP_NOSIZE | 4);
            window.Opacity = 1;
            window.Activate();
        }
    }

    // Time, work, rest and weather.
    class Flyout : FlyoutBase
    {
        readonly WeatherService weather;
        readonly WorkTracker work;
        readonly RestTracker rest;
        readonly Ring ring = new Ring(48, 6), restRing = new Ring(48, 6);
        readonly TextBlock city, time, date, difference;
        object shown, shownWork;

        public Flyout(WeatherService service, WorkTracker tracker, RestTracker restTracker) : base("Flyout.xaml")
        {
            weather = service;
            work = tracker;
            rest = restTracker;
            Find<ContentControl>("RestRing").Content = restRing;
            Find<Button>("RestButton").Click += (s, e) => { if (rest.Current == null) rest.Begin(); else rest.Finish(); };
            Find<ContentControl>("WorkRing").Content = ring;
            Find<Button>("Reload").Click += (s, e) => weather.Reload();
            city = Find<TextBlock>("City");
            time = Find<TextBlock>("Time");
            date = Find<TextBlock>("Date");
            difference = Find<TextBlock>("Difference");
            Find<Button>("OpenSettings").Click += (s, e) => { Hide(); SettingsWindow.Open(); };
        }

        static TextBlock Text(string text, bool secondary, HorizontalAlignment align)
        {
            var block = new TextBlock { Text = text, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };
            if (secondary) block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            return block;
        }

        static string Chance(double? percent) { return percent >= 10 ? Math.Round(percent.Value) + "%" : ""; }

        static void Put(Grid grid, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        void ShowWork()
        {
            var s = Settings.Current;
            Find<StackPanel>("Work").Visibility = s.ShowWork ? Visibility.Visible : Visibility.Collapsed;
            if (!s.ShowWork) return;
            bool light = Theme.SystemLight;
            var today = work.Today;
            var done = work.Get(today);
            var norm = TimeSpan.FromHours(s.WorkHours);
            bool noRest = today < DateTime.Today;
            var key = Tuple.Create(today, (int)done.TotalMinutes, norm, light, noRest);
            if (key.Equals(shownWork)) return;
            shownWork = key;

            ring.Set(done.TotalHours / s.WorkHours, WorkText.Shade(done.TotalHours, s.WorkHours, light));
            Find<TextBlock>("WorkToday").Text = "За ПК " + WorkText.Duration(done) + " из " + WorkText.Duration(norm);
            Find<TextBlock>("WorkLeft").Text = done < norm ? "До нормы " + WorkText.Duration(norm - TimeSpan.FromMinutes((int)done.TotalMinutes)) : "Сверх нормы " + WorkText.Duration(done - norm);
            Find<TextBlock>("WorkNoRest").Text = WorkText.NoRest(today);
            Find<TextBlock>("WorkNoRest").Visibility = noRest ? Visibility.Visible : Visibility.Collapsed;

            const double full = 44;
            var week = Find<UniformGrid>("Week");
            week.Children.Clear();
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var days = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).ToList();
            double top = Math.Max(s.WorkHours, days.Max(d => work.Get(d).TotalHours));
            foreach (var day in days)
            {
                double hours = work.Get(day).TotalHours;
                var column = new Grid { Height = full };
                var track = new Border { Width = 14, Height = full * s.WorkHours / top, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Bottom };
                track.SetResourceReference(Border.BackgroundProperty, "RingTrack");
                column.Children.Add(track);
                if (hours > 0) column.Children.Add(new Border
                {
                    Width = 14, Height = Math.Max(2, full * hours / top), CornerRadius = new CornerRadius(hours * full / top < 6 ? 1 : 3), VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(WorkText.Shade(hours, s.WorkHours, light))
                });
                var cell = new StackPanel { Background = Brushes.Transparent, ToolTip = day > today ? null : day.ToString("d MMMM") + ": " + WorkText.Duration(work.Get(day)) };
                cell.Children.Add(column);
                var name = Text(day.ToString("ddd"), day != today, HorizontalAlignment.Center);
                name.FontSize = 12;
                name.Margin = new Thickness(0, 4, 0, 0);
                if (day == today) name.FontWeight = FontWeights.SemiBold;
                cell.Children.Add(name);
                week.Children.Add(cell);
            }
        }

        void ShowRest()
        {
            var s = Settings.Current;
            Find<StackPanel>("Rest").Visibility = s.ShowRest ? Visibility.Visible : Visibility.Collapsed;
            if (!s.ShowRest) return;
            bool light = Theme.SystemLight;
            var current = rest.Current;
            var due = rest.Due;
            var worked = rest.Worked;
            TimeSpan wait;
            var next = RestTracker.NextBreak(s, DateTime.UtcNow, out wait);
            string title, details = "Без отдыха " + WorkText.Duration(worked);
            if (current != null)
            {
                var left = current.End - DateTime.UtcNow;
                title = "Отдых: " + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00");
                details = "Потом снова пойдёт работа";
                restRing.Set(RestText.Share(current), RestText.Blue(light));
            }
            else if (due != null)
            {
                title = RestText.Title(due);
                restRing.Set(1, RestText.Alarm(due.Waiting, light));
            }
            else
            {
                title = "До отдыха " + WorkText.Duration(RestText.ToRest(worked));
                restRing.Set(worked.TotalMinutes / s.RestEvery, RestText.Quiet(light));
            }
            Find<TextBlock>("RestTitle").Text = title;
            Find<TextBlock>("RestDetails").Text = details;
            Find<TextBlock>("RestNext").Text = next == null ? "" : (string.IsNullOrWhiteSpace(next.Name) ? "Перерыв" : next.Name) + " через " + WorkText.Duration(TimeSpan.FromMinutes(Math.Ceiling(wait.TotalMinutes)));
            Find<TextBlock>("RestNext").Visibility = next == null ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("RestButton").Content = current == null ? "Отдохнуть" : "Закончить";
        }

        void ShowWeather(DateTime now)
        {
            var s = Settings.Current;
            bool on = s.ShowWeather && s.City != null;
            Find<StackPanel>("Weather").Visibility = Find<Button>("Reload").Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) return;
            var f = weather.Forecast;
            Find<StackPanel>("WeatherData").Visibility = f == null ? Visibility.Collapsed : Visibility.Visible;
            var at = f == null ? now : TimeZoneInfo.ConvertTimeFromUtc(f.Loaded.ToUniversalTime(), CityClock.Zone(s.City));
            string loaded = f == null ? "" : "Обновлено " + CityClock.Time(at, s.TimeStyle, false) + (at.Date == now.Date ? "" : ", " + at.ToString("d MMM"));
            Find<TextBlock>("WeatherStatus").Text = weather.Loading ? (f == null ? "Загрузка погоды..." : "Обновление...")
                : weather.Failed ? "Нет связи с сервисом погоды, повторю позже. " + loaded : loaded + " · Open-Meteo";
            var key = f == null ? null : Tuple.Create(f, now.Date.AddHours(now.Hour), s.TimeStyle);
            if (f == null || key.Equals(shown)) return;
            shown = key;

            Find<Image>("Icon").Source = WeatherIcon.Get(f.Current.Code, f.Current.IsDay != 0);
            Find<TextBlock>("Temperature").Text = WeatherText.Degrees(f.Current.Temperature);
            Find<TextBlock>("Description").Text = WeatherText.Describe(f.Current.Code);
            Find<TextBlock>("Feels").Text = "Ощущается как " + WeatherText.Degrees(f.Current.Feels);
            Find<TextBlock>("Air").Text = "Ветер " + f.Current.Wind.ToString("0.#") + " м/с · Влажность " + Math.Round(f.Current.Humidity) + "%";

            var hours = Find<UniformGrid>("Hours");
            hours.Children.Clear();
            var h = f.Hourly;
            for (int i = 0; i < h.Time.Length && hours.Children.Count < 7; i++)
            {
                var time = Forecast.ParseTime(h.Time[i]);
                if (time <= now || h.Temperature[i] == null || h.Code[i] == null) continue;
                var cell = new StackPanel();
                cell.Children.Add(Text(s.TimeStyle == TimeStyle.H12 ? time.ToString("h tt", CultureInfo.InvariantCulture) : time.ToString("HH:mm"), true, HorizontalAlignment.Center));
                cell.Children.Add(new Image { Source = WeatherIcon.Get(h.Code[i].Value, h.IsDay[i] != 0), Width = 26, Height = 26, Margin = new Thickness(0, 5, 0, 3) });
                cell.Children.Add(Text(WeatherText.Degrees(h.Temperature[i].Value), false, HorizontalAlignment.Center));
                var chance = Text(Chance(h.Rain[i]), true, HorizontalAlignment.Center);
                foreach (var small in new[] { (TextBlock)cell.Children[0], chance }) small.FontSize = 12;
                cell.Children.Add(chance);
                hours.Children.Add(cell);
            }
            var chances = hours.Children.Cast<StackPanel>().Select(c => (TextBlock)c.Children[3]).ToList();
            if (chances.All(c => c.Text == "")) foreach (var c in chances) c.Visibility = Visibility.Collapsed;

            var days = Find<StackPanel>("Days");
            days.Children.Clear();
            var d = f.Daily;
            for (int i = 0; i < d.Time.Length && days.Children.Count < 3; i++)
            {
                var day = Forecast.ParseTime(d.Time[i]);
                if (day < now.Date || d.Code[i] == null || d.Max[i] == null || d.Min[i] == null) continue;
                var row = new Grid { Height = 32 };
                foreach (double width in new double[] { 0, 48, 34, 48, 48 })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
                string name = day == now.Date ? "Сегодня" : day == now.Date.AddDays(1) ? "Завтра" : day.ToString("dddd");
                Put(row, Text(char.ToUpper(name[0]) + name.Substring(1), false, HorizontalAlignment.Left), 0);
                Put(row, Text(Chance(d.Rain[i]), true, HorizontalAlignment.Right), 1);
                Put(row, new Image { Source = WeatherIcon.Get(d.Code[i].Value, true), Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Right }, 2);
                Put(row, Text(WeatherText.Degrees(d.Max[i].Value), false, HorizontalAlignment.Right), 3);
                Put(row, Text(WeatherText.Degrees(d.Min[i].Value), true, HorizontalAlignment.Right), 4);
                days.Children.Add(row);
            }
        }

        protected override void Fill()
        {
            var s = Settings.Current;
            var now = CityClock.Now(s.City);
            city.Text = s.City == null ? "Город не выбран" : s.City.Name;
            time.Text = CityClock.Time(now, s.TimeStyle, true);
            date.Text = now.ToString("dddd, d MMMM yyyy");
            difference.Text = s.City == null ? "Показывается время этого ПК. Выберите город в настройках." : CityClock.Difference(s.City);
            ShowWork();
            ShowRest();
            ShowWeather(now);
        }
    }
}
