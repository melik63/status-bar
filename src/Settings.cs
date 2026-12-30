using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Xml;

namespace StatusBar
{
    static class AppData
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "status-bar");

        // Null when there is no file or it cannot be read; a damaged file is kept as .bad.
        public static T Load<T>(string path, string error) where T : class
        {
            if (!File.Exists(path)) return null;
            try { using (var stream = File.OpenRead(path)) return (T)new DataContractSerializer(typeof(T)).ReadObject(stream); }
            catch (Exception e)
            {
                Log.Error(error, e);
                try { File.Copy(path, path + ".bad", true); } catch (Exception) { }
                return null;
            }
        }

        public static void Save<T>(string path, T data, string error)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string temp = path + ".tmp";
                using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Indent = true })) new DataContractSerializer(typeof(T)).WriteObject(writer, data);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e) { Log.Error(error, e); }
        }
    }

    // Errors only.
    static class Log
    {
        static readonly object Gate = new object();

        public static void Error(string where, Exception e)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(AppData.Folder);
                    string path = Path.Combine(AppData.Folder, "status-bar.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 200000) File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + where + ": " + e + Environment.NewLine);
                }
            }
            catch (Exception) { }
        }
    }

    [DataContract(Namespace = "")]
    class City
    {
        [DataMember] public string Name;
        [DataMember] public string Region;
        [DataMember] public string Country;
        [DataMember] public string TimeZone;
        [DataMember] public double Latitude;
        [DataMember] public double Longitude;

        public string Details { get { return string.IsNullOrEmpty(Region) || Region == Name ? Country : Region + ", " + Country; } }
    }

    enum BarPosition { Left, BeforeStart, BeforeTray }
    enum TimeStyle { System, H24, H12 }
    enum DateStyle { None, Short, Weekday, Long }

    [DataContract(Namespace = "")]
    class Settings
    {
        [DataMember] public City City;
        [DataMember] public BarPosition Position;
        [DataMember] public bool AllMonitors;
        [DataMember] public bool ShowClock;
        [DataMember] public TimeStyle TimeStyle;
        [DataMember] public bool Seconds;
        [DataMember] public DateStyle DateStyle;
        [DataMember] public bool ShowWeather;
        [DataMember] public int WeatherMinutes;
        [DataMember] public bool ShowWork;
        [DataMember] public double WorkHours;
        [DataMember] public double RestHours; // a rest that lets a new working day begin
        [DataMember] public bool ShowTasks;
        [DataMember] public bool CityPlan; // tasks and breaks by the clock of the city
        [DataMember] public List<CalendarAccount> Calendars;
        [DataMember] public bool MeetingRemind;
        [DataMember] public int MeetingMinutes;
        [DataMember] public bool MeetingSound;
        [DataMember] public bool MeetingsInRing;
        [DataMember] public bool ShowRest;
        [DataMember] public int RestEvery;  // minutes at the PC before a rest
        [DataMember] public int RestLength; // minutes
        [DataMember] public bool RestRemind;
        [DataMember] public bool RestNotify;
        [DataMember] public bool RestSound;
        [DataMember] public List<DayOfWeek> WorkWeek;
        [DataMember] public List<FixedBreak> Breaks;

        public const int MinWeatherMinutes = 5, MaxWeatherMinutes = 1440, MinRestEvery = 1, MaxRestEvery = 480, MinRestLength = 1, MaxRestLength = 120, MinMeetingMinutes = 0, MaxMeetingMinutes = 120;
        public const double MinWorkHours = 0.5, MaxWorkHours = 24, MinRestHours = 1, MaxRestHours = 24;

        public static Settings Current = new Settings();
        public static event Action Changed;

        static readonly string FilePath = Path.Combine(AppData.Folder, "settings.xml");

        public Settings() { Defaults(); }

        [OnDeserializing] void OnDeserializing(StreamingContext context) { Defaults(); }

        void Defaults()
        {
            City = new City { Name = "Москва", Region = "Москва", Country = "Россия", TimeZone = "Europe/Moscow", Latitude = 55.75222, Longitude = 37.61556 };
            ShowClock = true;
            DateStyle = DateStyle.Short;
            ShowWeather = true;
            WeatherMinutes = 60;
            ShowWork = true;
            WorkHours = 9;
            RestHours = 5;
            ShowTasks = true;
            Calendars = new List<CalendarAccount>();
            MeetingRemind = MeetingSound = true;
            MeetingMinutes = 10;
            ShowRest = true;
            RestEvery = 55;
            RestLength = 5;
            RestRemind = true;
            WorkWeek = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            Breaks = new List<FixedBreak>();
        }

        public static void Load()
        {
            Current = AppData.Load<Settings>(FilePath, "Settings are damaged, defaults are used") ?? Current;
            if (Current.City == null) Current.City = new Settings().City;
            Current.WeatherMinutes = Math.Max(MinWeatherMinutes, Math.Min(MaxWeatherMinutes, Current.WeatherMinutes));
            Current.WorkHours = Math.Max(MinWorkHours, Math.Min(MaxWorkHours, Current.WorkHours));
            Current.RestHours = Math.Max(MinRestHours, Math.Min(MaxRestHours, Current.RestHours));
            Current.MeetingMinutes = Math.Max(MinMeetingMinutes, Math.Min(MaxMeetingMinutes, Current.MeetingMinutes));
            Current.RestEvery = Math.Max(MinRestEvery, Math.Min(MaxRestEvery, Current.RestEvery));
            Current.RestLength = Math.Max(MinRestLength, Math.Min(MaxRestLength, Current.RestLength));
        }

        public static void Save()
        {
            AppData.Save(FilePath, Current, "Settings are not saved");
            if (Changed != null) Changed();
        }
    }
}
