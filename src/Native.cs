using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace StatusBar
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }
        [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

        public const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32")] public static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32")] public static extern bool GetCursorPos(out Point point);
        [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32")] public static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("icu", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        static extern int ucal_getWindowsTimeZoneID(string id, int length, StringBuilder result, int capacity, out int status);

        [StructLayout(LayoutKind.Sequential)] struct LastInput { public int Size, Time; }
        [DllImport("user32")] static extern bool GetLastInputInfo(ref LastInput info);

        // Time since the last touch of the mouse or keyboard.
        public static TimeSpan Idle()
        {
            var info = new LastInput { Size = 8 };
            return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)(Environment.TickCount - info.Time))) : TimeSpan.Zero;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NotifyIconData
        {
            public int Size;
            public IntPtr Window;
            public int Id, Flags, Callback;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public int State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Text;
            public int Timeout;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
            public int InfoFlags;
            public Guid Guid;
            public IntPtr BalloonIcon;
        }
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

        // A silent Windows notification: NotifyIcon.ShowBalloonTip always plays a sound.
        public static void Balloon(System.Windows.Forms.NotifyIcon icon, string title, string text)
        {
            if (title.Length > 63) title = title.Substring(0, 62) + "…";
            if (text.Length > 255) text = text.Substring(0, 254) + "…";
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(System.Windows.Forms.NotifyIcon);
            var data = new NotifyIconData { Size = Marshal.SizeOf(typeof(NotifyIconData)), Flags = 0x10, Title = title, Text = text, InfoFlags = 0x04 | 0x10 }; // NIF_INFO; NIIF_USER, NIIF_NOSOUND
            data.Window = ((System.Windows.Forms.NativeWindow)type.GetField("window", Hidden).GetValue(icon)).Handle;
            data.Id = (int)type.GetField("id", Hidden).GetValue(icon);
            Shell_NotifyIcon(1, ref data); // NIM_MODIFY
        }

        public static List<IntPtr> Taskbars()
        {
            var list = new List<IntPtr>();
            var main = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
            if (main != IntPtr.Zero) list.Add(main);
            for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) list.Add(h);
            return list;
        }

        public static MonitorInfo Monitor(IntPtr monitor)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfo(monitor, ref info);
            return info;
        }

        // IANA name ("Europe/Paris") -> Windows time zone id; null when unknown.
        public static string WindowsZone(string iana)
        {
            var buffer = new StringBuilder(128);
            int status;
            int length = ucal_getWindowsTimeZoneID(iana, iana.Length, buffer, buffer.Capacity, out status);
            return status <= 0 && length > 0 ? buffer.ToString() : null;
        }
    }
}
