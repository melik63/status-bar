using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StatusBar
{
    // A calendar file by its link: "secret address" in Google, a published calendar in Outlook. The link itself is the secret.
    class LinkClient : ICalendarSource
    {
        const int MaxBytes = 30000000;

        public List<Meeting> Load(NetworkCredential secret, DateTime from, DateTime to)
        {
            var request = (HttpWebRequest)WebRequest.Create(secret.Password);
            request.UserAgent = "Mozilla/5.0 (compatible; status-bar)"; // Outlook refuses unknown programs
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Timeout = request.ReadWriteTimeout = 40000;
            using (var response = request.GetResponse())
            using (var stream = response.GetResponseStream())
            {
                string text = Http.Text(stream, MaxBytes);
                if (text.IndexOf("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) < 0) throw new CalendarException("NOT_CALENDAR", "no calendar in the answer");
                return ICalendar.Read(text, from, to, null);
            }
        }
    }

    static class Http
    {
        public static string Text(Stream stream, int limit)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[65536];
                for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    memory.Write(buffer, 0, read);
                    if (memory.Length > limit) throw new CalendarException("TOO_BIG", limit + " bytes");
                }
                return Encoding.UTF8.GetString(memory.ToArray());
            }
        }
    }

    // Yandex, iCloud, Mail.ru, Nextcloud and others. Only reads: PROPFIND and REPORT.
    class CalDavClient : ICalendarSource
    {
        static readonly XNamespace D = "DAV:", C = "urn:ietf:params:xml:ns:caldav";
        const int MaxBytes = 30000000;

        readonly Uri server;
        List<Uri> calendars;

        public CalDavClient(string address) { server = new Uri(address); }

        // The password may go only to the given server. iCloud keeps calendars on its other servers like p01-caldav.icloud.com.
        public static bool Trusted(Uri server, Uri other)
        {
            if (other.Scheme != server.Scheme) return false;
            if (string.Equals(other.Host, server.Host, StringComparison.OrdinalIgnoreCase)) return other.Port == server.Port;
            const string Apple = ".icloud.com";
            return other.Port == server.Port && server.Host.EndsWith(Apple, StringComparison.OrdinalIgnoreCase) && other.Host.EndsWith(Apple, StringComparison.OrdinalIgnoreCase);
        }

        XDocument Send(string method, Uri address, int depth, XElement body, NetworkCredential user, out Uri final)
        {
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Trusted(server, address)) throw new CalendarException("OTHER_SERVER", address.Host);
                var request = (HttpWebRequest)WebRequest.Create(address);
                request.Method = method;
                request.UserAgent = "status-bar";
                request.ContentType = "application/xml; charset=utf-8";
                request.Headers["Depth"] = depth.ToString();
                request.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user.UserName + ":" + user.Password));
                request.AllowAutoRedirect = false;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.Timeout = request.ReadWriteTimeout = 40000;
                var data = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body.ToString(SaveOptions.DisableFormatting));
                using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException e)
                {
                    response = e.Response as HttpWebResponse;
                    if (response == null) throw;
                }
                using (response)
                {
                    int code = (int)response.StatusCode;
                    if (code == 401) throw new CalendarException("account.AUTH_FAILED", address.Host);
                    if (code >= 300 && code < 400 && response.Headers["Location"] != null) { address = new Uri(address, response.Headers["Location"]); continue; }
                    if (code != 207) throw new CalendarException(code >= 500 ? "SERVER" : code == 403 ? "FORBIDDEN" : "NOT_CALENDAR", method + " " + address.AbsolutePath + ": " + code);
                    final = address;
                    using (var stream = response.GetResponseStream())
                    {
                        try { return XDocument.Load(XmlReader.Create(new StringReader(Http.Text(stream, MaxBytes)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false })); }
                        catch (XmlException e) { throw new CalendarException("NOT_CALENDAR", e.Message); }
                    }
                }
            }
            throw new CalendarException("NOT_CALENDAR", "too many redirects");
        }

        static XElement Ask(params XName[] names)
        {
            return new XElement(D + "propfind", new XAttribute(XNamespace.Xmlns + "d", D), new XAttribute(XNamespace.Xmlns + "c", C), new XElement(D + "prop", names.Select(n => new XElement(n))));
        }

        static Uri Reference(XContainer node, XName name, Uri address)
        {
            var link = node.Descendants(name).Select(e => e.Element(D + "href")).FirstOrDefault(e => e != null && e.Value.Trim() != "");
            return link == null ? null : new Uri(address, link.Value.Trim());
        }

        static bool IsCalendar(XElement response)
        {
            var kinds = response.Descendants(C + "supported-calendar-component-set").SelectMany(e => e.Elements(C + "comp")).Select(e => ((string)e.Attribute("name") ?? "").ToUpperInvariant()).ToList();
            return response.Descendants(D + "resourcetype").Any(t => t.Element(C + "calendar") != null) && (kinds.Count == 0 || kinds.Contains("VEVENT"));
        }

        // Given address -> the user -> the user's calendars. The address of one calendar gives only it.
        List<Uri> Discover(NetworkCredential user)
        {
            CalendarException error = null;
            foreach (var first in new[] { server, new Uri(server, "/.well-known/caldav") })
            {
                try
                {
                    Uri address;
                    var answer = Send("PROPFIND", first, 0, Ask(D + "resourcetype", D + "current-user-principal", C + "calendar-home-set", C + "supported-calendar-component-set"), user, out address);
                    if (answer.Descendants(D + "response").Any(IsCalendar)) return new List<Uri> { address };
                    var home = Reference(answer, C + "calendar-home-set", address);
                    var person = Reference(answer, D + "current-user-principal", address);
                    if (home == null && person != null) home = Reference(Send("PROPFIND", person, 0, Ask(C + "calendar-home-set"), user, out address), C + "calendar-home-set", address);
                    if (home == null) continue;
                    return Send("PROPFIND", home, 1, Ask(D + "resourcetype", C + "supported-calendar-component-set"), user, out address).Descendants(D + "response").Where(IsCalendar)
                        .Select(r => new Uri(address, r.Element(D + "href").Value.Trim())).ToList();
                }
                catch (CalendarException e)
                {
                    if (e.Code != "NOT_CALENDAR" && e.Code != "FORBIDDEN") throw;
                    if (error == null || e.Code == "FORBIDDEN") error = e;
                }
            }
            if (error != null && error.Code == "FORBIDDEN") throw new CalendarException("account.AUTH_FAILED", error.Message); // iCloud answers so to a wrong password
            throw error ?? new CalendarException("NOT_CALENDAR", "no calendars at " + server.Host);
        }

        public List<Meeting> Load(NetworkCredential user, DateTime from, DateTime to)
        {
            if (calendars == null) calendars = Discover(user);
            const string Format = "yyyyMMdd'T'HHmmss'Z'";
            var query = new XElement(C + "calendar-query", new XAttribute(XNamespace.Xmlns + "d", D), new XAttribute(XNamespace.Xmlns + "c", C),
                new XElement(D + "prop", new XElement(C + "calendar-data")),
                new XElement(C + "filter", new XElement(C + "comp-filter", new XAttribute("name", "VCALENDAR"), new XElement(C + "comp-filter", new XAttribute("name", "VEVENT"),
                    new XElement(C + "time-range", new XAttribute("start", from.ToString(Format)), new XAttribute("end", to.ToString(Format)))))));
            var found = new List<Meeting>();
            foreach (var calendar in calendars)
            {
                Uri address;
                foreach (var data in Send("REPORT", calendar, 1, query, user, out address).Descendants(C + "calendar-data")) found.AddRange(ICalendar.Read(data.Value, from, to, user.UserName));
            }
            return found;
        }
    }
}
