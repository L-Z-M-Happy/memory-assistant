using System;
using System.Collections.Generic;
using System.IO;

namespace WinMemoryCleaner
{
    internal static class ConfigurationReset
    {
        internal static void Apply(bool keepLanguage)
        {
            var previousStartup = Settings.RunOnStartup;
            var previousShortcut = Settings.CreateStartMenuShortcut;
            try
            {
                if (!DesktopIntegration.Current.SetStartup(false))
                    throw new InvalidOperationException(Localizer.String.ErrorResetStartup);
                DesktopIntegration.Current.SetShortcut(true);
                Settings.Reset(keepLanguage);
            }
            catch (Exception failure)
            {
                var recovery = RecoverDesktop(previousStartup, previousShortcut, true);
                if (recovery.Count != 0)
                {
                    recovery.Insert(0, failure);
                    throw new AggregateException("Configuration reset and recovery did not complete.", recovery);
                }
                throw;
            }
        }

        internal static List<Exception> RecoverDesktop(bool previousStartup, bool previousShortcut, bool restoreShortcut)
        {
            var failures = new List<Exception>();
            var loaded = Settings.Reload();
            if (!loaded) failures.Add(new IOException("The saved configuration could not be read; desktop recovery used the previous known settings."));
            try
            {
                if (!DesktopIntegration.Current.SetStartup(loaded ? Settings.RunOnStartup : previousStartup))
                    throw new InvalidOperationException("The startup task could not be reconciled with the saved configuration.");
            }
            catch (Exception error) { Logger.Error(error); failures.Add(error); }
            if (restoreShortcut)
                try { DesktopIntegration.Current.SetShortcut(loaded ? Settings.CreateStartMenuShortcut : previousShortcut); }
                catch (Exception error) { Logger.Error(error); failures.Add(error); }
            return failures;
        }
    }
}
