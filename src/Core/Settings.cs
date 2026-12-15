using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Input;

#pragma warning disable CS1591
namespace WinMemoryCleaner
{
    public static class Settings
    {
        internal static readonly object SyncRoot = new object();
        private static ISettingsStore _store = SettingsStoreProvider.Current;
        private static bool _loading;
        private static Dictionary<string, object> _baseline;
        private static string[] _exclusionBaseline = new string[0];
        static Settings() { Defaults(); Reload(); }
        public static event Action<Exception> SaveFailed;
        public static Exception LastSaveError { get; private set; }
        public static bool AlwaysOnTop { get; set; }
        public static int AutoOptimizationInterval { get; set; }
        public static int AutoOptimizationMemoryUsage { get; set; }
        public static bool CloseAfterOptimization { get; set; }
        public static bool CloseToTheNotificationArea { get; set; }
        public static bool CompactMode { get; set; }
        public static bool CreateStartMenuShortcut { get; set; }
        public static double FontSize { get; set; }
        public static string Language { get; set; }
        public static Enums.Memory.Optimization.Level OptimizationLevel { get; set; }
        public static bool UseCustomMemoryAreas { get; set; }
        public static Enums.Memory.Areas CustomMemoryAreas { get; set; }
        public static Key OptimizationKey { get; set; }
        public static ModifierKeys OptimizationModifiers { get; set; }
        public static Enums.Priority RunOnPriority { get; set; }
        public static bool RunOnStartup { get; set; }
        public static bool ShowOptimizationNotifications { get; set; }
        public static bool ShowVirtualMemory { get; set; }
        public static bool StartMinimized { get; set; }
        public static Brush TrayIconBackgroundColor { get; set; }
        public static Brush TrayIconDangerColor { get; set; }
        public static byte TrayIconDangerLevel { get; set; }
        public static bool TrayIconOptimizeOnMiddleMouseClick { get; set; }
        public static Brush TrayIconOptimizingColor { get; set; }
        public static bool TrayIconShowMemoryUsage { get; set; }
        public static Brush TrayIconTextColor { get; set; }
        public static bool TrayIconUseTransparentBackground { get; set; }
        public static Brush TrayIconWarningColor { get; set; }
        public static byte TrayIconWarningLevel { get; set; }
        public static bool UseHotkey { get; set; }
        public static SortedSet<string> ProcessExclusionList { get; private set; }

        private static string DefaultLanguage()
        {
            var resources = Assembly.GetExecutingAssembly().GetManifestResourceNames();
            for (var culture = CultureInfo.CurrentCulture; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
                if (resources.Contains(Constants.App.LocalizationResourcePath + culture.EnglishName + ".json", StringComparer.OrdinalIgnoreCase))
                    return culture.Name;
            return Constants.Windows.Locale.Name.English;
        }

        internal static void ConfigureStore(ISettingsStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            lock (SyncRoot) { _store = store; Reload(); }
        }

        private static void Defaults()
        {
            // Default values
            AlwaysOnTop = false;
            AutoOptimizationInterval = 0;
            AutoOptimizationMemoryUsage = 0;
            CloseAfterOptimization = false;
            CloseToTheNotificationArea = false;
            CompactMode = false;
            CreateStartMenuShortcut = true;
            FontSize = 14;
            Language = DefaultLanguage();
            OptimizationLevel = Enums.Memory.Optimization.Level.Standard;
            UseCustomMemoryAreas = false;
            CustomMemoryAreas = Enums.Memory.Areas.None;
            OptimizationKey = Key.M;
            OptimizationModifiers = ModifierKeys.Control | ModifierKeys.Shift;
            ProcessExclusionList = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            RunOnPriority = Enums.Priority.Low;
            RunOnStartup = false;
            ShowOptimizationNotifications = true;
            ShowVirtualMemory = false;
            StartMinimized = false;
            TrayIconBackgroundColor = Brushes.DarkGreen;
            TrayIconDangerColor = Brushes.DarkRed;
            TrayIconDangerLevel = 90;
            TrayIconOptimizeOnMiddleMouseClick = false;
            TrayIconOptimizingColor = Brushes.DimGray;
            TrayIconShowMemoryUsage = false;
            TrayIconTextColor = Brushes.White;
            TrayIconUseTransparentBackground = false;
            TrayIconWarningColor = Brushes.DarkGoldenrod;
            TrayIconWarningLevel = 80;
            UseHotkey = false;

        }

        public static string NormalizeProcessName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            // This is already a Process.ProcessName, not an executable file name. A real process name may end in .exe.
            return name;
        }

