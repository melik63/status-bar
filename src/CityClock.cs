using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace StatusBar
{
    static class CityClock
    {
        static string cachedId;
        static TimeZoneInfo cachedZone;

        // The PC time zone is used until a city is chosen.
        public static TimeZoneInfo Zone(City city)
        {
            if (city == null || string.IsNullOrEmpty(city.TimeZone)) return TimeZoneInfo.Local;
            if (city.TimeZone == cachedId) return cachedZone;
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(Native.WindowsZone(city.TimeZone) ?? city.TimeZone); }
            catch (Exception e)
            {
                Log.Error("Time zone " + city.TimeZone, e);
                zone = TimeZoneInfo.Local;
            }
            cachedId = city.TimeZone;
            cachedZone = zone;
            return zone;
        }

        public static DateTime Now(City city) { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone(city)); }

        public static string Time(DateTime t, TimeStyle style, bool seconds)
        {
            var format = CultureInfo.CurrentCulture.DateTimeFormat;
            if (style == TimeStyle.H24) return t.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);
            if (style == TimeStyle.H12) return t.ToString(seconds ? "h:mm:ss tt" : "h:mm tt", CultureInfo.InvariantCulture);
            return t.ToString(seconds ? format.LongTimePattern : format.ShortTimePattern);
        }

        public static string Date(DateTime t, DateStyle style)
        {
            if (style == DateStyle.Short) return t.ToString("d");
            if (style == DateStyle.Weekday) return t.ToString("ddd, d MMM").TrimEnd('.');
            if (style == DateStyle.Long) return t.ToString("d MMMM yyyy");
            return "";
        }

        public static string Difference(City city)
        {
            var now = DateTime.UtcNow;
            var diff = Zone(city).GetUtcOffset(now) - TimeZoneInfo.Local.GetUtcOffset(now);
            if (diff == TimeSpan.Zero) return "Совпадает со временем на этом ПК";
            string text = Math.Abs(diff.Hours + diff.Days * 24) + " ч" + (diff.Minutes != 0 ? " " + Math.Abs(diff.Minutes) + " мин" : "");
            return (diff > TimeSpan.Zero ? "На " + text + " больше" : "На " + text + " меньше") + ", чем на этом ПК";
        }
    }

    // The clock of the tasks and fixed breaks: this PC or the city. Each of them keeps the time zone in which it was entered.
    static class PlanClock
    {
        public static TimeZoneInfo Zone { get { return Settings.Current.CityPlan ? CityClock.Zone(Settings.Current.City) : TimeZoneInfo.Local; } }

        public static DateTime Now { get { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone); } }

        // No zone means this PC.
        public static TimeZoneInfo Find(string id)
        {
            try { return string.IsNullOrEmpty(id) ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception) { return TimeZoneInfo.Local; }
        }

        public static DateTime ToUtc(DateTime time, string zone)
        {
            var from = Find(zone);
            time = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
            return TimeZoneInfo.ConvertTimeToUtc(from.IsInvalidTime(time) ? time.AddHours(1) : time, from); // the hour skipped by summer time
        }

        // The same moment on the chosen clock.
        public static DateTime Show(DateTime time, string zone) { return Find(zone).Id == Zone.Id ? time : TimeZoneInfo.ConvertTimeFromUtc(ToUtc(time, zone), Zone); }
    }

    static class CitySearch
    {
        [DataContract] class Response { [DataMember(Name = "results")] public List<Item> Results; }
        [DataContract] class Item
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "admin1")] public string Region;
            [DataMember(Name = "country")] public string Country;
            [DataMember(Name = "timezone")] public string TimeZone;
            [DataMember(Name = "latitude")] public double Latitude;
            [DataMember(Name = "longitude")] public double Longitude;
        }

        public static List<City> Find(string text)
        {
            var request = (HttpWebRequest)WebRequest.Create("https://geocoding-api.open-meteo.com/v1/search?count=10&language=ru&format=json&name=" + Uri.EscapeDataString(text));
            request.UserAgent = "status-bar";
            request.Timeout = 30000;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream())
            {
                var data = (Response)new DataContractJsonSerializer(typeof(Response)).ReadObject(stream);
                return (data.Results ?? new List<Item>()).Where(i => !string.IsNullOrEmpty(i.TimeZone)).Select(i => new City
                {
                    Name = i.Name, Region = i.Region, Country = i.Country, TimeZone = i.TimeZone, Latitude = i.Latitude, Longitude = i.Longitude
                }).ToList();
            }
        }
    }
}
