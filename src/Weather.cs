using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;

namespace StatusBar
{
    enum Sky { Clear, PartlyCloudy, Cloudy, Fog, Drizzle, Rain, HeavyRain, Sleet, Snow, HeavySnow, Thunder }

    // Answer of api.open-meteo.com.
    [DataContract]
    class Forecast
    {
        [DataContract]
        public class CurrentPart
        {
            [DataMember(Name = "temperature_2m")] public double Temperature;
            [DataMember(Name = "apparent_temperature")] public double Feels;
            [DataMember(Name = "relative_humidity_2m")] public double Humidity;
            [DataMember(Name = "wind_speed_10m")] public double Wind;
            [DataMember(Name = "weather_code")] public int Code;
            [DataMember(Name = "is_day")] public int IsDay;
        }

        [DataContract]
        public class HourlyPart
        {
            [DataMember(Name = "time")] public string[] Time;
            [DataMember(Name = "temperature_2m")] public double?[] Temperature;
            [DataMember(Name = "weather_code")] public int?[] Code;
            [DataMember(Name = "is_day")] public int?[] IsDay;
            [DataMember(Name = "precipitation_probability")] public double?[] Rain;
        }

        [DataContract]
        public class DailyPart
        {
            [DataMember(Name = "time")] public string[] Time;
            [DataMember(Name = "weather_code")] public int?[] Code;
            [DataMember(Name = "temperature_2m_max")] public double?[] Max;
            [DataMember(Name = "temperature_2m_min")] public double?[] Min;
            [DataMember(Name = "precipitation_probability_max")] public double?[] Rain;
        }

        [DataMember(Name = "current", IsRequired = true)] public CurrentPart Current;
        [DataMember(Name = "hourly", IsRequired = true)] public HourlyPart Hourly;
        [DataMember(Name = "daily", IsRequired = true)] public DailyPart Daily;

        [DataMember] public string Place;    // not in the answer: the city this forecast belongs to
        [DataMember] public DateTime Loaded; // UTC

        public static DateTime ParseTime(string text) { return DateTime.Parse(text, CultureInfo.InvariantCulture); }
    }

    static class WeatherText
    {
        public static string Degrees(double value)
        {
            int t = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            return (t > 0 ? "+" : t < 0 ? "\u2212" : "") + Math.Abs(t) + "°";
        }

        // WMO weather codes.
        public static Sky Sky(int code)
        {
            switch (code)
            {
                case 0: return StatusBar.Sky.Clear;
                case 1: case 2: return StatusBar.Sky.PartlyCloudy;
                case 45: case 48: return StatusBar.Sky.Fog;
                case 51: case 53: case 55: return StatusBar.Sky.Drizzle;
                case 56: case 57: case 66: case 67: return StatusBar.Sky.Sleet;
                case 61: case 63: case 80: case 81: return StatusBar.Sky.Rain;
                case 65: case 82: return StatusBar.Sky.HeavyRain;
                case 71: case 73: case 77: case 85: return StatusBar.Sky.Snow;
                case 75: case 86: return StatusBar.Sky.HeavySnow;
                case 95: case 96: case 99: return StatusBar.Sky.Thunder;
                default: return StatusBar.Sky.Cloudy;
            }
        }

        public static string Describe(int code)
        {
            switch (code)
            {
                case 0: return "Ясно";
                case 1: return "Малооблачно";
                case 2: return "Переменная облачность";
                case 3: return "Пасмурно";
                case 45: return "Туман";
                case 48: return "Туман с изморозью";
                case 51: case 53: case 55: return "Морось";
                case 56: case 57: return "Ледяная морось";
                case 61: return "Небольшой дождь";
                case 63: return "Дождь";
                case 65: return "Сильный дождь";
                case 66: case 67: return "Ледяной дождь";
                case 71: return "Небольшой снег";
                case 73: return "Снег";
                case 75: return "Сильный снег";
                case 77: return "Снежные зёрна";
                case 80: case 81: return "Ливень";
                case 82: return "Сильный ливень";
                case 85: return "Снегопад";
                case 86: return "Сильный снегопад";
                case 95: return "Гроза";
                case 96: case 99: return "Гроза с градом";
                default: return "Нет описания";
            }
        }
    }

