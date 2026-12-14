using NUnit.Framework;
using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

#pragma warning disable CS1591
#pragma warning disable CS3016
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class EditableMemoryTests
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
        [TearDown]
        public void TearDown() { Settings.ConfigureStore(new MemorySettingsStore()); }

        [TestCase(0, 0)] [TestCase(1, 0)] [TestCase(2, 0)]
        [TestCase(0, 1)] [TestCase(1, 1)] [TestCase(2, 1)]
        [TestCase(0, 2)] [TestCase(1, 2)] [TestCase(2, 2)]
        public void ManualAreasPersistAndReachEveryDesktopEntry(int level, int entry)
        {
            var computer = new TestComputerService();
            var hotkeys = new TestHotkeyService();
            using (var vm = Model(computer, hotkeys))
            {
                vm.OptimizationLevel = (Enums.Memory.Optimization.Level)level;
                var expected = vm.MemoryAreas & ~Enums.Memory.Areas.CombinedPageList;
                vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.CombinedPageList).Value = false;
                Assert.IsTrue(vm.UseCustomMemoryAreas);
                Assert.IsTrue(Settings.Reload());
                Assert.AreEqual(expected, Settings.CustomMemoryAreas);
                Assert.AreEqual(expected, vm.MemoryAreas);
                if (entry == 0) vm.OptimizeCommand.Execute(null);
                else if (entry == 1) { vm.UseHotkey = true; hotkeys.RegisteredAction(); }
                else
                {
                    vm.AutoOptimizationInterval = 1;
                    typeof(MainViewModel).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(vm, DateTimeOffset.Now.AddDays(-1));
                    vm.RunScheduledOptimizationCheck();
                }
                Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && !vm.IsOptimizationRunning, 2000));
                Assert.AreEqual(expected, computer.LastAreas);
                Assert.IsNull(computer.LastLevel, "Manual areas must not be replaced by the old level mask");
            }
        }

        [TestCase(0, false)] [TestCase(1, false)] [TestCase(2, false)]
        [TestCase(0, true)] [TestCase(1, true)] [TestCase(2, true)]
        public void ServiceReloadsManualAreasForIntervalAndThreshold(int level, bool threshold)
        {
            _store.Data.Values["OptimizationLevel"] = level;
            _store.Data.Values["UseCustomMemoryAreas"] = 1;
            _store.Data.Values["CustomMemoryAreas"] = (int)Enums.Memory.Areas.SystemFileCache;
            _store.Data.Values[threshold ? "AutoOptimizationMemoryUsage" : "AutoOptimizationInterval"] = threshold ? 99 : 1;
            var computer = new TestComputerService();
            using (var service = new WinService(computer))
            {
                typeof(WinService).GetField(threshold ? "_lastAutoOptimizationByMemoryUsage" : "_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
                Assert.AreEqual(1, computer.Calls);
                Assert.AreEqual(Enums.Memory.Areas.SystemFileCache, computer.LastAreas);
                Assert.IsNull(computer.LastLevel);
            }
        }

        [TestCase(5, 1, 194)]
        [TestCase(6, 1, 214)]
        [TestCase(6, 2, 215)]
        [TestCase(6, 3, 223)]
        public void StoredManualAreasAreCapabilityFilteredAndStandbyListsDoNotOverlap(int major, int minor, int expectedMask)
        {
            Settings.UseCustomMemoryAreas = true;
            Settings.CustomMemoryAreas = (Enums.Memory.Areas)255;
            var os = ComputerService.DetectOperatingSystem(new Version(major, minor), true);
            Assert.AreEqual((Enums.Memory.Areas)expectedMask, OptimizationPolicy.GetConfiguredAreas(os));
            Assert.IsFalse((OptimizationPolicy.GetConfiguredAreas(os) & Enums.Memory.Areas.StandbyListLowPriority) != 0);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CheckingOneStandbyListUnchecksTheOtherInExistingItems(bool full)
        {
            using (var vm = Model())
            {
                vm.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
                var items = vm.MemoryAreaItems;
                var all = items.Single(item => item.Name == Localizer.String.StandbyList);
                var low = items.Single(item => item.Name == Localizer.String.StandbyListLowPriority);
                low.Value = true;
                Assert.IsFalse(all.Value);
                Assert.IsTrue(low.Value);
                if (full) all.Value = true;
                Assert.AreEqual(full, all.Value);
                Assert.AreEqual(!full, low.Value);
                Assert.AreSame(items, vm.MemoryAreaItems, "Keep keyboard focus when toggling rows");
            }
        }

        [Test]
        public void PresetRestoreAndSwitchDiscardOnlyTheManualMask()
        {
            using (var vm = Model())
            {
                vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.WorkingSet).Value = false;
                Assert.IsTrue(vm.UseCustomMemoryAreas);
                Assert.IsTrue(vm.RestoreOptimizationPresetCommand.CanExecute(null));
                vm.RestoreOptimizationPresetCommand.Execute(null);
                Assert.IsFalse(vm.UseCustomMemoryAreas);
                Assert.AreEqual(OptimizationPolicy.GetAreas(vm.OptimizationLevel, vm.Computer.OperatingSystem), vm.MemoryAreas);
                vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.RegistryCache).Value = true;
                vm.OptimizationLevel = Enums.Memory.Optimization.Level.Light;
                Assert.IsFalse(vm.UseCustomMemoryAreas);
                Assert.AreEqual(Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.StandbyListLowPriority, vm.MemoryAreas);
                Assert.IsTrue(Settings.Reload());
                Assert.IsFalse(Settings.UseCustomMemoryAreas);
            }
        }

        [Test]
        public void UncheckingEveryAreaDisablesGuiAndPreventsServiceCleanup()
        {
            var computer = new TestComputerService();
            using (var vm = Model(computer))
            {
                foreach (var item in vm.MemoryAreaItems) if (item.IsEnabled) item.Value = false;
                Assert.AreEqual(Enums.Memory.Areas.None, vm.MemoryAreas);
                Assert.IsFalse(vm.CanOptimize);
                vm.OptimizeCommand.Execute(null);
                Assert.AreEqual(0, computer.Calls);
            }
            _store.Data.Values["AutoOptimizationInterval"] = 1;
            using (var service = new WinService(computer))
            {
                typeof(WinService).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
                Assert.AreEqual(0, computer.Calls);
            }
        }

        [Test]
        public void ASelectionSnapshotDoesNotChangeIfTheUserChangesPresetsLater()
        {
            Settings.UseCustomMemoryAreas = true;
            Settings.CustomMemoryAreas = Enums.Memory.Areas.RegistryCache;
            var selection = OptimizationPolicy.Capture(Mocker.CreateWindows10OS());
            Settings.UseCustomMemoryAreas = false;
            Settings.OptimizationLevel = Enums.Memory.Optimization.Level.Light;
            var computer = new TestComputerService();
            selection.Execute(computer, Enums.Memory.Optimization.Reason.Manual);
            Assert.AreEqual(Enums.Memory.Areas.RegistryCache, computer.LastAreas);
        }

        [Test]
        public void UnsupportedRowsCannotBeEnabledAndResetClearsManualSelection()
        {
            var computer = new TestComputerService { SystemInfo = ComputerService.DetectOperatingSystem(new Version(6, 1), true) };
            using (var vm = Model(computer))
            {
                var registry = vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.RegistryCache);
                Assert.IsFalse(registry.IsEnabled);
                registry.Value = true;
                Assert.IsFalse(registry.Value);
                vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.WorkingSet).Value = false;
                Assert.IsTrue(vm.UseCustomMemoryAreas);
                vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                Assert.IsFalse(Settings.UseCustomMemoryAreas);
                Assert.AreEqual(Enums.Memory.Areas.None, Settings.CustomMemoryAreas);
            }
        }

        [Test]
        public void FailedManualSaveKeepsTheSelectionForAReportedRetry()
        {
            var store = new FlakySettingsStore();
            Settings.ConfigureStore(store);
            var notifications = new TestNotificationService();
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), notifications, false))
            {
                store.FailWrite = true;
                vm.MemoryAreaItems.Single(item => item.Name == Localizer.String.RegistryCache).Value = true;
                Assert.IsTrue(vm.UseCustomMemoryAreas);
                Assert.IsNotEmpty(notifications.LastMessage);
                store.FailWrite = false;
                Assert.IsTrue(Settings.Save());
                Assert.IsTrue(Settings.Reload());
                Assert.IsTrue(Settings.UseCustomMemoryAreas);
                Assert.IsTrue((Settings.CustomMemoryAreas & Enums.Memory.Areas.RegistryCache) != 0);
            }
        }

        [Test]
        public void ExplicitCliPresetsRemainIndependentOfSavedManualAreas()
        {
            Settings.UseCustomMemoryAreas = true;
            Settings.CustomMemoryAreas = Enums.Memory.Areas.RegistryCache;
            var parsed = StartupOptions.Parse(new[] { "/Light" });
            var native = new LevelMemoryApi();
            var service = new ComputerService(native, Mocker.CreateWindows10OS());
            var result = service.Optimize(Enums.Memory.Optimization.Reason.Manual, parsed.Level.Value);
            Assert.AreEqual(2, native.SetCalls);
            Assert.IsFalse(result.Areas.Any(item => item.Area == Enums.Memory.Areas.RegistryCache));
        }

        [Test]
        public void CustomNativeExecutionUsesOnlyTheChosenOperations()
        {
            Settings.UseCustomMemoryAreas = true;
            Settings.CustomMemoryAreas = Enums.Memory.Areas.ModifiedFileCache;
            var native = new LevelMemoryApi();
            var service = new ComputerService(native, Mocker.CreateWindows10OS());
            var result = OptimizationPolicy.Capture(service.OperatingSystem).Execute(service, Enums.Memory.Optimization.Reason.Manual);
            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(1, native.VolumeCalls);
            Assert.AreEqual(0, native.SetCalls);
            Assert.AreEqual(0, native.CacheCalls);
            Assert.AreEqual(0, native.ProcessCalls);
        }

        private static MainViewModel Model(TestComputerService computer = null, TestHotkeyService hotkeys = null)
        { return new MainViewModel(computer ?? new TestComputerService(), hotkeys ?? new TestHotkeyService(), new TestNotificationService(), false, () => false); }
    }
}