        internal static string[] GetProcessExclusions()
        {
            lock (SyncRoot) return ProcessExclusionList.ToArray();
        }

        private static T Read<T>(SettingsData data, string name, T fallback)
        {
            object value;
            if (!data.Values.TryGetValue(name, out value) || value == null) return fallback;
            try
            {
                var type = typeof(T);
                if (type.IsEnum)
                {
                    var parsed = (Enum)Enum.Parse(type, Convert.ToString(value, CultureInfo.InvariantCulture), true);
                    return parsed.IsValid() ? (T)(object)parsed : fallback;
                }
                if (type == typeof(bool))
                {
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (text == "0" || text == "1") return (T)(object)(text == "1");
                }
                return (T)Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
            }
            catch (Exception error) { Logger.Warning("Invalid setting " + name + ": " + error.Message); return fallback; }
        }

        internal static bool Reload()
        {
            lock (SyncRoot)
            {
                _loading = true;
                try
                {
                    var data = _store.Read();
                    ApplyData(data);
                    _baseline = Capture();
                    _exclusionBaseline = ProcessExclusionList.ToArray();
                    LastSaveError = null;
                    return true;
                }
                catch (Exception error) { Logger.Error(error); return false; }
                finally { _loading = false; }
            }
        }

        private static void ApplyData(SettingsData data)
        {
            var previousBackground = TrayIconBackgroundColor;
            var previousDanger = TrayIconDangerColor;
            var previousOptimizing = TrayIconOptimizingColor;
            var previousText = TrayIconTextColor;
            var previousWarning = TrayIconWarningColor;
            Defaults();
            AlwaysOnTop = Read(data, "AlwaysOnTop", AlwaysOnTop);
            AutoOptimizationInterval = Read(data, "AutoOptimizationInterval", AutoOptimizationInterval);
            AutoOptimizationMemoryUsage = Read(data, "AutoOptimizationMemoryUsage", AutoOptimizationMemoryUsage);
            CloseAfterOptimization = Read(data, "CloseAfterOptimization", CloseAfterOptimization);
            CloseToTheNotificationArea = Read(data, "CloseToTheNotificationArea", CloseToTheNotificationArea);
            CompactMode = Read(data, "CompactMode", CompactMode);
            CreateStartMenuShortcut = Read(data, "CreateStartMenuShortcut", CreateStartMenuShortcut);
            FontSize = Read(data, "FontSize", FontSize);
            Language = Read(data, "Language", Language);
            OptimizationLevel = Read(data, "OptimizationLevel", OptimizationLevel);
            UseCustomMemoryAreas = Read(data, "UseCustomMemoryAreas", UseCustomMemoryAreas);
            CustomMemoryAreas = Read(data, "CustomMemoryAreas", CustomMemoryAreas);
            OptimizationKey = Read(data, "OptimizationKey", OptimizationKey);
            OptimizationModifiers = Read(data, "OptimizationModifiers", OptimizationModifiers);
            RunOnPriority = Read(data, "RunOnPriority", RunOnPriority);
            RunOnStartup = Read(data, "RunOnStartup", RunOnStartup);
            ShowOptimizationNotifications = Read(data, "ShowOptimizationNotifications", ShowOptimizationNotifications);
            ShowVirtualMemory = Read(data, "ShowVirtualMemory", ShowVirtualMemory);
            StartMinimized = Read(data, "StartMinimized", StartMinimized);
            TrayIconBackgroundColor = ReadBrush(data, "TrayIconBackgroundColor", previousBackground);
            TrayIconDangerColor = ReadBrush(data, "TrayIconDangerColor", previousDanger);
            TrayIconDangerLevel = Read(data, "TrayIconDangerLevel", TrayIconDangerLevel);
            TrayIconOptimizeOnMiddleMouseClick = Read(data, "TrayIconOptimizeOnMiddleMouseClick", TrayIconOptimizeOnMiddleMouseClick);
            TrayIconOptimizingColor = ReadBrush(data, "TrayIconOptimizingColor", previousOptimizing);
            TrayIconShowMemoryUsage = Read(data, "TrayIconShowMemoryUsage", TrayIconShowMemoryUsage);
            TrayIconTextColor = ReadBrush(data, "TrayIconTextColor", previousText);
            TrayIconUseTransparentBackground = Read(data, "TrayIconUseTransparentBackground", TrayIconUseTransparentBackground);
            TrayIconWarningColor = ReadBrush(data, "TrayIconWarningColor", previousWarning);
            TrayIconWarningLevel = Read(data, "TrayIconWarningLevel", TrayIconWarningLevel);
            UseHotkey = Read(data, "UseHotkey", UseHotkey);
            ProcessExclusionList.UnionWith(data.Exclusions.Select(NormalizeProcessName).Where(name => !string.IsNullOrWhiteSpace(name)));
            Validate();
        }

