using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinMemoryCleaner
{
    // Coordinate persistent desktop effects without discarding other pending settings.
    internal static class DesktopSettings
    {
        internal static void ChangeStartup(bool enabled) { Change(true, enabled); }
        internal static void ChangeShortcut(bool enabled) { Change(false, enabled); }

        private static void SetFlag(bool startup, bool value)
        {
            if (startup) Settings.RunOnStartup = value;
            else Settings.CreateStartMenuShortcut = value;
        }

        private static void Apply(IDesktopIntegration desktop, bool startup, bool enabled)
        {
            if (startup)
            {
                if (!desktop.SetStartup(enabled))
                {
                    var windows = desktop as WindowsDesktopIntegration;
                    throw windows != null && windows.LastStartupError != null
                        ? windows.LastStartupError
                        : new InvalidOperationException(Localizer.String.Invalid);
                }
            }
            else desktop.SetShortcut(enabled);
        }

        private static void Change(bool startup, bool enabled)
        {
            var previous = startup ? Settings.RunOnStartup : Settings.CreateStartMenuShortcut;
            var desktop = DesktopIntegration.Current;
            try
            {
                Apply(desktop, startup, enabled);
                SetFlag(startup, enabled);
                Settings.SaveOrThrow();
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                var actual = previous;
                try { actual = Settings.ReloadDesktopSetting(startup); }
                catch (Exception error)
                {
                    Settings.RestoreDesktopSettingForRetry(startup, previous);
                    errors.Add(new IOException("The saved desktop setting could not be read; recovery used the previous known value.", error));
                }
                try { Apply(desktop, startup, actual); }
                catch (Exception error) { errors.Add(error); }
                if (errors.Count > 1) throw new AggregateException("The desktop setting and its recovery did not complete: " +
                    string.Join(" | ", errors.Select(error => error.GetMessage())), errors);
                throw;
            }
        }
    }
}
