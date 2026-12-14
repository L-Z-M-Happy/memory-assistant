using System;
using System.Windows;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    internal static class DispatcherHelper
    {
        internal static bool Post(Action action)
        {
            var app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished) return false;
            try
            {
                if (app.Dispatcher.CheckAccess()) action();
                else app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() =>
                {
                    try { action(); } catch (Exception error) { Logger.Error(error); }
                }));
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }

        // Only call without holding a monitor. Thread-affine hotkey registration needs a result.
        internal static T Invoke<T>(Func<T> action)
        {
            var app = Application.Current;
            if (app == null || app.Dispatcher.CheckAccess()) return action();
            if (app.Dispatcher.HasShutdownStarted) throw new InvalidOperationException("The application dispatcher is shutting down.");
            return (T)app.Dispatcher.Invoke(action);
        }
    }
}