        private static SettingsData CaptureData()
        {
            var data = new SettingsData();
            foreach (var entry in Capture()) data.Values.Add(entry.Key, entry.Value);
            data.Exclusions.UnionWith(ProcessExclusionList);
            return data;
        }

        private static void Validate()
        {
            AutoOptimizationInterval = Math.Max(0, Math.Min(168, AutoOptimizationInterval));
            AutoOptimizationMemoryUsage = Math.Max(0, Math.Min(100, AutoOptimizationMemoryUsage));
            if (double.IsNaN(FontSize) || double.IsInfinity(FontSize) || FontSize <= 0) FontSize = 14;
            FontSize = Math.Max(10, Math.Min(72, FontSize));
            TrayIconDangerLevel = Math.Max((byte)1, Math.Min((byte)99, TrayIconDangerLevel));
            TrayIconWarningLevel = Math.Max((byte)1, Math.Min((byte)99, TrayIconWarningLevel));
            if (!Enum.IsDefined(typeof(Enums.Memory.Optimization.Level), OptimizationLevel)) OptimizationLevel = Enums.Memory.Optimization.Level.Standard;
            CustomMemoryAreas = OptimizationPolicy.NormalizeAreas(CustomMemoryAreas);
            try
            {
                var resources = Assembly.GetExecutingAssembly().GetManifestResourceNames();
                var culture = new CultureInfo(Language);
                while (!culture.Equals(CultureInfo.InvariantCulture))
                {
                    var file = culture.EnglishName + ".json";
                    if (resources.Contains(Constants.App.LocalizationResourcePath + file, StringComparer.OrdinalIgnoreCase) ||
                        File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file))) break;
                    culture = culture.Parent;
                }
                Language = culture.Equals(CultureInfo.InvariantCulture) ? Constants.Windows.Locale.Name.English : culture.Name;
            }
            catch (ArgumentException) { Language = Constants.Windows.Locale.Name.English; }
        }

        private static string Hex(Brush brush)
        {
            var solid = brush as SolidBrush;
            return "#" + (solid == null ? Color.White : solid.Color).ToArgb().ToString("X8", CultureInfo.InvariantCulture);
        }

        private static Brush ReadBrush(SettingsData data, string name, Brush previous)
        {
            var previousHex = Hex(previous);
            var value = Read(data, name, previousHex);
            if (string.Equals(value, previousHex, StringComparison.OrdinalIgnoreCase) && previous != null)
                return previous;

            return value.ToBrush(previous);
        }

        private static Dictionary<string, object> Capture()
        {
            return new Dictionary<string, object>
            {
                { "AlwaysOnTop", AlwaysOnTop ? 1 : 0 },
                { "AutoOptimizationInterval", AutoOptimizationInterval },
                { "AutoOptimizationMemoryUsage", AutoOptimizationMemoryUsage },
                { "CloseAfterOptimization", CloseAfterOptimization ? 1 : 0 },
                { "CloseToTheNotificationArea", CloseToTheNotificationArea ? 1 : 0 },
                { "CompactMode", CompactMode ? 1 : 0 },
                { "CreateStartMenuShortcut", CreateStartMenuShortcut ? 1 : 0 },
                { "FontSize", FontSize.ToString(CultureInfo.InvariantCulture) },
                { "Language", Language },
                { "OptimizationLevel", (int)OptimizationLevel },
                { "UseCustomMemoryAreas", UseCustomMemoryAreas ? 1 : 0 },
                { "CustomMemoryAreas", (int)CustomMemoryAreas },
                { "OptimizationKey", (int)OptimizationKey },
                { "OptimizationModifiers", (int)OptimizationModifiers },
                { "RunOnPriority", (int)RunOnPriority },
                { "RunOnStartup", RunOnStartup ? 1 : 0 },
                { "ShowOptimizationNotifications", ShowOptimizationNotifications ? 1 : 0 },
                { "ShowVirtualMemory", ShowVirtualMemory ? 1 : 0 },
                { "StartMinimized", StartMinimized ? 1 : 0 },
                { "TrayIconBackgroundColor", Hex(TrayIconBackgroundColor) },
                { "TrayIconDangerColor", Hex(TrayIconDangerColor) },
                { "TrayIconDangerLevel", (int)TrayIconDangerLevel },
                { "TrayIconOptimizeOnMiddleMouseClick", TrayIconOptimizeOnMiddleMouseClick ? 1 : 0 },
                { "TrayIconOptimizingColor", Hex(TrayIconOptimizingColor) },
                { "TrayIconShowMemoryUsage", TrayIconShowMemoryUsage ? 1 : 0 },
                { "TrayIconTextColor", Hex(TrayIconTextColor) },
                { "TrayIconUseTransparentBackground", TrayIconUseTransparentBackground ? 1 : 0 },
                { "TrayIconWarningColor", Hex(TrayIconWarningColor) },
                { "TrayIconWarningLevel", (int)TrayIconWarningLevel },
                { "UseHotkey", UseHotkey ? 1 : 0 },
            };
        }

        public static void Reset(bool keepLanguage = false)
        {
            Exception failure = null;
            lock (SyncRoot)
            {
                var previous = CaptureData();
                var baseline = _baseline;
                var exclusionBaseline = _exclusionBaseline;
                try
                {
                    var language = Language;
                    Defaults();
                    if (keepLanguage) Language = language;
                    Validate();
                    _store.Replace(CaptureData());
                    _baseline = Capture();
                    _exclusionBaseline = ProcessExclusionList.ToArray();
                    LastSaveError = null;
                }
                catch (Exception error)
                {
                    // The coordinator reloads durable state once before reconciling desktop integration.
                    ApplyData(previous);
                    _baseline = baseline;
                    _exclusionBaseline = exclusionBaseline;
                    failure = LastSaveError = error;
                    Logger.Error(error);
                }
            }
            if (failure != null)
            {
                var handler = SaveFailed;
                if (handler != null)
                    try { handler(failure); } catch (Exception error) { Logger.Error(error); }
                throw new IOException("Could not persist the default configuration.", failure);
            }
        }

        public static bool Save()
        {
            Exception failure = null;
            lock (SyncRoot)
            {
                if (_loading) return true;
                try
                {
                    if (_baseline == null)
                        throw new InvalidOperationException("Settings were not loaded; refusing to overwrite the stored configuration.");

                    Validate();
                    var current = Capture();
                    var changes = current.Where(pair => _baseline == null || !_baseline.ContainsKey(pair.Key) || !Equals(_baseline[pair.Key], pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value);
                    var exclusions = ProcessExclusionList.Select(NormalizeProcessName).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
                    var additions = exclusions.Except(_exclusionBaseline, StringComparer.OrdinalIgnoreCase).ToArray();
                    var removals = _exclusionBaseline.Except(exclusions, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (changes.Count != 0 || additions.Length != 0 || removals.Length != 0)
                        _store.Write(changes, additions, removals);
                    _baseline = current;
                    _exclusionBaseline = exclusions;
                    LastSaveError = null;
                }
                catch (Exception error) { Logger.Error(error); failure = LastSaveError = error; }
            }
            if (failure == null) return true;
            var handler = SaveFailed;
            if (handler != null)
                try { handler(failure); } catch (Exception error) { Logger.Error(error); }
            return false;
        }

        internal static bool ReloadDesktopSetting(bool startup)
        {
            lock (SyncRoot)
            {
                var name = startup ? "RunOnStartup" : "CreateStartMenuShortcut";
                var actual = Read(_store.Read(), name, !startup);
                if (startup) RunOnStartup = actual;
                else CreateStartMenuShortcut = actual;
                // Only reconcile this flag. Other failed edits remain dirty and can still be retried.
                if (_baseline != null) _baseline[name] = actual ? 1 : 0;
                return actual;
            }
        }

        internal static void RestoreDesktopSettingForRetry(bool startup, bool value)
        {
            lock (SyncRoot)
            {
                if (startup) RunOnStartup = value;
                else CreateStartMenuShortcut = value;
                if (_baseline != null) _baseline.Remove(startup ? "RunOnStartup" : "CreateStartMenuShortcut");
            }
        }

        internal static void SaveOrThrow()
        {
            if (!Save()) throw new IOException("The configuration could not be saved.", LastSaveError);
        }
    }
}
