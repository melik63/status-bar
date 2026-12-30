using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace StatusBar
{
    enum CalendarKind { Zimbra, CalDav, Link }

    // A connected calendar. The password, or the secret link, is in the Windows Credential Manager under the Id.
    [DataContract(Namespace = "")]
    class CalendarAccount
    {
        [DataMember] public string Id;
        [DataMember] public CalendarKind Kind;
        [DataMember] public string Title;
        [DataMember] public string Server; // for a link: only its host
        [DataMember] public string Site;   // the calendar in the browser, may be null
    }

    // How to connect a mail service.
    class CalendarService
    {
        public string Title, Server, Site, Hint; // Server is null when the user has to enter it
        public CalendarKind Kind;

        const string AppPassword = "Обычный пароль не подойдёт: создайте пароль приложения ";

        public static readonly CalendarService[] All =
        {
            new CalendarService { Title = "Zimbra", Kind = CalendarKind.Zimbra, Hint = "Адрес, логин и пароль те же, что у веб-почты" },
            new CalendarService { Title = "Яндекс", Kind = CalendarKind.CalDav, Server = "https://caldav.yandex.ru", Site = "https://calendar.yandex.ru", Hint = AppPassword + "для календаря в Яндекс ID, раздел «Безопасность»" },
            new CalendarService { Title = "Mail.ru", Kind = CalendarKind.CalDav, Server = "https://calendar.mail.ru", Site = "https://calendar.mail.ru", Hint = AppPassword + "в настройках безопасности Mail" },
            new CalendarService { Title = "iCloud", Kind = CalendarKind.CalDav, Server = "https://caldav.icloud.com", Site = "https://www.icloud.com/calendar", Hint = AppPassword + "на account.apple.com" },
            new CalendarService { Title = "Google (Gmail)", Kind = CalendarKind.Link, Site = "https://calendar.google.com", Hint = "Google Календарь в браузере: настройки нужного календаря, «Интеграция календаря», закрытый адрес в формате iCal" },
            new CalendarService { Title = "Outlook", Kind = CalendarKind.Link, Site = "https://outlook.live.com/calendar", Hint = "Outlook в браузере: настройки, «Календарь», «Общие календари», «Опубликовать календарь», ссылка ICS" },
            new CalendarService { Title = "Другой, CalDAV", Kind = CalendarKind.CalDav, Hint = "Например, Nextcloud. Адрес CalDAV есть в справке сервиса" },
            new CalendarService { Title = "Другой, ссылка ICS", Kind = CalendarKind.Link, Hint = "Ссылка на календарь в формате iCal (.ics)" }
        };
    }

    class Meeting
    {
        public string Key, Name, Place, Link, Site;
        public DateTime Start, End; // UTC; for an all-day one: the dates without a zone
        public bool AllDay;

        DateTime Shown(DateTime time) { return AllDay ? time : TimeZoneInfo.ConvertTimeFromUtc(time, PlanClock.Zone); }
        public DateTime From { get { return Shown(Start); } } // on the clock of the tasks
        public DateTime To { get { return Shown(End); } }
        public bool IsOver { get { return AllDay ? End <= PlanClock.Now : End <= DateTime.UtcNow; } }
        public bool IsOn(DateTime day) { return From < day.AddDays(1) && (To > day || From >= day); }

        static readonly Regex Calls = new Regex(@"zoom|teams|meet|telemost|jitsi|webex|talk|trueconf|conf|dion|jazz|call|join|vc\.", RegexOptions.IgnoreCase);

        // The link to the call if there is one that looks like it, otherwise the first link.
        public static string FindLink(string text)
        {
            var links = Ui.Links(WebUtility.HtmlDecode(text ?? "")).Select(m => m.Value).ToList();
            return links.FirstOrDefault(l => Calls.IsMatch(l)) ?? links.FirstOrDefault();
        }

        public string Time
        {
            get { return AllDay ? "весь день" : Ui.ClockText((int)From.TimeOfDay.TotalMinutes) + "–" + Ui.ClockText((int)To.TimeOfDay.TotalMinutes); }
        }
    }

    // Login and password in the Windows Credential Manager.
    static class Secret
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Credential
        {
            public int Flags, Type;
            public string TargetName, Comment;
            public long LastWritten;
            public int BlobSize;
            public IntPtr Blob;
            public int Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWrite(ref Credential credential, int flags);
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredDelete(string target, int type, int flags);
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr list);
        [DllImport("advapi32")] static extern void CredFree(IntPtr credential);

        const string Prefix = "status-bar/";
        const int Generic = 1, LocalMachine = 2;

        public static void Write(string id, string user, string password)
        {
            var bytes = Encoding.Unicode.GetBytes(password);
            var blob = Marshal.AllocHGlobal(bytes.Length + 1);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var credential = new Credential { Type = Generic, TargetName = Prefix + id, UserName = user, Blob = blob, BlobSize = bytes.Length, Persist = LocalMachine };
                if (!CredWrite(ref credential, 0)) throw new Win32Exception();
            }
            finally { Marshal.FreeHGlobal(blob); }
        }

        // Null when nothing is saved.
        public static NetworkCredential Read(string id)
        {
            IntPtr pointer;
            if (!CredRead(Prefix + id, Generic, 0, out pointer)) return null;
            try
            {
                var credential = (Credential)Marshal.PtrToStructure(pointer, typeof(Credential));
                return new NetworkCredential(credential.UserName, credential.BlobSize == 0 ? "" : Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2));
            }
            finally { CredFree(pointer); }
        }

        public static void Delete(string id) { CredDelete(Prefix + id, Generic, 0); }

        // For the uninstaller.
        public static void DeleteAll()
        {
            int count;
            IntPtr list;
            if (!CredEnumerate(Prefix + "*", 0, out count, out list)) return;
            try { for (int i = 0; i < count; i++) CredDelete(((Credential)Marshal.PtrToStructure(Marshal.ReadIntPtr(list, i * IntPtr.Size), typeof(Credential))).TargetName, Generic, 0); }
            finally { CredFree(list); }
        }
    }

    class CalendarException : Exception
    {
        public readonly string Code;
        public CalendarException(string code, string text) : base(code + ": " + text) { Code = code; }
    }

    // A calendar on some mail service. Each service has its own class.
    interface ICalendarSource
    {
        List<Meeting> Load(NetworkCredential user, DateTime from, DateTime to); // UTC, called in the background
    }

    class MeetingService
    {
        const int PastDays = 7, NextDays = 31;
        static readonly int[] RetryMinutes = { 1, 2, 5, 10, 15 };

        // One connected calendar at work.
        class Connection
        {
            public CalendarAccount Account;
            public ICalendarSource Source;
            public List<Meeting> Meetings = new List<Meeting>();
            public DateTime NextAt = DateTime.MinValue;
            public int Failures;
            public bool Loading, Refused;
            public string Status = "Подключение...";
        }

        readonly HashSet<string> reminded = new HashSet<string>();
        readonly List<Connection> connections = new List<Connection>();
        List<Meeting> meetings = new List<Meeting>();

        public event Action<Meeting> Soon;

        public int Version { get; private set; }

        public List<Meeting> On(DateTime day) { return meetings.Where(m => m.IsOn(day)).ToList(); }

        public string Status(CalendarAccount account)
        {
            var connection = connections.FirstOrDefault(c => c.Account == account);
            return connection == null ? "" : connection.Status;
        }

        // "mail.company.ru" -> "https://mail.company.ru"; null when it is not an address. Without https only this PC is allowed.
        public static Uri Address(string text)
        {
            Uri uri;
            text = text.Trim();
            if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) text = "https" + text.Substring(6);
            if (text != "" && !text.Contains("://")) text = "https://" + text;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) && (uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)) ? uri : null;
        }

        public void Start() { foreach (var account in Settings.Current.Calendars) connections.Add(new Connection { Account = account }); }

        // secret: the password, or the link.
        public void Connect(CalendarService service, Uri address, string user, string secret)
        {
            var account = new CalendarAccount { Id = Guid.NewGuid().ToString("N"), Kind = service.Kind, Site = service.Site };
            string known = service.Title.StartsWith("Другой") ? address.Host : service.Title;
            if (service.Kind == CalendarKind.Zimbra)
            {
                known = address.Host;
                account.Site = address.GetLeftPart(UriPartial.Authority) + "/?app=calendar";
            }
            account.Server = service.Kind == CalendarKind.CalDav ? address.AbsoluteUri : service.Kind == CalendarKind.Zimbra ? address.GetLeftPart(UriPartial.Authority) : address.Host;
            account.Title = service.Kind == CalendarKind.Link ? known : known + ", " + user;
            Secret.Write(account.Id, user, secret);
            Settings.Current.Calendars.Add(account);
            connections.Add(new Connection { Account = account });
            Settings.Save();
        }

        public void Disconnect(CalendarAccount account)
        {
            Secret.Delete(account.Id);
            Settings.Current.Calendars.Remove(account);
            connections.RemoveAll(c => c.Account == account);
            Merge();
            Settings.Save();
        }

        // The same meeting can be in several calendars.
        void Merge()
        {
            meetings = connections.SelectMany(c => c.Meetings).GroupBy(m => new { m.Name, m.Start, m.End, m.AllDay }).Select(g => g.FirstOrDefault(m => m.Link != null) ?? g.First())
                .OrderBy(m => m.AllDay ? 0 : 1).ThenBy(m => m.Start).ThenBy(m => m.Name).ToList();
            Version++;
        }

        // Called several times a second.
        public void Update()
        {
            foreach (var connection in connections) if (!connection.Loading && !connection.Refused && DateTime.UtcNow >= connection.NextAt) Load(connection);
            var s = Settings.Current;
            if (!s.MeetingRemind) return;
            var now = DateTime.UtcNow;
            foreach (var meeting in meetings)
                if (!meeting.AllDay && now >= meeting.Start.AddMinutes(-s.MeetingMinutes) && now < meeting.Start.AddMinutes(1) && reminded.Add(meeting.Name + meeting.Start.Ticks) && Soon != null) Soon(meeting);
        }

        static ICalendarSource Source(CalendarAccount account)
        {
            if (account.Kind == CalendarKind.Zimbra) return new ZimbraClient(account.Server);
            return account.Kind == CalendarKind.CalDav ? (ICalendarSource)new CalDavClient(account.Server) : new LinkClient();
        }

        async void Load(Connection connection)
        {
            connection.Loading = true;
            var account = connection.Account;
            try
            {
                var today = DateTime.UtcNow.Date;
                if (connection.Source == null) connection.Source = Source(account);
                var loaded = await Task.Run(() =>
                {
                    var secret = Secret.Read(account.Id);
                    if (secret == null) throw new CalendarException("NO_PASSWORD", "nothing is saved");
                    return connection.Source.Load(secret, today.AddDays(-PastDays), today.AddDays(NextDays));
                });
                foreach (var meeting in loaded) meeting.Site = account.Site;
                connection.Meetings = loaded;
                connection.Failures = 0;
                connection.NextAt = DateTime.UtcNow.AddMinutes(account.Kind == CalendarKind.Link ? 15 : 5);
                connection.Status = "Подключено, обновлено " + DateTime.Now.ToString("t");
                if (connections.Contains(connection)) Merge();
            }
            catch (Exception e)
            {
                var known = e as CalendarException;
                string code = known == null ? "" : known.Code;
                // Repeated attempts with a wrong password could lock the account.
                connection.Refused = code.StartsWith("account.") || code == "NO_PASSWORD" || code == "service.AUTH_REQUIRED" || code == "OTHER_SERVER";
                connection.Status = Explain(code, account.Kind);
                if (connection.Failures == 0) Log.Error("Calendar", known ?? (Exception)new CalendarException(e.GetType().Name, e.Message)); // one record per outage
                connection.NextAt = DateTime.UtcNow.AddMinutes(RetryMinutes[Math.Min(connection.Failures, RetryMinutes.Length - 1)]);
                connection.Failures++;
            }
            finally { connection.Loading = false; }
        }

        static string Explain(string code, CalendarKind kind)
        {
            const string Again = " Отключите календарь и добавьте его снова.";
            if (code == "account.AUTH_FAILED") return "Неверный логин или пароль." + Again;
            if (code == "NO_PASSWORD") return "Пароль не сохранён." + Again;
            if (code == "OTHER_SERVER") return "Сервер отправил на чужой адрес, пароль туда не передан";
            if (code.StartsWith("account.") || code == "service.AUTH_REQUIRED") return "Сервер отказал во входе: " + code + "." + Again;
            if (code == "NOT_ZIMBRA" || code == "NOT_CALENDAR") return "По этому адресу нет календаря, повторю позже";
            return kind == CalendarKind.Link ? "Ссылка не открывается, повторю позже" : "Нет связи с сервером, повторю позже";
        }
    }
}
