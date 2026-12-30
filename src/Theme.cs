using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace StatusBar
{
    // Windows 11 palette. The taskbar parts follow the system theme, the settings window follows the app theme.
    static class Theme
    {
        const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        static bool? systemLight;

        // Asked several times a second, so it is read again only after Reset.
        public static bool SystemLight
        {
            get
            {
                if (systemLight == null) systemLight = 1.Equals(Registry.GetValue(Personalize, "SystemUsesLightTheme", 1));
                return systemLight.Value;
            }
        }
        public static void Reset() { systemLight = null; }
        public static bool AppsLight { get { return 1.Equals(Registry.GetValue(Personalize, "AppsUseLightTheme", 1)); } }

        public static object Load(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return XamlReader.Load(stream);
        }

        static Color Accent(bool light)
        {
            var palette = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
            int i = light ? 16 : 4; // "dark 1" or "light 2" shade
            return palette != null && palette.Length >= i + 3 ? Color.FromRgb(palette[i], palette[i + 1], palette[i + 2])
                : light ? Color.FromRgb(0x00, 0x5F, 0xB8) : Color.FromRgb(0x60, 0xCD, 0xFF);
        }

        public static void Apply(FrameworkElement element, bool light)
        {
            Set(element, "Accent", Accent(light));
            Set(element, "OnAccent", light ? "#FFFFFF" : "#000000");
            Set(element, "Text", light ? "#E4000000" : "#FFFFFF");
            Set(element, "TextSecondary", light ? "#9E000000" : "#C5FFFFFF");
            Set(element, "Window", light ? "#F3F3F3" : "#202020");
            Set(element, "Flyout", light ? "#F9F9F9" : "#2C2C2C");
            Set(element, "FlyoutBorder", light ? "#1F000000" : "#40000000");
            Set(element, "Card", light ? "#FBFBFB" : "#2B2B2B");
            Set(element, "CardBorder", light ? "#0F000000" : "#1D1D1D");
            Set(element, "Control", light ? "#B3FFFFFF" : "#0FFFFFFF");
            Set(element, "ControlHover", light ? "#80F9F9F9" : "#15FFFFFF");
            Set(element, "ControlBorder", light ? "#1F000000" : "#18FFFFFF");
            Set(element, "ControlStrong", light ? "#72000000" : "#8BFFFFFF");
            Set(element, "RingTrack", light ? "#26000000" : "#33FFFFFF");
            Set(element, "Subtle", light ? "#09000000" : "#0FFFFFFF");
            Set(element, "BarHover", light ? "#B3FFFFFF" : "#0FFFFFFF");
            Set(element, "BarPressed", light ? "#80FFFFFF" : "#0AFFFFFF");
            Set(element, "BarBorder", light ? "#0F000000" : "#12FFFFFF");
        }

        static void Set(FrameworkElement element, string key, string color) { Set(element, key, (Color)ColorConverter.ConvertFromString(color)); }

        static void Set(FrameworkElement element, string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            element.Resources[key] = brush;
        }

        public static void TitleBar(Window window, bool light)
        {
            int dark = light ? 0 : 1; // DWMWA_USE_IMMERSIVE_DARK_MODE = 20
            Native.DwmSetWindowAttribute(new WindowInteropHelper(window).EnsureHandle(), 20, ref dark, 4);
        }
    }
}
