using System;
using System.ComponentModel;
using System.ServiceProcess;
using System.Threading;
using System.Timers;
using Timer = System.Timers.Timer;

namespace WinMemoryCleaner
{
    /// <summary>Runs one background optimization at a time using the latest persisted configuration.</summary>
    public class WinService : ServiceBase
    {
        private readonly IComputerService _computerService;
        private readonly Timer _timer = new Timer(60000);
        private readonly object _lifecycle = new object();
        private readonly ManualResetEvent _idle = new ManualResetEvent(true);
        private bool _stopping;
        private bool _active;
        private int _disposed;
        private DateTimeOffset _lastAutoOptimizationByInterval = DateTimeOffset.Now;
        private DateTimeOffset _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;

        /// <summary>Creates the installed Windows service.</summary>
        public WinService() : this(DependencyInjection.Container.Resolve<IComputerService>()) { }
        internal WinService(IComputerService computerService)
        {
            _computerService = computerService;
            CanPauseAndContinue = false;
            ServiceName = Constants.App.Name;
            _timer.Elapsed += OnTimer;
        }

        /// <summary>Whether SCM has a service registration, including states that cannot currently be queried.</summary>
        public static bool IsInstalled { get { return Status != Enums.ServiceStatus.NotInstalled; } }
        /// <summary>Reports absence only when SCM specifically returns ERROR_SERVICE_DOES_NOT_EXIST.</summary>
        public static Enums.ServiceStatus Status
        {
            get
            {
                try { using (var service = new ServiceController(Constants.App.Name)) return (Enums.ServiceStatus)service.Status; }
                catch (InvalidOperationException error)
                {
                    var native = error.InnerException as Win32Exception;
                    return native != null && native.NativeErrorCode == 1060 ? Enums.ServiceStatus.NotInstalled : Enums.ServiceStatus.Unknown;
                }
                catch (Win32Exception error) { return error.NativeErrorCode == 1060 ? Enums.ServiceStatus.NotInstalled : Enums.ServiceStatus.Unknown; }
            }
        }

        /// <summary>Runs the service in a debugger.</summary>
        public void OnDebug(string[] args) { OnStart(args); OnTimer(null, null); Thread.Sleep(Timeout.Infinite); }
        /// <summary>Starts the timer.</summary>
        protected override void OnStart(string[] args) { lock (_lifecycle) { _stopping = false; _timer.Start(); } }
        /// <summary>Prevents new callbacks and waits for the active operation before reporting a stop.</summary>
        protected override void OnStop()
        {
            StopAndWait(30000);
        }

        internal void StopAndWait(int timeoutMilliseconds)
        {
            bool timerWasEnabled;
            bool wasStopping;
            lock (_lifecycle)
            {
                if (_disposed != 0) return;
                timerWasEnabled = _timer.Enabled;
                wasStopping = _stopping;
                _stopping = true;
                _timer.Stop();
            }
            if (_idle.WaitOne(timeoutMilliseconds)) return;
            // A thrown OnStop leaves SCM reporting the service as running. Preserve its scheduling state too.
            lock (_lifecycle)
            {
                if (_disposed == 0)
                {
                    _stopping = wasStopping;
                    if (timerWasEnabled) _timer.Start();
                }
            }
            throw new System.TimeoutException("The memory operation has not stopped yet.");
        }

        internal void RunScheduledCheck() { OnTimer(null, null); }
        private void OnTimer(object sender, ElapsedEventArgs args)
        {
            lock (_lifecycle)
            {
                if (_stopping || _active) return;
                _active = true;
                _idle.Reset();
            }
            try
            {
                if (!Settings.Reload()) return;
                App.SetPriority(Settings.RunOnPriority);
                if (Settings.AutoOptimizationInterval > 0 && DateTimeOffset.Now.Subtract(_lastAutoOptimizationByInterval).TotalHours >= Settings.AutoOptimizationInterval)
                {
                    _lastAutoOptimizationByInterval = DateTimeOffset.Now;
                    OptimizationPolicy.Capture(_computerService.OperatingSystem).Execute(_computerService, Enums.Memory.Optimization.Reason.Schedule);
                }
                else if (Settings.AutoOptimizationMemoryUsage > 0 &&
                    DateTimeOffset.Now.Subtract(_lastAutoOptimizationByMemoryUsage).TotalMinutes >= Constants.App.AutoOptimizationMemoryUsageInterval)
                {
                    Memory memory;
                    if (!_computerService.TryGetMemory(out memory) || memory.Physical.Free.Percentage >= Settings.AutoOptimizationMemoryUsage) return;
                    _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
                    OptimizationPolicy.Capture(_computerService.OperatingSystem).Execute(_computerService, Enums.Memory.Optimization.Reason.LowMemory);
                }
            }
            catch (Exception error) { Logger.Error(error); }
            finally { lock (_lifecycle) { _active = false; _idle.Set(); } }
        }

        /// <summary>Releases callbacks without disposing a wait handle that an active callback still owns.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (_lifecycle) { _stopping = true; _timer.Dispose(); }
                if (_idle.WaitOne(0)) _idle.Dispose();
                else ThreadPool.QueueUserWorkItem(_ => { _idle.WaitOne(); _idle.Dispose(); });
            }
            base.Dispose(disposing);
        }
    }
}
