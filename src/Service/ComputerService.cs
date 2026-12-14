using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace WinMemoryCleaner
{
    /// <summary>Reads memory statistics and performs independently reported native operations.</summary>
    public class ComputerService : IComputerService
    {
        private readonly IWindowsMemoryApi _native;
        private Memory _memory = new Memory();
        private OperatingSystem _operatingSystem;

        /// <summary>Creates the Windows memory service.</summary>
        public ComputerService() : this(new WindowsMemoryApi()) { }
        internal ComputerService(IWindowsMemoryApi native) : this(native, null) { }
        internal ComputerService(IWindowsMemoryApi native, OperatingSystem operatingSystem)
        {
            _native = native;
            _operatingSystem = operatingSystem;
        }

        /// <summary>Returns the last valid memory sample if a new sample cannot be obtained.</summary>
        public Memory Memory
        {
            get
            {
                Memory fresh;
                TryGetMemory(out fresh);
                return _memory;
            }
        }

        /// <summary>Reads a new sample; failures are explicit and never return an old sample as fresh.</summary>
        public bool TryGetMemory(out Memory memory)
        {
            try { memory = new Memory(_native.ReadMemory()); _memory = memory; return true; }
            catch (Exception error) { Logger.Error(error); memory = null; return false; }
        }

        /// <summary>Executes exactly the supported preset for a level.</summary>
        public OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Optimization.Level level)
        {
            return Optimize(reason, OptimizationPolicy.GetAreas(level, OperatingSystem));
        }

        /// <summary>Reports supported operating system capabilities.</summary>
        public OperatingSystem OperatingSystem
        {
            get { return _operatingSystem ?? (_operatingSystem = DetectOperatingSystem(Environment.OSVersion.Version, Environment.Is64BitOperatingSystem)); }
        }

        internal static OperatingSystem DetectOperatingSystem(Version version, bool is64Bit)
        {
            return new OperatingSystem
            {
                Is64Bit = is64Bit,
                IsWindows7OrGreater = version >= new Version(6, 1),
                IsWindows8OrGreater = version >= new Version(6, 2),
                IsWindows81OrGreater = version >= new Version(6, 3),
                IsWindowsVistaOrGreater = version >= new Version(6, 0),
                IsWindowsXpOrGreater = version >= new Version(5, 1)
            };
        }

        /// <summary>Reports completed steps without letting a subscriber prevent the native operation.</summary>
        public event Action<byte, string> OnOptimizeProgressUpdate;

        /// <summary>Optimizes selected areas and returns their individual success or failure.</summary>
        public OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas)
        {
            if ((areas & ~(Enums.Memory.Areas)255) != 0)
                throw new ArgumentOutOfRangeException("areas");
            var result = new OptimizationResult();
            if (areas == Enums.Memory.Areas.None) return result;
            if ((areas & Enums.Memory.Areas.StandbyList) != 0)
                areas &= ~Enums.Memory.Areas.StandbyListLowPriority;
            var operations = new[]
            {
                Tuple.Create(Enums.Memory.Areas.WorkingSet, Localizer.String.WorkingSet, (Action)OptimizeWorkingSet),
                Tuple.Create(Enums.Memory.Areas.SystemFileCache, Localizer.String.SystemFileCache, (Action)OptimizeSystemFileCache),
                Tuple.Create(Enums.Memory.Areas.ModifiedPageList, Localizer.String.ModifiedPageList, (Action)(() => MemoryListCommand(Constants.Windows.SystemMemoryListCommand.MemoryFlushModifiedList, OperatingSystem.HasModifiedPageList))),
                Tuple.Create(Enums.Memory.Areas.StandbyList, Localizer.String.StandbyList, (Action)(() => MemoryListCommand(Constants.Windows.SystemMemoryListCommand.MemoryPurgeStandbyList, OperatingSystem.HasStandbyList))),
                Tuple.Create(Enums.Memory.Areas.StandbyListLowPriority, Localizer.String.StandbyListLowPriority, (Action)(() => MemoryListCommand(Constants.Windows.SystemMemoryListCommand.MemoryPurgeLowPriorityStandbyList, OperatingSystem.HasStandbyList))),
                Tuple.Create(Enums.Memory.Areas.CombinedPageList, Localizer.String.CombinedPageList, (Action)OptimizeCombinedPageList),
                Tuple.Create(Enums.Memory.Areas.RegistryCache, Localizer.String.RegistryCache, (Action)OptimizeRegistryCache),
                Tuple.Create(Enums.Memory.Areas.ModifiedFileCache, Localizer.String.ModifiedFileCache, (Action)OptimizeModifiedFileCache)
            };
            byte progress = 0;
            foreach (var operation in operations.Where(operation => (areas & operation.Item1) != 0))
            {
                ReportProgress(++progress, operation.Item2);
                var entry = new OptimizationAreaResult { Area = operation.Item1, Name = operation.Item2 };
                var watch = Stopwatch.StartNew();
                try
                {
                    RequireSupport((OptimizationPolicy.SupportedAreas(OperatingSystem) & operation.Item1) != 0, operation.Item2);
                    operation.Item3(); entry.Success = true;
                }
                catch (Exception error) { entry.Error = error.GetMessage(); }
                entry.Duration = watch.Elapsed;
                result.Add(entry);
            }
            ReportProgress(++progress, Localizer.String.GarbageCollector);
            _native.ReleaseSelfMemory();
            WriteLog(result, reason);
            return result;
        }

        private void ReportProgress(byte value, string name)
        {
            var handler = OnOptimizeProgressUpdate;
            if (handler == null) return;
            try { handler(value, name); }
            catch (Exception error) { Logger.Error(error); }
        }

        private static void WriteLog(OptimizationResult result, Enums.Memory.Optimization.Reason reason)
        {
            foreach (var success in new[] { true, false })
            {
                var entries = result.Areas.Where(area => area.Success == success).ToArray();
                if (entries.Length == 0) continue;
                var data = new LogOptimizationData { Reason = reason.GetString() };
                foreach (var entry in entries)
                    data.MemoryAreas.Add(new LogOptimizationDataMemoryArea { Name = entry.Name, Error = entry.Error,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", entry.Duration.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)) });
                data.Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", entries.Sum(entry => entry.Duration.TotalSeconds), Localizer.String.Seconds.ToLower(Localizer.Culture));
                Logger.Log(new Log(success ? Enums.Log.Levels.Information : Enums.Log.Levels.Error,
                    success ? Localizer.String.MemoryOptimized : Localizer.String.Invalid, data));
            }
        }

        private static void RequireSupport(bool supported, string name)
        {
            if (!supported) throw new NotSupportedException(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, name));
        }

        private void MemoryListCommand(int command, bool supported)
        {
            RequireSupport(supported, Localizer.String.MemoryAreas);
            _native.EnablePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName);
            _native.SetSystemInformation(Constants.Windows.SystemInformationClass.SystemMemoryListInformation, command);
        }

        private void OptimizeCombinedPageList()
        {
            RequireSupport(OperatingSystem.HasCombinedPageList, Localizer.String.CombinedPageList);
            _native.EnablePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName);
            _native.SetSystemInformation(Constants.Windows.SystemInformationClass.SystemCombinePhysicalMemoryInformation, new Structs.Windows.MemoryCombineInformationEx());
        }

        private void OptimizeRegistryCache()
        {
            RequireSupport(OperatingSystem.HasRegistryHive, Localizer.String.RegistryCache);
            _native.SetSystemInformation(Constants.Windows.SystemInformationClass.SystemRegistryReconciliationInformation, null);
        }

        private void OptimizeSystemFileCache()
        {
            RequireSupport(OperatingSystem.HasSystemFileCache, Localizer.String.SystemFileCache);
            _native.EnablePrivilege(Constants.Windows.Privilege.SeIncreaseQuotaName);
            _native.FlushFileCache(OperatingSystem.IsWindowsVistaOrGreater || OperatingSystem.Is64Bit, OperatingSystem.Is64Bit);
        }

        private void OptimizeModifiedFileCache()
        {
            RequireSupport(OperatingSystem.HasModifiedFileCache, Localizer.String.ModifiedFileCache);
            var errors = new List<string>();
            var volumes = _native.FixedVolumes.ToArray();
            if (volumes.Length == 0) throw new InvalidOperationException("No fixed volumes are available.");
            foreach (var volume in volumes)
            {
                try { _native.FlushVolume(volume); }
                catch (Exception error) { errors.Add(volume + ": " + error.GetMessage()); }
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(" | ", errors));
        }

        private void OptimizeWorkingSet()
        {
            RequireSupport(OperatingSystem.HasWorkingSet, Localizer.String.WorkingSet);
            var exclusions = Settings.GetProcessExclusions();
            if (exclusions.Length == 0 && OperatingSystem.IsWindowsVistaOrGreater)
            {
                MemoryListCommand(Constants.Windows.SystemMemoryListCommand.MemoryEmptyWorkingSets, true);
                return;
            }
            _native.EnablePrivilege(Constants.Windows.Privilege.SeDebugName);
            var errors = new List<string>();
            var successes = 0;
            var denied = 0;
            foreach (var process in _native.GetProcesses())
            {
                if (process == null) continue;
                using (process)
                {
                    var name = "process";
                    try
                    {
                        name = process.ProcessName;
                        if (exclusions.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                        _native.EmptyWorkingSet(process);
                        successes++;
                    }
                    catch (InvalidOperationException) { /* Process exited while being sampled. */ }
                    catch (Win32Exception error)
                    {
                        if (error.NativeErrorCode == Constants.Windows.SystemErrorCode.ErrorAccessDenied) denied++;
                        else
                            errors.Add(name + ": " + error.GetMessage());
                    }
                }
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(" | ", errors));
            if (successes == 0) throw new InvalidOperationException(string.Format(Localizer.Culture, Localizer.String.NoWorkingSetsOptimized, denied));
        }
    }
}
