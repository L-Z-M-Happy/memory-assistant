using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Windows Memory Cleaner
    /// </summary>
    public partial class App : IDisposable
    {
        #region Fields

        internal static readonly uint RestoreWindowMessage = NativeMethods.RegisterWindowMessage(Constants.App.Id + ".Restore");
        private ViewModelLocator _viewModels;
        private int _disposed;
        private static bool _isRunning;
        private static Mutex _mutex;
        private static EventWaitHandle _restoreEvent;
        private RegisteredWaitHandle _restoreRegistration;
        private static NotifyIcon _notifyIcon;
        private static readonly object _showHidelock = new object();

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="App" /> class.
        /// </summary>
        public App()
        {
            // Log
            Logger.Level = IsInDebugMode ? Enums.Log.Levels.Debug : Enums.Log.Levels.Information;

            // Events
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            Dispatcher.UnhandledException += OnDispatcherUnhandledException;
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets a value indicating whether this instance is in debug mode.
        /// </summary>
        /// <value>
        /// <c>true</c> if this instance is in debug mode; otherwise, <c>false</c>.
        /// </value>
        public static bool IsInDebugMode
        {
            get
            {
#if DEBUG
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Gets a value indicating whether this instance is in design mode.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance is in design mode; otherwise, <c>false</c>.
        /// </value>
        public static bool IsInDesignMode
        {
            get
            {
                return DesignerProperties.GetIsInDesignMode(new DependencyObject());
            }
        }

        /// <summary>
        /// App path
        /// </summary>
        public static string Path { get; private set; }

        /// <summary>
        /// App version
        /// </summary>
        public static Version Version { get; private set; }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                if (_viewModels != null) _viewModels.Dispose();
                if (_restoreRegistration != null)
                {
                    // Wait briefly for an in-flight callback before closing the handle it uses.
                    using (var unregistered = new ManualResetEvent(false))
                    {
                        _restoreRegistration.Unregister(unregistered);
                        unregistered.WaitOne(1000);
                    }
                }
                if (_restoreEvent != null) _restoreEvent.Dispose();
                ThemeManager.Cleanup();
                Logger.Dispose();

                try
                {
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                }
                catch
                {
                    // ignored
                }

                if (_mutex != null)
                {
                    try
                    {
                        _mutex.ReleaseMutex();
                    }
                    catch
                    {
                        // ignored
                    }

                    try
                    {
                        _mutex.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }

                    _mutex = null;
                }

                try
                {
                    if (_notifyIcon != null)
                        _notifyIcon.Dispose();
                }
                catch
                {
                    // ignored
                }
            }
        }

        #endregion

        #region Methods

        private void Initialize()
        {
            // DI/IOC
            DependencyInjection.Container.Register<IComputerService, ComputerService>(true);
            DependencyInjection.Container.Register<IHotkeyService, HotkeyService>(true);
            DependencyInjection.Container.Register<INotificationService, NotificationService>(true);

            // App properties
            Path = Helper.GetExecutablePath();
            Version = Helper.GetVersion();

            // Check if app is already running
            bool createdNew;

            _restoreEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Constants.App.Id + ".RestoreRequest");
            _mutex = new Mutex(true, Constants.App.Id, out createdNew);
            _isRunning = !createdNew;

            // App Migration
            if (!_isRunning)
                Migrator.Run();

            // App priority
            SetPriority(Settings.RunOnPriority);
        }

        /// <summary>
        /// Navigates the specified URI.
        /// </summary>
        /// <param name="uri">The URI.</param>
        public static void Navigate(Uri uri)
        {
            if (uri == null)
                return;

            using (Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            })) { }
        }

        /// <summary>
        /// Called when [dispatcher unhandled exception].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="DispatcherUnhandledExceptionEventArgs" /> instance containing the event data.</param>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;

            Logger.Error(e.Exception);
        }

        /// <summary>
        /// Handles power mode changes (suspend/resume from hibernation).
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="PowerModeChangedEventArgs" /> instance containing the event data.</param>
        private static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            try
            {
                switch (e.Mode)
                {
                    case PowerModes.Resume:
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try
                            {
                                // XP/2003 need more stabilization time before reinitialization
                                Thread.Sleep(Environment.OSVersion.Version.Major < 6 ? 10000 : 5000);

                                // Retry logic for handling transient failures during system resume
                                const int maxRetries = 3;
                                var retryCount = 0;
                                Exception lastException = null;

                                while (retryCount < maxRetries)
                                {
                                    try
                                    {
                                        var mainViewModel = DependencyInjection.Container.Resolve<MainViewModel>();

                                        if (mainViewModel == null)
                                            throw new InvalidOperationException("MainViewModel could not be resolved from the DI container");

                                        mainViewModel.ReinitializeAfterHibernation();
                                        return;
                                    }
                                    catch (Exception ex)
                                    {
                                        lastException = ex;
                                        retryCount++;

                                        if (retryCount >= maxRetries)
                                        {
                                            var failureException = new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Failed to reinitialize after hibernation after {0} attempts", maxRetries), lastException);
                                            Logger.Error(failureException.Message + ": " + failureException.GetMessage());
                                            throw;
                                        }

                                        // Wait before retrying
                                        Thread.Sleep(5000);
                                    }
                                }
                            }
                            catch (Exception threadEx)
                            {
                                Logger.Error("Critical error in power mode resume handling: " + threadEx.GetMessage());
                            }
                        });
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Error handling power mode change: " + ex.GetMessage());
            }
        }

        /// <summary>
        /// Releases UI-owned resources before the dispatcher shuts down.
        /// </summary>
        /// <param name="e">Application exit details.</param>
        protected override void OnExit(System.Windows.ExitEventArgs e)
        {
            Dispose();
            base.OnExit(e);
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            Dispose();


        }

        /// <summary>
        /// Called when [notify icon click].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void OnNotifyIconClick(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            lock (_showHidelock)
            {
                switch (e.Button)
                {
                    // Show/Hide
                    case MouseButtons.Left:
                        if (MainWindow == null)
                            return;

                        if (MainWindow.OwnedWindows.Cast<View>().Any(window => window != null && window.IsDialog))
                        {
                            MainWindow.Activate();
                            MainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, true);
                            MainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, Settings.AlwaysOnTop);

                            return;
                        }

                        switch (MainWindow.Visibility)
                        {
                            case Visibility.Collapsed:
                            case Visibility.Hidden:
                                MainWindow.Show();

                                MainWindow.WindowState = WindowState.Normal;

                                MainWindow.Activate();
                                MainWindow.Focus();

                                MainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, true);
                                MainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, Settings.AlwaysOnTop);
                                MainWindow.ShowInTaskbar = true;

                                // Focus the Optimize button when restoring from notification area
                                var restoredWindow = MainWindow as MainWindow;
                                if (restoredWindow != null) restoredWindow.RestoreFocusToOptimize();
                                break;

                            case Visibility.Visible:
                                MainWindow.Hide();

                                MainWindow.ShowInTaskbar = false;
                                break;
                        }

                        ReleaseMemory();
                        return;

                    // Optimize
                    case MouseButtons.Middle:
                        if (!Settings.TrayIconOptimizeOnMiddleMouseClick)
                            return;

                        var mainViewModel = DependencyInjection.Container.Resolve<MainViewModel>();

                        if (mainViewModel.OptimizeCommand.CanExecute(null))
                            mainViewModel.OptimizeCommand.Execute(null);
                        break;
                }
            }
        }

        /// <summary>
        /// Raises the <see cref="E:Startup" /> event.
        /// </summary>
        /// <param name="startupEvent">The <see cref="StartupEventArgs" /> instance containing the event data.</param>
        protected override void OnStartup(StartupEventArgs startupEvent)
        {
            var startupType = startupEvent != null && startupEvent.Args.Length > 0 ? Enums.StartupType.Silent : Enums.StartupType.App;

            try
            {
                var options = StartupOptions.Parse(startupEvent == null ? null : startupEvent.Args);
                startupType = options.Type;
                Initialize();

                switch (startupType)
                {
                    case Enums.StartupType.App:
                        if (_isRunning)
                        {
                            _restoreEvent.Set();
                            try
                            {
                                var appHandle = NativeMethods.FindWindow(null, Constants.App.DisplayName);

                                if (appHandle != IntPtr.Zero)
                                {
                                    int appId;

                                    if (NativeMethods.GetWindowThreadProcessId(appHandle, out appId) != Constants.Windows.SystemErrorCode.ErrorSuccess)
                                        NativeMethods.AllowSetForegroundWindow(appId);

                                    NativeMethods.PostMessage(appHandle, RestoreWindowMessage, IntPtr.Zero, IntPtr.Zero);
                                    NativeMethods.ShowWindowAsync(appHandle, Constants.Windows.ShowWindow.Restore);
                                    NativeMethods.SetForegroundWindow(appHandle);
                                }
                            }
                            finally
                            {
                                Shutdown(true);
                            }
                        }

                        NativeMethods.AllowSetForegroundWindow(Process.GetCurrentProcess().Id);

                        // App startup shortcut
                        Helper.StartMenuShortcut(Settings.CreateStartMenuShortcut);

                        // Theme
                        ThemeManager.Theme = Enums.Theme.Dark;

                        // Notification Areas
                        _notifyIcon = new NotifyIcon();
                        _notifyIcon.MouseUp += OnNotifyIconClick;

                        // DI/IOC
                        DependencyInjection.Container.Register(_notifyIcon);

                        var mainWindow = new MainWindow();
                        _viewModels = Resources["ViewModelLocator"] as ViewModelLocator;
                        _restoreRegistration = ThreadPool.RegisterWaitForSingleObject(_restoreEvent, (state, timedOut) =>
                        {
                            if (_disposed == 0) DispatcherHelper.Post(() =>
                            {
                                if (_disposed != 0) return;
                                mainWindow.Show();
                                mainWindow.ShowInTaskbar = true;
                                mainWindow.WindowState = WindowState.Normal;
                                mainWindow.Activate();
                                mainWindow.Focus();
                                mainWindow.RestoreFocusToOptimize();
                            });
                        }, null, Timeout.Infinite, false);

                        if (!Settings.StartMinimized)
                        {
                            mainWindow.Show();
                            mainWindow.Activate();
                            mainWindow.Focus();
                            mainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, true);
                            mainWindow.SetCurrentValue(System.Windows.Window.TopmostProperty, Settings.AlwaysOnTop);
                        }

                        // Subscribe to power events
                        SystemEvents.PowerModeChanged += OnPowerModeChanged;

                        var startupRequested = Settings.RunOnStartup;
                        if (!RunOnStartup(startupRequested))
                        {
                            ReportStartupTaskFailure();

                            // Portable copies are not a safe target for an elevated logon task.
                            if (startupRequested && !ProtectedExecutable.IsTrusted(App.Path))
                            {
                                var removed = false;
                                try { removed = RunOnStartup(false); }
                                catch (Exception error) { Logger.Error(error); }

                                // Keep the flag if the unsafe task could not be removed, so the next launch retries.
                                if (removed)
                                {
                                    Settings.RunOnStartup = false;
                                    try { Settings.Save(); }
                                    catch (Exception error) { Logger.Error(error); }
                                }
                            }
                        }
                        ReleaseMemory();
                        break;

                    case Enums.StartupType.Installation:
                        WinServiceInstaller.Install();

                        Shutdown();
                        break;

                    case Enums.StartupType.Reset:
                        try
                        {
                            Logger.EnableConsoleOutput();

                            if (_isRunning) throw new InvalidOperationException(Localizer.String.ResetCloseRunningApp);
                            ConfigurationReset.Apply(true);

                            Logger.Information(Localizer.String.ResetCommand);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error(string.Format(Localizer.Culture, Localizer.String.ErrorResetCommand, ex.GetMessage()));
                            Shutdown(true, 1);
                        }
                        finally
                        {
                            Shutdown(true, Environment.ExitCode);
                        }

                        break;

                    case Enums.StartupType.Service:
                        using (var service = new WinService())
                        {
                            if (IsInDebugMode)
                                service.OnDebug(null);
                            else
                                ServiceBase.Run(service);
                        }
                        Shutdown();
                        break;

                    case Enums.StartupType.Silent:
                        var computerService = DependencyInjection.Container.Resolve<IComputerService>();
                        var result = options.Level.HasValue
                            ? computerService.Optimize(Enums.Memory.Optimization.Reason.Manual, options.Level.Value)
                            : computerService.Optimize(Enums.Memory.Optimization.Reason.Manual, options.Areas);
                        Shutdown(exitCode: result.Succeeded ? 0 : 1);
                        break;

                    case Enums.StartupType.Uninstallation:
                        WinServiceInstaller.Uninstall();

                        Shutdown();
                        break;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);

                if (startupType == Enums.StartupType.App)
                    ShowDialog(e);

                Shutdown(true, 1);
            }
        }

        /// <summary>
        /// Called when [unhandled exception].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="UnhandledExceptionEventArgs" /> instance containing the event data.</param>
        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Logger.Error((Exception)e.ExceptionObject);
        }

        /// <summary>
        /// Releases the app memory
        /// </summary>
        public static void ReleaseMemory()
        {
            // Garbage Collector
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            }
            catch
            {
                // ignored
            }

            // Optimize App Working Set
            try
            {
                using (var process = Process.GetCurrentProcess())
                    NativeMethods.EmptyWorkingSet(process.Handle);
            }
            catch (Exception)
            {
                // ignored
            }
        }

        /// <summary>
        /// Runs the app on startup
        /// </summary>
        /// <param name="enable">if set to <c>true</c> [enable].</param>
        public static bool RunOnStartup(bool enable)
        {
            return DesktopIntegration.Current.SetStartup(enable);
        }

        private static void ReportStartupTaskFailure()
        {
            var integration = DesktopIntegration.Current as WindowsDesktopIntegration;
            var error = integration == null ? null : integration.LastStartupError;
            var detail = error == null ? Localizer.String.Invalid : error.GetMessage();
            var message = string.Format(Localizer.Culture, "{0}: {1}", Localizer.String.RunOnStartup, detail);
            try
            {
                DependencyInjection.Container.Resolve<INotificationService>().Notify(
                    message, Constants.App.DisplayName, 10, Enums.Icon.Notification.Error);
            }
            catch (Exception failure) { Logger.Error(failure); }
        }

        /// <summary>
        /// Sets the app priority for the Windows
        /// </summary>
        public static void SetPriority(Enums.Priority priority)
        {
            bool priorityBoostEnabled;
            ProcessPriorityClass processPriorityClass;
            ThreadPriority threadPriority;
            ThreadPriorityLevel threadPriorityLevel;

            switch (priority)
            {
                case Enums.Priority.Low:
                    priorityBoostEnabled = false;
                    processPriorityClass = ProcessPriorityClass.Idle;
                    threadPriority = ThreadPriority.Lowest;
                    threadPriorityLevel = ThreadPriorityLevel.Idle;
                    break;

                case Enums.Priority.Normal:
                    priorityBoostEnabled = true;
                    processPriorityClass = ProcessPriorityClass.Normal;
                    threadPriority = ThreadPriority.Normal;
                    threadPriorityLevel = ThreadPriorityLevel.Normal;
                    break;

                case Enums.Priority.High:
                    priorityBoostEnabled = true;
                    processPriorityClass = ProcessPriorityClass.High;
                    threadPriority = ThreadPriority.Highest;
                    threadPriorityLevel = ThreadPriorityLevel.Highest;
                    break;

                default:
                    throw new NotImplementedException();
            }

            try
            {
                Thread.CurrentThread.Priority = threadPriority;
            }
            catch
            {
                // ignored
            }

            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    try
                    {
                        process.PriorityBoostEnabled = priorityBoostEnabled;
                    }
                    catch
                    {
                        // ignored
                    }

                    try
                    {
                        process.PriorityClass = processPriorityClass;
                    }
                    catch
                    {
                        // ignored
                    }

                    foreach (ProcessThread thread in process.Threads)
                    {
                        try
                        {
                            thread.PriorityBoostEnabled = priorityBoostEnabled;
                        }
                        catch
                        {
                            // ignored
                        }

                        try
                        {
                            thread.PriorityLevel = threadPriorityLevel;
                        }
                        catch
                        {
                            // ignored
                        }
                        finally
                        {
                            thread.Dispose();
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Shows a dialog
        /// </summary>
        /// <param name="exception">Exception</param>
        /// <param name="message">The message.</param>
        private void ShowDialog(Exception exception, string message = null)
        {
            ShowDialog(message ?? exception.GetMessage(), MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// Shows the dialog.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <param name="button">The button.</param>
        /// <param name="icon">The icon.</param>
        /// <param name="defaultResult">The default result.</param>
        /// <param name="options">The options.</param>
        private void ShowDialog(string message, MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.OK, System.Windows.MessageBoxOptions options = System.Windows.MessageBoxOptions.None)
        {
            try
            {
                System.Windows.MessageBox.Show(message, Constants.App.DisplayName, button, icon, defaultResult, options);
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Shuts down the app
        /// </summary>
        /// <param name="force">if set to <c>true</c> [force].</param>
        /// <param name="exitCode">The exit status reported to the caller.</param>
        public static void Shutdown(bool force = false, int exitCode = 0)
        {
            if (force) { Environment.Exit(exitCode); return; }
            if (!DispatcherHelper.Post(() => Current.Shutdown(exitCode))) Environment.Exit(exitCode);
        }

        #endregion
    }
}
