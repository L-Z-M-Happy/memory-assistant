using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

#pragma warning disable CS1591
#pragma warning disable CS3016
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class OptimizationLevelTests
    {
        private MemorySettingsStore _store;
        [SetUp]
        public void SetUp()
        {
            _store = new MemorySettingsStore();
            Settings.ConfigureStore(_store);
            DesktopIntegration.Current = new TestDesktopIntegration();
            if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            typeof(App).GetProperty("Version").SetValue(null, typeof(App).Assembly.GetName().Version, null);
        }

        [TestCase(5, 1, 0, 64)]
        [TestCase(5, 1, 1, 192)]
        [TestCase(5, 1, 2, 194)]
        [TestCase(5, 2, 0, 64)]
        [TestCase(5, 2, 1, 192)]
        [TestCase(5, 2, 2, 194)]
        [TestCase(6, 0, 0, 32)]
        [TestCase(6, 0, 1, 224)]
        [TestCase(6, 0, 2, 214)]
        [TestCase(6, 1, 0, 32)]
        [TestCase(6, 1, 1, 224)]
        [TestCase(6, 1, 2, 214)]
        [TestCase(6, 2, 0, 33)]
        [TestCase(6, 2, 1, 225)]
        [TestCase(6, 2, 2, 215)]
        [TestCase(6, 3, 0, 33)]
        [TestCase(6, 3, 1, 225)]
        [TestCase(6, 3, 2, 223)]
        [TestCase(10, 0, 0, 33)]
        [TestCase(10, 0, 1, 225)]
        [TestCase(10, 0, 2, 223)]
        public void PresetsHaveExplicitSupportedActionsAcrossWindowsVersions(int major, int minor, int level, int expected)
        {
            var system = ComputerService.DetectOperatingSystem(new Version(major, minor), IntPtr.Size == 8);
            var native = new LevelMemoryApi();
            var result = new ComputerService(native, system).Optimize(Enums.Memory.Optimization.Reason.Manual, (Enums.Memory.Optimization.Level)level);
            var actual = result.Areas.Aggregate(Enums.Memory.Areas.None, (mask, area) => mask | area.Area);
            Assert.AreEqual((Enums.Memory.Areas)expected, actual);
            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Areas.Select(a => a.Error)));
            Assert.IsFalse(result.HasFailures);
        }

        [TestCase(0, 2, 0, 0)]
        [TestCase(1, 3, 1, 0)]
        [TestCase(2, 5, 1, 1)]
        public void LevelsDispatchDifferentNativeOperations(int level, int setCalls, int cacheCalls, int volumeCalls)
        {
            var native = new LevelMemoryApi();
            var result = new ComputerService(native, Mocker.CreateWindows10OS()).Optimize(Enums.Memory.Optimization.Reason.Manual, (Enums.Memory.Optimization.Level)level);
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(setCalls, native.SetCalls);
            Assert.AreEqual(cacheCalls, native.CacheCalls);
            Assert.AreEqual(volumeCalls, native.VolumeCalls);
            Assert.AreEqual(level == 2, native.Commands.Contains(Constants.Windows.SystemMemoryListCommand.MemoryPurgeStandbyList));
            Assert.AreEqual(level != 2, native.Commands.Contains(Constants.Windows.SystemMemoryListCommand.MemoryPurgeLowPriorityStandbyList));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ASelectedLevelPersistsAndTheGuiUsesThatLevel(int selection)
        {
            var fake = new TestComputerService();
            using (var vm = new MainViewModel(fake, new TestHotkeyService(), new TestNotificationService(), false))
            {
                vm.OptimizationLevel = (Enums.Memory.Optimization.Level)selection;
                Assert.IsTrue(Settings.Reload());
                Assert.AreEqual((Enums.Memory.Optimization.Level)selection, Settings.OptimizationLevel);
                vm.OptimizeCommand.Execute(null);
                Assert.IsTrue(RegressionTests.WaitUntil(() => fake.Calls == 1 && !vm.IsOptimizationRunning, 2000));
                Assert.AreEqual((Enums.Memory.Optimization.Level)selection, fake.LastLevel);
                Assert.AreEqual(vm.MemoryAreas, fake.LastAreas);
                Assert.IsTrue(vm.MemoryAreaItems.All(item => item.Setter != null));
                Assert.AreEqual(3, vm.OptimizationLevels.Count);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void AServiceReloadsTheSelectedLevelInsteadOfUsingAStaleOrAllAreaMask(int selection)
        {
            _store.Data.Values["OptimizationLevel"] = selection;
            _store.Data.Values["AutoOptimizationInterval"] = 1;
            var fake = new TestComputerService();
            using (var service = new WinService(fake))
            {
                typeof(WinService).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
                Assert.AreEqual(1, fake.Calls);
                Assert.AreEqual((Enums.Memory.Optimization.Level)selection, fake.LastLevel);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void DesktopScheduledOptimizationUsesTheSelectedLevel(int selection)
        {
            var fake = new TestComputerService();
            using (var vm = new MainViewModel(fake, new TestHotkeyService(), new TestNotificationService(), false, () => false))
            {
                vm.OptimizationLevel = (Enums.Memory.Optimization.Level)selection;
                vm.AutoOptimizationInterval = 1;
                typeof(MainViewModel).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(vm, DateTimeOffset.Now.AddDays(-1));
                vm.RunScheduledOptimizationCheck();
                Assert.IsTrue(RegressionTests.WaitUntil(() => fake.Calls == 1 && vm.CanOptimize, 2000));
                Assert.AreEqual((Enums.Memory.Optimization.Level)selection, fake.LastLevel);
            }
        }

        [Test]
        public void DesktopThresholdDoesNotUseThePreviouslyDisplayedSampleAfterReadFailure()
        {
            var fake = new TestComputerService();
            using (var vm = new MainViewModel(fake, new TestHotkeyService(), new TestNotificationService(), false, () => false))
            {
                vm.AutoOptimizationMemoryUsage = 60;
                Assert.Less(vm.Computer.Memory.Physical.Free.Percentage, 60);
                fake.FailMemory = true;
                typeof(MainViewModel).GetField("_lastAutoOptimizationByMemoryUsage", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(vm, DateTimeOffset.Now.AddDays(-1));
                vm.RunScheduledOptimizationCheck();
                Assert.AreEqual(0, fake.Calls);
            }
        }

        [Test]
        public void HotkeyUsesTheCurrentLevelAfterChangingPresets()
        {
            var fake = new TestComputerService();
            var hotkey = new TestHotkeyService();
            using (var vm = new MainViewModel(fake, hotkey, new TestNotificationService(), false))
            {
                vm.UseHotkey = true;
                vm.OptimizationLevel = Enums.Memory.Optimization.Level.Light;
                hotkey.RegisteredAction();
                Assert.IsTrue(RegressionTests.WaitUntil(() => fake.Calls == 1 && vm.CanOptimize, 2000));
                Assert.AreEqual(Enums.Memory.Optimization.Level.Light, fake.LastLevel);
                vm.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
                hotkey.RegisteredAction();
                Assert.IsTrue(RegressionTests.WaitUntil(() => fake.Calls == 2 && vm.CanOptimize, 2000));
                Assert.AreEqual(Enums.Memory.Optimization.Level.Deep, fake.LastLevel);
            }
        }

        [TestCase("/Light", 0)]
        [TestCase("/standard", 1)]
        [TestCase("--Deep", 2)]
        [TestCase("/Level:Deep", 2)]
        public void CommandLineLevelsUseTheSharedPresetContract(string argument, int expected)
        {
            var options = StartupOptions.Parse(new[] { argument });
            Assert.AreEqual(Enums.StartupType.Silent, options.Type);
            Assert.AreEqual((Enums.Memory.Optimization.Level)expected, options.Level.Value);
            Assert.AreEqual(Enums.Memory.Areas.None, options.Areas);
        }

        [TestCase("/Light", "/Deep")]
        [TestCase("/Deep", "/WorkingSet")]
        [TestCase("/Reset", "/Deep")]
        [TestCase("/Install", "/Service")]
        public void ConflictingCommandsAreRejectedBeforeInitialization(string first, string second)
        {
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { first, second }));
        }

        [Test]
        public void UpdatesAndTheirConfigurationHaveBeenRemoved()
        {
            var assembly = typeof(App).Assembly;
            foreach (var type in new[] { "Updater", "UpdateInstaller", "UpdateSecurity", "UpdateTransport", "UpdateManifest" })
                Assert.IsNull(assembly.GetType("WinMemoryCleaner." + type));
            Assert.IsNull(typeof(Settings).GetProperty("AutoUpdate"));
            Assert.IsNull(typeof(MainViewModel).GetProperty("AutoUpdate"));
            Assert.IsNull(typeof(Localization).GetProperty("AutoUpdate"));
            Assert.Throws<ArgumentException>(() => StartupOptions.Parse(new[] { "/ApplyUpdate", "manifest.json" }));
        }

        [Test]
        public void LegacyExplicitAreaCommandsRemainExplicitAndDoNotMixWithLevels()
        {
            var options = StartupOptions.Parse(new[] { "/WorkingSet", "/SystemFileCache" });
            Assert.AreEqual(Enums.StartupType.Silent, options.Type);
            Assert.IsNull(options.Level);
            Assert.AreEqual(Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.SystemFileCache, options.Areas);
        }

        [Test]
        public void AllProcessesDeniedCannotReportSuccessfulWorkingSetCleanup()
        {
            Settings.ProcessExclusionList.Add("unrelated process");
            var native = new LevelMemoryApi { DenyProcesses = true };
            var result = new ComputerService(native, Mocker.CreateWindows10OS()).Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.WorkingSet);
            Assert.AreEqual(1, native.ProcessCalls);
            Assert.AreEqual(0, result.SuccessCount);
            Assert.AreEqual(1, result.FailureCount);
            Assert.IsFalse(result.Succeeded);
            Assert.IsNotEmpty(result.Areas[0].Error);
        }

        [Test]
        public void ExcludedProcessNamesWithTerminalExeRoundTripWithoutBeingShortened()
        {
            var names = new[] { "tool.exe", "tool.exe.exe", "My App", "I.EXE", "my.exe.helper" };
            foreach (var name in names) Settings.ProcessExclusionList.Add(name);
            for (var iteration = 0; iteration < 3; iteration++)
            {
                Assert.IsTrue(Settings.Save());
                Assert.IsTrue(Settings.Reload());
                CollectionAssert.AreEquivalent(names, Settings.GetProcessExclusions());
            }
        }

        [Test]
        public void AddingAnActualProcessNameDoesNotTreatItAsAnExecutableFileName()
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                vm.AddProcessToExclusionListCommand.Execute("tool.exe");
                Settings.Reload();
                CollectionAssert.Contains(Settings.GetProcessExclusions(), "tool.exe");
            }
        }

        [Test]
        public void FailedPersistenceReportsFailureKeepsTheDeltaAndCanRetry()
        {
            var store = new FlakySettingsStore();
            Settings.ConfigureStore(store);
            Settings.AlwaysOnTop = true;
            store.FailWrite = true;
            Assert.IsFalse(Settings.Save());
            Assert.IsInstanceOf<IOException>(Settings.LastSaveError);
            Assert.IsTrue(Settings.AlwaysOnTop);
            Assert.IsFalse(store.Inner.Data.Values.ContainsKey("AlwaysOnTop"));
            store.FailWrite = false;
            Assert.IsTrue(Settings.Save());
            Settings.Reload();
            Assert.IsTrue(Settings.AlwaysOnTop);
            Assert.IsNull(Settings.LastSaveError);
        }

        [Test]
        public void GuiShowsAPersistenceFailureInsteadOfSilentlyClaimingSavedSettings()
        {
            var store = new FlakySettingsStore();
            Settings.ConfigureStore(store);
            var notification = new TestNotificationService();
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), notification, false))
            {
                store.FailWrite = true;
                vm.AlwaysOnTop = true;
                Assert.IsNotEmpty(notification.LastMessage);
                StringAssert.Contains("injected", notification.LastMessage);
            }
        }

        [Test]
        public void CriticalSaveFailuresPropagateToCliOrInstallerCallers()
        {
            var store = new FlakySettingsStore();
            Settings.ConfigureStore(store);
            Settings.StartMinimized = true;
            store.FailWrite = true;
            Assert.Throws<IOException>(Settings.SaveOrThrow);
        }

        [Test]
        public void FailedConfigReloadDoesNotReplaceLiveSettingsWithDefaults()
        {
            var store = new FlakySettingsStore();
            Settings.ConfigureStore(store);
            Settings.AlwaysOnTop = true;
            Settings.Save();
            store.FailRead = true;
            Assert.IsFalse(Settings.Reload());
            Assert.IsTrue(Settings.AlwaysOnTop);
        }

        [Test]
        public void AFailedMemorySampleNeverTriggersServiceLowMemoryOptimization()
        {
            _store.Data.Values["AutoOptimizationMemoryUsage"] = 10;
            var native = new LevelMemoryApi { LowMemory = true };
            var computer = new ComputerService(native, Mocker.CreateWindows10OS());
            Assert.AreEqual(1, computer.Memory.Physical.Free.Percentage);
            native.FailRead = true;
            using (var service = new WinService(computer))
            {
                typeof(WinService).GetField("_lastAutoOptimizationByMemoryUsage", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
            }
            Assert.AreEqual(0, native.SetCalls);
            Assert.AreEqual(0, native.ProcessCalls);
            Assert.AreEqual(0, native.CacheCalls);
            Memory failed;
            Assert.IsFalse(computer.TryGetMemory(out failed));
            Assert.IsNull(failed);
        }

        [Test]
        public void AServiceCanPerformIntervalOptimizationWithoutClaimingAFreshThresholdSample()
        {
            _store.Data.Values["AutoOptimizationInterval"] = 1;
            var computer = new TestComputerService { FailMemory = true };
            using (var service = new WinService(computer))
            {
                typeof(WinService).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
            }
            Assert.AreEqual(1, computer.Calls);
        }

        [Test]
        public void MissingBeforeOrAfterSamplesDoNotProduceAnInventedFreedAmount()
        {
            var computer = new TestComputerService { FailMemory = true };
            var notification = new TestNotificationService();
            using (var vm = new MainViewModel(computer, new TestHotkeyService(), notification, false))
            {
                vm.OptimizeCommand.Execute(null);
                Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && vm.CanOptimize, 2000));
                StringAssert.Contains(Localizer.String.MemorySampleUnavailable, notification.LastMessage);
            }
        }

        [Test]
        public void AnUnsupportedExplicitAreaReportsItsNameInsteadOfAFormatPlaceholder()
        {
            var native = new LevelMemoryApi();
            var system = ComputerService.DetectOperatingSystem(new Version(6, 1), false);
            var result = new ComputerService(native, system).Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.RegistryCache);
            Assert.AreEqual(1, result.FailureCount);
            StringAssert.Contains(Localizer.String.RegistryCache, result.Areas[0].Error);
            StringAssert.DoesNotContain("{0}", result.Areas[0].Error);
            Assert.AreEqual(0, native.SetCalls);
        }

        [Test]
        public void ResetSynchronizesDesktopStateAndDefaultsThroughOneWorkflow()
        {
            Settings.RunOnStartup = true;
            Settings.CreateStartMenuShortcut = false;
            Settings.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
            Settings.ProcessExclusionList.Add("example.exe");
            Settings.Save();
            ConfigurationReset.Apply(true);
            var desktop = (TestDesktopIntegration)DesktopIntegration.Current;
            Assert.IsFalse(desktop.LastStartupEnabled);
            Assert.IsTrue(desktop.LastShortcutEnabled);
            Assert.AreEqual(1, desktop.StartupCalls);
            Assert.AreEqual(1, desktop.ShortcutCalls);
            Settings.Reload();
            Assert.AreEqual(Enums.Memory.Optimization.Level.Standard, Settings.OptimizationLevel);
            Assert.IsFalse(Settings.RunOnStartup);
            Assert.IsEmpty(Settings.GetProcessExclusions());
            Assert.AreEqual(Enums.StartupType.Reset, StartupOptions.Parse(new[] { "/Reset" }).Type);
        }

        [Test]
        public void AFailedResetTaskChangeLeavesSettingsAndHotkeyAvailable()
        {
            Settings.UseHotkey = true;
            Settings.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
            Settings.Save();
            var hotkey = new TestHotkeyService();
            var notification = new TestNotificationService();
            using (var vm = new MainViewModel(new TestComputerService(), hotkey, notification, false))
            {
                ((TestDesktopIntegration)DesktopIntegration.Current).StartupResult = false;
                vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                Assert.IsTrue(Settings.UseHotkey);
                Assert.AreEqual(Enums.Memory.Optimization.Level.Deep, Settings.OptimizationLevel);
                Assert.AreEqual(2, hotkey.Registrations);
                Assert.IsNotEmpty(notification.LastMessage);
            }
        }

        [Test]
        public void DeploymentRetriesWhileTheStoppedProcessReleasesItsFile()
        {
            var directory = Path.Combine(Path.GetTempPath(), "wmc-deploy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, "target.bin");
            var staged = Path.Combine(directory, "staged.bin");
            File.WriteAllText(target, "old");
            File.WriteAllText(staged, "new");
            using (var entered = new ManualResetEvent(false))
            {
                var holder = new Thread(() =>
                {
                    using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
                    { entered.Set(); Thread.Sleep(400); }
                }) { IsBackground = true };
                try
                {
                    holder.Start();
                    Assert.IsTrue(entered.WaitOne(1000));
                    ServiceDeployment.ReplaceFile(staged, target, 10);
                    Assert.AreEqual("new", File.ReadAllText(target));
                }
                finally { holder.Join(2000); File.Delete(staged); File.Delete(target); Directory.Delete(directory); }
            }
        }

        [Test]
        public void AStopTimeoutRestoresSchedulingInsteadOfLeavingTheRunningServiceInert()
        {
            _store.Data.Values["AutoOptimizationInterval"] = 1;
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                var computer = new TestComputerService { OnOptimize = () => { entered.Set(); release.WaitOne(2000); } };
                using (var service = new WinService(computer))
                {
                    var type = typeof(WinService);
                    type.GetMethod("OnStart", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(service, new object[] { new string[0] });
                    var previous = type.GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic);
                    previous.SetValue(service, DateTimeOffset.Now.AddDays(-1));
                    var worker = new Thread(service.RunScheduledCheck) { IsBackground = true };
                    worker.Start();
                    try
                    {
                        Assert.IsTrue(entered.WaitOne(1000));
                        Assert.Throws<System.TimeoutException>(() => service.StopAndWait(25));
                        Assert.IsFalse((bool)type.GetField("_stopping", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service));
                        Assert.IsTrue(((System.Timers.Timer)type.GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service)).Enabled);
                    }
                    finally { release.Set(); Assert.IsTrue(worker.Join(2000)); }
                    computer.OnOptimize = null;
                    previous.SetValue(service, DateTimeOffset.Now.AddDays(-1));
                    service.RunScheduledCheck();
                    Assert.AreEqual(2, computer.Calls);
                }
            }
        }

        [Test]
        public void InvalidOrMissingStoredLevelsFallBackToStandard()
        {
            Assert.AreEqual(Enums.Memory.Optimization.Level.Standard, Settings.OptimizationLevel);
            _store.Data.Values["OptimizationLevel"] = 999;
            Assert.IsTrue(Settings.Reload());
            Assert.AreEqual(Enums.Memory.Optimization.Level.Standard, Settings.OptimizationLevel);
            Assert.Throws<ArgumentOutOfRangeException>(() => OptimizationPolicy.GetAreas((Enums.Memory.Optimization.Level)999, Mocker.CreateWindows10OS()));
        }
    }

    internal sealed class FlakySettingsStore : ISettingsStore
    {
        internal readonly MemorySettingsStore Inner = new MemorySettingsStore();
        internal bool FailWrite, FailRead;
        public SettingsData Read() { if (FailRead) throw new IOException("injected read failure"); return Inner.Read(); }
        public void Replace(SettingsData replacement)
        { if (FailWrite) throw new IOException("injected write failure"); Inner.Replace(replacement); }
        public void Write(IDictionary<string, object> changes, string[] additions, string[] removals)
        { if (FailWrite) throw new IOException("injected write failure"); Inner.Write(changes, additions, removals); }
    }

    internal sealed class LevelMemoryApi : IWindowsMemoryApi
    {
        internal bool DenyProcesses, LowMemory, FailRead;
        internal int ProcessCalls, SetCalls, CacheCalls, VolumeCalls;
        internal readonly List<int> Commands = new List<int>();
        public Structs.Windows.MemoryStatusEx ReadMemory()
        {
            if (FailRead) throw new Win32Exception(5);
            return Mocker.CreateMemoryStatusEx(availPhysical: LowMemory ? 85899345UL : 4294967296UL, memoryLoad: (byte)(LowMemory ? 99 : 50));
        }
        public void EnablePrivilege(string name) { }
        public void SetSystemInformation(int kind, object value)
        { SetCalls++; if (kind == Constants.Windows.SystemInformationClass.SystemMemoryListInformation) Commands.Add((int)value); }
        public void FlushFileCache(bool available, bool is64Bit) { CacheCalls++; }
        public IEnumerable<string> FixedVolumes { get { return new[] { @"C:\" }; } }
        public void FlushVolume(string volume) { VolumeCalls++; }
        public IEnumerable<Process> GetProcesses() { return new[] { Process.GetCurrentProcess() }; }
        public void EmptyWorkingSet(Process process) { ProcessCalls++; if (DenyProcesses) throw new Win32Exception(5); }
        public void ReleaseSelfMemory() { }
    }
}
