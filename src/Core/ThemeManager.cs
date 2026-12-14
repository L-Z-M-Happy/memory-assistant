using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WinFormsColor = System.Drawing.Color;

#pragma warning disable CS1591
namespace WinMemoryCleaner
{
    public static class ThemeManager
    {
        private static readonly object _gate = new object();
        private static readonly List<WpfBrush> _brushes = CreateBrushes();
        private static readonly Dictionary<string, WinFormsColor> _colors = new Dictionary<string, WinFormsColor>();
        private static Enums.Theme _theme = Enums.Theme.Dark;
        private static bool _initialized;

        private static List<WpfBrush> CreateBrushes()
        {
            return typeof(WinFormsColor).GetProperties(BindingFlags.Static | BindingFlags.Public)
                .Where(property => property.PropertyType == typeof(WinFormsColor))
                .Select(property => (WinFormsColor)property.GetValue(null, null)).Where(color => color.A == 255)
                .OrderBy(color => color.GetHue()).ThenBy(color => color.GetSaturation()).ThenBy(color => color.GetBrightness())
                .Select(color => { var brush = new WpfBrush(WpfColor.FromArgb(color.A, color.R, color.G, color.B)); brush.Freeze(); return brush; }).ToList();
        }

        private static void Apply(Enums.Theme theme)
        {
            if (!Enum.IsDefined(typeof(Enums.Theme), theme)) throw new ArgumentException("Invalid theme.", "theme");
            var resource = Helper.ReadEmbeddedResource<Theme>(Constants.App.ThemesResourcePath + theme + "Theme.json");
            var pending = new Dictionary<string, WpfBrush>();
            foreach (var property in typeof(Theme).GetProperties())
            {
                var hex = (string)property.GetValue(resource, null);
                var color = (WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                var brush = new WpfBrush(color); brush.Freeze();
                pending.Add(property.Name, brush);
            }
            // Invoke before acquiring _gate, so a UI callback never waits for a lock held by its caller.
            DispatcherHelper.Invoke(() =>
            {
                lock (_gate)
                {
                    var app = System.Windows.Application.Current;
                    if (app != null)
                        foreach (var entry in pending) app.Resources[entry.Key] = entry.Value;
                    _colors.Clear();
                    foreach (var entry in pending)
                    {
                        var color = entry.Value.Color;
                        _colors.Add(entry.Key, WinFormsColor.FromArgb(color.A, color.R, color.G, color.B));
                    }
                    _theme = theme;
                    _initialized = true;
                }
                return true;
            });
        }

        private static void EnsureInitialized()
        {
            lock (_gate) { if (_initialized) return; }
            Apply(_theme);
        }

        private static WinFormsColor GetColor(string name)
        {
            EnsureInitialized();
            lock (_gate) return _colors[name];
        }

        public static WinFormsColor AccentColor { get { return GetColor("Accent"); } }
        public static WinFormsColor PrimaryBackgroundColor { get { return GetColor("PrimaryBackground"); } }
        public static WinFormsColor SecondaryBackgroundColor { get { return GetColor("SecondaryBackground"); } }
        public static WinFormsColor SecondaryBorderColor { get { return GetColor("SecondaryBorder"); } }
        public static WinFormsColor SecondaryForegroundColor { get { return GetColor("SecondaryForeground"); } }
        public static List<WpfBrush> Brushes { get { return new List<WpfBrush>(_brushes); } }
        public static List<Enums.Theme> Themes { get { return Enum.GetValues(typeof(Enums.Theme)).Cast<Enums.Theme>().ToList(); } }
        public static Enums.Theme Theme
        {
            get { EnsureInitialized(); lock (_gate) return _theme; }
            set { Apply(value); }
        }
        public static void Cleanup() { lock (_gate) { _initialized = false; _colors.Clear(); } }
    }
}