    // Loads the forecast in the background and keeps the last one between starts.
    class WeatherService
    {
        static readonly string CachePath = Path.Combine(AppData.Folder, "weather.json");
        static readonly int[] RetryMinutes = { 1, 2, 5, 10, 15 };

        public static string Endpoint = "https://api.open-meteo.com/v1/forecast";

        Forecast forecast;
        DateTime retryAt = DateTime.MinValue;
        int failures;
        bool loading;

        public bool Loading { get { return loading; } }
        public bool Failed { get { return failures > 0; } }

        // The forecast for the chosen city, or null.
        public Forecast Forecast
        {
            get { return forecast != null && Settings.Current.City != null && forecast.Place == Place(Settings.Current.City) ? forecast : null; }
        }

        // Old data stays on the screen, but dimmed.
        public bool Stale { get { return Forecast != null && Age > TimeSpan.FromMinutes(Math.Max(120, 2 * Settings.Current.WeatherMinutes + 30)); } }

        TimeSpan Age { get { return (DateTime.UtcNow - forecast.Loaded).Duration(); } } // the clock may be moved back

        static string Place(City city) { return string.Format(CultureInfo.InvariantCulture, "{0:0.####},{1:0.####}", city.Latitude, city.Longitude); }

        public void LoadCache()
        {
            try { if (File.Exists(CachePath)) using (var stream = File.OpenRead(CachePath)) forecast = Read(stream); }
            catch (Exception e) { Log.Error("Saved weather", e); }
        }

        public void SettingsChanged()
        {
            if (Forecast == null) { failures = 0; retryAt = DateTime.MinValue; }
        }

        // Called on every tick.
        public void Update()
        {
            var s = Settings.Current;
            if (loading || s.City == null || !s.ShowWeather || DateTime.UtcNow < retryAt) return;
            if (failures == 0 && Forecast != null && Age < TimeSpan.FromMinutes(s.WeatherMinutes)) return;
            Load(s.City);
        }

        public void Reload()
        {
            if (!loading && Settings.Current.City != null) Load(Settings.Current.City);
        }

        async void Load(City city)
        {
            loading = true;
            try
            {
                var loaded = await Task.Run(() => Download(city));
                forecast = loaded;
                failures = 0;
                retryAt = DateTime.MinValue;
            }
            catch (Exception e)
            {
                if (failures == 0) Log.Error("Weather", e); // one record per outage
                retryAt = DateTime.UtcNow.AddMinutes(RetryMinutes[Math.Min(failures, RetryMinutes.Length - 1)]);
                failures++;
            }
            finally { loading = false; }
        }

        static Forecast Read(Stream stream) { return (Forecast)new DataContractJsonSerializer(typeof(Forecast)).ReadObject(stream); }

        static Forecast Download(City city)
        {
            var request = (HttpWebRequest)WebRequest.Create(Endpoint + string.Format(CultureInfo.InvariantCulture, "?latitude={0:0.####}&longitude={1:0.####}", city.Latitude, city.Longitude)
                + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,wind_speed_10m"
                + "&hourly=temperature_2m,weather_code,is_day,precipitation_probability"
                + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max"
                + "&wind_speed_unit=ms&timezone=auto&forecast_days=4");
            request.UserAgent = "status-bar";
            request.Timeout = request.ReadWriteTimeout = 40000;
            Forecast result;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream()) result = Read(stream);
            result.Place = Place(city);
            result.Loaded = DateTime.UtcNow;
            try
            {
                Directory.CreateDirectory(AppData.Folder);
                using (var file = File.Create(CachePath)) new DataContractJsonSerializer(typeof(Forecast)).WriteObject(file, result);
            }
            catch (Exception e) { Log.Error("Weather is not saved", e); }
            return result;
        }
    }
}
