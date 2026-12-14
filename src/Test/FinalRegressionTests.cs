using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

#pragma warning disable CS1591
#pragma warning disable CS3016
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class FinalRegressionTests
    {
        private FinalSettingsStore _store;
        private FinalDesktop _desktop;
        [SetUp]
        public void SetUp()
        {
            _store = new FinalSettingsStore();
            Settings.ConfigureStore(_store);
            _desktop = new FinalDesktop();
            DesktopIntegration.Current = _desktop;
            if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            typeof(App).GetProperty("Version").SetValue(null, typeof(App).Assembly.GetName().Version, null);
        }
        [TearDown]
        public void TearDown()
        {
            Settings.ConfigureStore(new MemorySettingsStore());
            DesktopIntegration.Current = new TestDesktopIntegration();
            Pump();
        }

        [Test]
        public void FailedHotkeyDisableRetainsEnabledStateAndCanBeRetried()
        {
            var api = new FinalHotkeyApi();
            var notifications = new TestNotificationService();
            var computer = new TestComputerService();
            using (var hotkeys = new HotkeyService(api))
            using (var vm = Model(computer, hotkeys, notifications))
            {
                vm.UseHotkey = true;
                var key = new Hotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);
                api.FailUnregister = true;
                vm.UseHotkey = false;
                Assert.IsTrue(vm.UseHotkey, "Do not claim the kernel hotkey was disabled");
                Assert.AreEqual(1, _store.Inner.Data.Values["UseHotkey"]);
                Assert.IsNotEmpty(notifications.LastMessage);
                api.FailUnregister = false;
                vm.UseHotkey = false;
                Assert.IsFalse(vm.UseHotkey);
                Assert.AreEqual(0, _store.Inner.Data.Values["UseHotkey"]);
                SendHotkey(hotkeys, key);
                Assert.AreEqual(0, computer.Calls);
            }
        }

        [Test]
        public void AHotkeyCallbackHonorsTheCurrentEnabledSetting()
        {
            var hotkeys = new TestHotkeyService();
            var computer = new TestComputerService();
            using (var vm = Model(computer, hotkeys))
            {
                vm.UseHotkey = true;
                var pending = hotkeys.RegisteredAction;
                Settings.UseHotkey = false;
                pending();
                Assert.AreEqual(0, computer.Calls);
                vm.UseHotkey = true;
                hotkeys.RegisteredAction();
                Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && vm.CanOptimize, 2000));
            }
        }

        [Test]
        public void AResetRequestedDuringOptimizationDoesNotChangeBusyOrConfiguration()
        {
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                var computer = new TestComputerService { OnOptimize = () => { entered.Set(); release.WaitOne(5000); } };
                using (var vm = Model(computer))
                {
                    vm.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
                    vm.OptimizeCommand.Execute(null);
                    try
                    {
                        Assert.IsTrue(entered.WaitOne(2000));
                        Assert.IsFalse(vm.ResetSettingsToDefaultConfigurationCommand.CanExecute(null));
                        vm.ResetSettingsToDefaultConfigurationCommand.Execute(null); // Execution also checks the gate.
                        Assert.IsTrue(vm.IsBusy);
                        Assert.IsTrue(vm.IsOptimizationRunning);
                        Assert.AreEqual(Enums.Memory.Optimization.Level.Deep, Settings.OptimizationLevel);
                        Assert.AreEqual(0, _desktop.StartupCalls);
                        Assert.AreEqual(0, _store.Replacements);
                    }
                    finally { release.Set(); }
                    Assert.IsTrue(RegressionTests.WaitUntil(() => vm.CanOptimize, 2000));
                    Pump();
                    Assert.IsTrue(vm.ResetSettingsToDefaultConfigurationCommand.CanExecute(null));
                    vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                    Assert.AreEqual(Enums.Memory.Optimization.Level.Standard, Settings.OptimizationLevel);
                }
            }
        }

        [Test]
        public void AReservedResetRejectsBackgroundAndReentrantOptimization()
        {
            var computer = new TestComputerService();
            using (var vm = Model(computer))
            {
                var attempted = false;
                _desktop.BeforeStartup = enabled =>
                {
                    Assert.IsFalse(vm.CanOptimize);
                    Assert.IsFalse(vm.ResetSettingsToDefaultConfigurationCommand.CanExecute(null));
                    var worker = new Thread(() => { vm.OptimizeCommand.Execute(null); attempted = true; }) { IsBackground = true };
                    worker.Start();
                    Assert.IsTrue(worker.Join(2000));
                    vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                };
                vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                Assert.IsTrue(attempted);
                Assert.AreEqual(0, computer.Calls);
                Assert.AreEqual(1, _store.Replacements);
                Assert.IsFalse(vm.IsBusy);
                Assert.IsTrue(vm.CanOptimize);
            }
        }

        [TestCase(true, false, false)]
        [TestCase(true, true, false)]
        [TestCase(false, false, false)]
        [TestCase(false, true, false)]
        [TestCase(true, false, true)]
        [TestCase(true, true, true)]
        [TestCase(false, false, true)]
        [TestCase(false, true, true)]
        public void DesktopSaveFailuresReconcileTheActualFlagAndKeepOtherDirtyEdits(bool startup, bool previous, bool partial)
        {
            var name = startup ? "RunOnStartup" : "CreateStartMenuShortcut";
            _store.Inner.Data.Values[name] = previous ? 1 : 0;
            Settings.Reload();
            if (startup) _desktop.Startup = previous; else _desktop.Shortcut = previous;
            var notifications = new TestNotificationService();
            using (var vm = Model(notifications: notifications))
            {
                _store.FailWrite = true;
                vm.FontSize = 24; // A pending unrelated edit must survive target-only recovery.
                _store.PartialDesktopFlag = partial;
                if (startup) vm.RunOnStartup = !previous; else vm.CreateStartMenuShortcut = !previous;
                var expected = partial ? !previous : previous;
                Assert.AreEqual(expected, startup ? vm.RunOnStartup : vm.CreateStartMenuShortcut);
                Assert.AreEqual(expected, startup ? _desktop.Startup : _desktop.Shortcut);
                Assert.AreEqual(expected ? 1 : 0, _store.Inner.Data.Values[name]);
                Assert.IsNotEmpty(notifications.LastMessage);
                Assert.AreEqual(24, vm.FontSize);
                Assert.AreEqual(24, Application.Current.Resources["FontSize"]);
                _store.FailWrite = false;
                Assert.IsTrue(Settings.Save());
                Assert.AreEqual(expected ? 1 : 0, _store.Inner.Data.Values[name]);
                Assert.AreEqual("24", _store.Inner.Data.Values["FontSize"]);
            }
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void ExternalDesktopFailuresNotifyAndRestoreThePreviousState(bool startup, bool afterEffect)
        {
            _desktop.FailStartupAt = startup ? 1 : 0;
            _desktop.FailShortcutAt = startup ? 0 : 1;
            _desktop.FailAfterEffect = afterEffect;
            var notifications = new TestNotificationService();
            using (var vm = Model(notifications: notifications))
            {
                if (startup) vm.RunOnStartup = true; else vm.CreateStartMenuShortcut = false;
                Assert.IsNotEmpty(notifications.LastMessage);
                Assert.IsFalse(vm.RunOnStartup);
                Assert.IsTrue(vm.CreateStartMenuShortcut);
                Assert.IsFalse(_desktop.Startup);
                Assert.IsTrue(_desktop.Shortcut);
                Assert.AreEqual(0, _store.Writes);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AnUnreadableRecoveryIsReportedAndTheFlagRemainsRetryable(bool startup)
        {
            _store.FailWrite = _store.PartialDesktopFlag = _store.FailRead = true;
            var error = Assert.Throws<AggregateException>(() =>
            {
                if (startup) DesktopSettings.ChangeStartup(true); else DesktopSettings.ChangeShortcut(false);
            });
            StringAssert.Contains("could not be read", error.Message);
            Assert.IsFalse(_desktop.Startup);
            Assert.IsTrue(_desktop.Shortcut);
            _store.FailWrite = _store.FailRead = false;
            Assert.IsTrue(Settings.Save());
            Assert.IsTrue(Settings.Reload());
            Assert.IsFalse(Settings.RunOnStartup);
            Assert.IsTrue(Settings.CreateStartMenuShortcut);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DesktopCompensationFailureRetainsTheOriginalAndRecoveryErrors(bool startup)
        {
            _store.FailWrite = true;
            _desktop.FailStartupAt = startup ? 2 : 0;
            _desktop.FailShortcutAt = startup ? 0 : 2;
            var error = Assert.Throws<AggregateException>(() =>
            {
                if (startup) DesktopSettings.ChangeStartup(true); else DesktopSettings.ChangeShortcut(false);
            });
            Assert.AreEqual(2, error.InnerExceptions.Count);
            StringAssert.Contains("recovery did not complete", error.Message);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SuccessfulDesktopChangesPersistTheRequestedState(bool startup)
        {
            using (var vm = Model())
            {
                if (startup) vm.RunOnStartup = true; else vm.CreateStartMenuShortcut = false;
                Assert.IsTrue(Settings.Reload());
                Assert.AreEqual(startup, Settings.RunOnStartup);
                Assert.AreEqual(startup, Settings.CreateStartMenuShortcut);
                Assert.AreEqual(Settings.RunOnStartup, _desktop.Startup);
                Assert.AreEqual(Settings.CreateStartMenuShortcut, _desktop.Shortcut);
            }
        }

        [Test]
        public void ShortcutDeletionPropagatesSharingFailureButAllowsAbsence()
        {
            var path = Path.Combine(Path.GetTempPath(), "wmc-delete-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(path, "safe scratch file");
            try
            {
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.Throws<IOException>(() => WindowsDesktopIntegration.DeleteShortcut(path));
                    Assert.IsTrue(File.Exists(path));
                }
                WindowsDesktopIntegration.DeleteShortcut(path);
                Assert.IsFalse(File.Exists(path));
                Assert.DoesNotThrow(() => WindowsDesktopIntegration.DeleteShortcut(path));
            }
            finally { File.Delete(path); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResetFailureSynchronizesStyledFontResourcesWithoutSavingAgain(bool partial)
        {
            _store.Inner.Data.Values["FontSize"] = "24";
            Settings.Reload();
            using (var vm = Model())
            {
                var control = new ComboBox();
                var host = new Window { Content = control };
                control.SetResourceReference(Control.FontSizeProperty, "FontSize");
                host.UpdateLayout();
                Pump();
                Assert.AreEqual(24, control.FontSize);
                _store.FailReplace = true;
                _store.PartialResetFont = partial;
                var writesBefore = _store.Writes;
                vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                Pump();
                host.UpdateLayout();
                var expected = partial ? 14 : 24;
                Assert.AreEqual(expected, vm.FontSize);
                Assert.AreEqual(expected, control.FontSize);
                Assert.AreEqual(expected, Application.Current.Resources["FontSize"]);
                Assert.AreEqual(writesBefore, _store.Writes);
                Assert.IsFalse(vm.IsBusy);
                Assert.IsTrue(vm.CanOptimize);
                Assert.IsTrue(vm.ResetSettingsToDefaultConfigurationCommand.CanExecute(null));
                host.Close();
            }
        }

        private static MainViewModel Model(TestComputerService computer = null, IHotkeyService hotkeys = null, TestNotificationService notifications = null)
        { return new MainViewModel(computer ?? new TestComputerService(), hotkeys ?? new TestHotkeyService(), notifications ?? new TestNotificationService(), false, () => false); }
        private static void SendHotkey(HotkeyService service, Hotkey key)
        {
            var msg = new MSG { message = Constants.Windows.Keyboard.WmHotkey, wParam = new IntPtr(key.GetHashCode()),
                lParam = new IntPtr(((int)KeyInterop.VirtualKeyFromKey(key.Key) << 16) | (int)key.Modifiers) };
            typeof(HotkeyService).GetMethod("OnThreadPreprocessMessage", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(service, new object[] { msg, false });
        }
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    internal sealed class FinalHotkeyApi : IHotkeyApi
    {
        internal bool FailUnregister;
        public bool Register(Hotkey key) { return true; }
        public bool Unregister(Hotkey key) { return !FailUnregister; }
    }
    internal sealed class FinalSettingsStore : ISettingsStore
    {
        internal readonly MemorySettingsStore Inner = new MemorySettingsStore();
        internal bool FailWrite, PartialDesktopFlag, FailRead, FailReplace, PartialResetFont;
        internal int Writes, Replacements;
        public SettingsData Read() { if (FailRead) throw new IOException("injected read failure"); return Inner.Read(); }
        public void Write(IDictionary<string, object> changes, string[] additions, string[] removals)
        {
            Writes++;
            if (FailWrite)
            {
                if (PartialDesktopFlag)
                    foreach (var name in new[] { "RunOnStartup", "CreateStartMenuShortcut" })
                        if (changes.ContainsKey(name)) Inner.Data.Values[name] = changes[name];
                throw new IOException("injected save failure");
            }
            Inner.Write(changes, additions, removals);
        }
        public void Replace(SettingsData replacement)
        {
            Replacements++;
            if (PartialResetFont) Inner.Data.Values["FontSize"] = replacement.Values["FontSize"];
            if (FailReplace) throw new IOException("injected reset failure");
            Inner.Replace(replacement);
        }
    }
    internal sealed class FinalDesktop : IDesktopIntegration
    {
        internal bool Startup, Shortcut = true, FailAfterEffect;
        internal int StartupCalls, ShortcutCalls, FailStartupAt, FailShortcutAt;
        internal Action<bool> BeforeStartup;
        public bool SetStartup(bool enabled)
        {
            StartupCalls++;
            if (BeforeStartup != null) BeforeStartup(enabled);
            var fail = StartupCalls == FailStartupAt;
            if (!fail || FailAfterEffect) Startup = enabled;
            return !fail;
        }
        public void SetShortcut(bool enabled)
        {
            ShortcutCalls++;
            var fail = ShortcutCalls == FailShortcutAt;
            if (!fail || FailAfterEffect) Shortcut = enabled;
            if (fail) throw new IOException("injected shortcut failure");
        }
    }
}
