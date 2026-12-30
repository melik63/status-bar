using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace StatusBar
{
    // Reads the calendar through the SOAP service of Zimbra in its JSON form. Nothing is ever changed on the server.
    class ZimbraClient : ICalendarSource
    {
        const string Account = "urn:zimbraAccount", Mail = "urn:zimbraMail";
        const int MaxMeetings = 500;

        readonly string server;
        readonly Dictionary<string, string> texts = new Dictionary<string, string>(); // descriptions by invitation
        string token;

        public ZimbraClient(string address) { server = address; }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }

        static object Get(object node, string name)
        {
            var map = node as Dictionary<string, object>;
            object value;
            return map != null && map.TryGetValue(name, out value) ? value : null;
        }

        static IEnumerable<object> Items(object node, string name)
        {
            var value = Get(node, name);
            var list = value as IList;
            return list != null ? list.Cast<object>() : value == null ? new object[0] : new[] { value };
        }

        static string Text(object node, string name) { return Convert.ToString(Get(node, name)); }

        object Call(string name, string space, Dictionary<string, object> body)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var context = Map("_jsns", "urn:zimbra", "format", Map("type", "js"), "userAgent", Map("name", "status-bar"));
            if (token != null) context["authToken"] = new[] { Map("_content", token) };
            body["_jsns"] = space;
            var data = Encoding.UTF8.GetBytes(json.Serialize(Map("Header", Map("context", context), "Body", Map(name + "Request", body))));

            var request = (HttpWebRequest)WebRequest.Create(server + "/service/soap/" + name + "Request");
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.UserAgent = "status-bar";
            request.AllowAutoRedirect = false; // the password goes only to the given server
            request.Timeout = request.ReadWriteTimeout = 30000;
            using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
            WebResponse response;
            try { response = request.GetResponse(); }
            catch (WebException e)
            {
                if (e.Response == null || e.Response.ContentType == null || !e.Response.ContentType.Contains("json")) throw;
                response = e.Response; // a fault comes with the code 500
            }
            object answer;
            using (response) using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                try { answer = Get(json.DeserializeObject(reader.ReadToEnd()), "Body"); }
                catch (ArgumentException) { throw new CalendarException("NOT_ZIMBRA", "the answer is not JSON"); }
            }
            var fault = Get(answer, "Fault");
            if (fault != null) throw new CalendarException(Text(Get(Get(fault, "Detail"), "Error"), "Code"), Text(Get(fault, "Reason"), "Text"));
            var result = Get(answer, name + "Response");
            if (result == null) throw new CalendarException("NOT_ZIMBRA", "no " + name + "Response");
            return result;
        }

        void Login(NetworkCredential user)
        {
            token = null;
            var answer = Call("Auth", Account, Map("account", Map("by", "name", "_content", user.UserName), "password", Map("_content", user.Password)));
            token = Text(Items(answer, "authToken").FirstOrDefault(), "_content");
            if (token == "") throw new CalendarException("NOT_ZIMBRA", "no token");
        }

        public List<Meeting> Load(NetworkCredential user, DateTime from, DateTime to)
        {
            if (token == null) Login(user);
            try { return Search(from, to); }
            catch (CalendarException e)
            {
                if (e.Code != "service.AUTH_EXPIRED" && e.Code != "service.AUTH_REQUIRED") throw;
                Login(user);
                return Search(from, to);
            }
        }

        static void Calendars(object folder, List<string> found)
        {
            if (Text(folder, "id") == "3") return; // Trash
            if (Text(folder, "view") == "appointment" && Text(folder, "f").Contains("#")) found.Add(Text(folder, "id")); // "#": ticked in the web client
            foreach (var child in Items(folder, "folder")) Calendars(child, found);
        }

        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        static long Ms(DateTime utc) { return (long)(utc - Epoch).TotalMilliseconds; }

        List<Meeting> Search(DateTime from, DateTime to)
        {
            var calendars = new List<string>();
            foreach (var root in Items(Call("GetFolder", Mail, Map("view", "appointment")), "folder")) Calendars(root, calendars);
            var found = new List<Meeting>();
            if (calendars.Count == 0) return found;
            var answer = Call("Search", Mail, Map("types", "appointment", "sortBy", "none", "limit", MaxMeetings, "calExpandInstStart", Ms(from), "calExpandInstEnd", Ms(to),
                "query", Map("_content", string.Join(" OR ", calendars.Select(c => "inid:\"" + c + "\"")))));
            foreach (var item in Items(answer, "appt"))
                foreach (var one in Items(item, "inst"))
                {
                    // A changed occurrence of a series has its own values.
                    Func<string, string> value = name => Text(Get(one, name) == null ? item : one, name);
                    if (value("ptst") == "DE" || value("status") == "CANC" || value("s") == "") continue;
                    double length;
                    double.TryParse(value("dur"), out length);
                    bool allDay = Get(item, "allDay") is bool && (bool)Get(item, "allDay");
                    var start = Epoch.AddMilliseconds(Convert.ToInt64(value("s")));
                    var meeting = new Meeting { Key = value("invId") + " " + value("s"), Name = value("name"), Place = value("loc"), AllDay = allDay };
                    if (meeting.Name == "") meeting.Name = "Без темы";
                    if (allDay)
                    {
                        double shift;
                        double.TryParse(value("tzo"), out shift);
                        start = DateTime.SpecifyKind(start.AddMilliseconds(shift).Date, DateTimeKind.Unspecified);
                        length = Math.Max(1, Math.Round(length / 86400000)) * 86400000;
                    }
                    meeting.Start = start;
                    meeting.End = start.AddMilliseconds(length);
                    meeting.Link = Meeting.FindLink(meeting.Place) ?? Meeting.FindLink(value("fr"));
                    if (meeting.Link == null && !allDay && meeting.End > DateTime.UtcNow && meeting.Start < DateTime.UtcNow.AddDays(2)) meeting.Link = Meeting.FindLink(Description(value("invId"), value("ms")));
                    found.Add(meeting);
                }
            return found.OrderBy(m => m.AllDay ? 0 : 1).ThenBy(m => m.Start).ToList();
        }

        string Description(string invitation, string version)
        {
            string text, key = invitation + " " + version;
            if (texts.TryGetValue(key, out text)) return text;
            var parts = new StringBuilder();
            try { foreach (var message in Items(Call("GetMsg", Mail, Map("m", Map("id", invitation, "html", 0))), "m")) Collect(message, parts); }
            catch (CalendarException e) { if (e.Code.StartsWith("service.AUTH")) throw; } // a meeting without a link is still a meeting
            return texts[key] = parts.ToString();
        }

        static void Collect(object node, StringBuilder text)
        {
            if (Text(node, "ct").StartsWith("text/")) text.Append(' ').Append(node is Dictionary<string, object> && Get(node, "content") is string ? (string)Get(node, "content") : Text(Get(node, "content"), "_content"));
            foreach (var part in Items(node, "mp")) Collect(part, text);
        }
    }
}
