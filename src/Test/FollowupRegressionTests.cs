using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

#pragma warning disable CS1591
#pragma warning disable CS3016
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class FollowupRegressionTests
    {
        private MemorySettingsStore _store;
        private const string Sid = "S-1-5-21-123-456-789-1001";
        private const string Account = @"TEST\Owner";
        private const string Executable = @"C:\Test\WinMemoryCleaner.exe";
        private static string Name { get { return Constants.App.Title + "-" + Sid; } }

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
        public void TearDown()
        {
            Settings.ConfigureStore(new MemorySettingsStore());
            DesktopIntegration.Current = new TestDesktopIntegration();
            Pump();
        }

        [Test]
        public void PendingCompletionCannotTouchANewerScheduledJob()
        {
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                var computer = new TestComputerService();
                computer.OnOptimize = () => { if (computer.Calls == 2) { entered.Set(); release.WaitOne(5000); } };
                using (var vm = new MainViewModel(computer, new TestHotkeyService(), new TestNotificationService(), false, () => false))
                {
                    var completions = new List<OptimizationCompletedEventArgs>();
                    vm.OnOptimizeCommandCompleted += (sender, completion) => completions.Add(completion);
                    vm.OptimizeCommand.Execute(null);
                    Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && vm.CanOptimize, 2000));
                    Assert.IsTrue(vm.LastOptimizationSucceeded);
                    computer.Fail = true;
                    Settings.AutoOptimizationInterval = 1;
                    typeof(MainViewModel).GetField("_lastAutoOptimizationByInterval", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(vm, DateTimeOffset.Now.AddDays(-1));
                    var scheduled = new Thread(vm.RunScheduledOptimizationCheck) { IsBackground = true };
                    scheduled.Start();
                    try
                    {
                        Assert.IsTrue(scheduled.Join(2000));
                        Assert.IsTrue(entered.WaitOne(2000));
                        Pump();
                        Assert.IsEmpty(completions, "The old callback must be dropped");
                        Assert.IsTrue(vm.IsBusy);
                        Assert.IsTrue(vm.IsOptimizationRunning);
                        Assert.IsFalse(vm.CanOptimize);
                    }
                    finally { release.Set(); }
                    Assert.IsTrue(RegressionTests.WaitUntil(() => vm.CanOptimize, 2000));
                    PumpUntil(() => completions.Count == 1);
                    Assert.AreEqual(2, completions[0].RequestId);
                    Assert.IsFalse(completions[0].Succeeded);
                    Assert.IsFalse(vm.IsBusy);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CompletionContainsItsOwnResultAndBlocksReentrantRequests(bool fail)
        {
            var computer = new TestComputerService { Fail = fail };
            using (var vm = new MainViewModel(computer, new TestHotkeyService(), new TestNotificationService(), false))
            {
                OptimizationCompletedEventArgs saved = null;
                vm.OnOptimizeCommandCompleted += (sender, completion) =>
                {
                    Assert.AreSame(vm, sender);
                    Assert.IsFalse(vm.CanOptimize);
                    vm.OptimizeCommand.Execute(null);
                    Assert.AreEqual(1, computer.Calls);
                    saved = completion;
                };
                vm.OptimizeCommand.Execute(null);
                Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && vm.CanOptimize, 2000));
                PumpUntil(() => saved != null);
                Assert.AreEqual(!fail, saved.Succeeded);
                Assert.AreEqual(1, saved.RequestId);
                Assert.IsTrue(vm.CanOptimize);
            }
        }

        [Test]
        public void DisposedModelDoesNotPublishAPendingCompletion()
        {
            var computer = new TestComputerService();
            var vm = new MainViewModel(computer, new TestHotkeyService(), new TestNotificationService(), false);
            var calls = 0;
            vm.OnOptimizeCommandCompleted += (sender, args) => calls++;
            vm.OptimizeCommand.Execute(null);
            Assert.IsTrue(RegressionTests.WaitUntil(() => computer.Calls == 1 && vm.CanOptimize, 2000));
            vm.Dispose();
            Pump();
            Assert.AreEqual(0, calls);
        }

        [Test]
        public void ResetReplacesUnseenExclusionsButOrdinarySaveStillMergesThem()
        {
            _store.Write(new Dictionary<string, object>(), new[] { "remote.exe" }, new string[0]);
            Settings.ProcessExclusionList.Add("local.exe");
            Assert.IsTrue(Settings.Save());
            CollectionAssert.AreEquivalent(new[] { "remote.exe", "local.exe" }, _store.Read().Exclusions);
            Settings.Reset(true);
            Assert.IsTrue(Settings.Reload());
            Assert.IsEmpty(Settings.GetProcessExclusions());
            Assert.AreEqual(Enums.Memory.Optimization.Level.Standard, Settings.OptimizationLevel);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedResetRecoversDesktopFromActualDurableState(bool partial)
        {
            var fault = ConfigureFaultStore();
            fault.Partial = partial;
            fault.Fail = true;
            var desktop = (TestDesktopIntegration)DesktopIntegration.Current;
            Assert.Throws<IOException>(() => ConfigurationReset.Apply(true));
            Assert.AreEqual(!partial, Settings.RunOnStartup);
            Assert.AreEqual(Settings.RunOnStartup, desktop.LastStartupEnabled);
            Assert.AreEqual(Settings.CreateStartMenuShortcut, desktop.LastShortcutEnabled);
            Assert.AreEqual(2, fault.Reads, "One initial read and exactly one recovery read");
            Assert.AreEqual(1, fault.Replacements);
            Assert.AreEqual(0, fault.Writes);
        }

        [Test]
        public void FailedResetRestoresSnapshotUntilCoordinatorReadsStorage()
        {
            var fault = ConfigureFaultStore();
            Settings.ProcessExclusionList.Add("unsaved.exe");
            fault.Partial = fault.Fail = true;
            Assert.Throws<IOException>(() => Settings.Reset(true));
            Assert.IsTrue(Settings.RunOnStartup);
            Assert.Contains("unsaved.exe", Settings.GetProcessExclusions());
            Assert.AreEqual(1, fault.Reads);
            Assert.IsNotNull(Settings.LastSaveError);
        }

        [Test]
        public void RecoveryReadFailureReportsUncertaintyAndUsesPriorDesktopFlags()
        {
            var fault = ConfigureFaultStore();
            fault.Partial = fault.Fail = fault.FailRecoveryRead = true;
            var error = Assert.Throws<AggregateException>(() => ConfigurationReset.Apply(true));
            Assert.AreEqual(2, error.InnerExceptions.Count);
            var desktop = (TestDesktopIntegration)DesktopIntegration.Current;
            Assert.IsTrue(desktop.LastStartupEnabled);
            Assert.IsFalse(desktop.LastShortcutEnabled);
        }

        [Test]
        public void FailedCompensationIsReportedInsteadOfSwallowed()
        {
            ConfigureFaultStore();
            ((TestDesktopIntegration)DesktopIntegration.Current).StartupResult = false;
            var error = Assert.Throws<AggregateException>(() => ConfigurationReset.Apply(true));
            Assert.AreEqual(2, error.InnerExceptions.Count);
        }

        [Test]
        public void InstallerTaskFailurePreventsRecommendationWrites()
        {
            var fault = ConfigureFaultStore();
            ((TestDesktopIntegration)DesktopIntegration.Current).StartupResult = false;
            Assert.Throws<AggregateException>(() => WinServiceInstaller.ConfigureServiceSettings());
            Assert.AreEqual(0, fault.Writes);
            Assert.AreEqual(0, fault.Replacements);
            Assert.AreEqual(0, Settings.AutoOptimizationInterval);
            Assert.IsTrue(Settings.RunOnStartup);
            Assert.IsTrue(Settings.ShowOptimizationNotifications);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InstallerSaveFailureReconcilesActualStartupState(bool partial)
        {
            var fault = ConfigureFaultStore();
            fault.Partial = partial;
            fault.Fail = true;
            Assert.Throws<IOException>(() => WinServiceInstaller.ConfigureServiceSettings());
            Assert.AreEqual(!partial, Settings.RunOnStartup);
            Assert.AreEqual(Settings.RunOnStartup, ((TestDesktopIntegration)DesktopIntegration.Current).LastStartupEnabled);
            Assert.AreEqual(1, fault.Writes);
            Assert.AreEqual(2, fault.Reads);
        }

        [Test]
        public void InstallerPreservesDisabledAutomaticOptimizationAfterSuccessfulTaskRemoval()
        {
            Settings.RunOnStartup = true;
            Settings.OptimizationLevel = Enums.Memory.Optimization.Level.Deep;
            Settings.SaveOrThrow();
            WinServiceInstaller.ConfigureServiceSettings();
            Assert.IsTrue(Settings.Reload());
            Assert.IsFalse(Settings.RunOnStartup);
            Assert.AreEqual(0, Settings.AutoOptimizationInterval);
            Assert.AreEqual(0, Settings.AutoOptimizationMemoryUsage);
            Assert.AreEqual(Enums.Memory.Optimization.Level.Deep, Settings.OptimizationLevel);
            Assert.IsFalse(Settings.ShowOptimizationNotifications);
        }

        [TestCase("80070002", true)]
        [TestCase("8004130F", false)]
        [TestCase("80070005", false)]
        [TestCase("8004130E", false)]
        public void TaskErrorClassificationPreservesRealSchedulerFailures(string code, bool missing)
        {
            var error = new COMException("injected", unchecked((int)uint.Parse(code, NumberStyles.HexNumber)));
            Assert.AreEqual(missing, WindowsDesktopIntegration.MissingTask(error));
            Assert.AreEqual(missing, WindowsDesktopIntegration.MissingTask(new TargetInvocationException(new TargetInvocationException(error))));
        }

        [Test]
        public void TaskStoreFileNotFoundIsClassifiedAsAMissingTask()
        {
            Assert.IsTrue(WindowsDesktopIntegration.MissingTask(new FileNotFoundException("injected")));
            Assert.IsTrue(WindowsDesktopIntegration.MissingTask(new TargetInvocationException(new FileNotFoundException("injected"))));
        }

        [TestCase(10.0)]
        [TestCase(14.0)]
        [TestCase(24.0)]
        [TestCase(72.0)]
        public void FontSliderRepresentsSavedCustomValuesWithoutCoercion(double size)
        {
            _store.Data.Values["FontSize"] = size.ToString(CultureInfo.InvariantCulture);
            Settings.Reload();
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                var slider = new Slider();
                slider.SetBinding(Slider.MinimumProperty, new Binding("FontSizeMinimum") { Source = vm });
                slider.SetBinding(Slider.MaximumProperty, new Binding("FontSizeMaximum") { Source = vm });
                slider.SetBinding(Slider.ValueProperty, new Binding("FontSize") { Source = vm, Mode = BindingMode.TwoWay });
                Pump();
                Assert.AreEqual(size, vm.FontSize);
                Assert.AreEqual(size, slider.Value);
                Assert.AreEqual(size, Convert.ToDouble(_store.Data.Values["FontSize"], CultureInfo.InvariantCulture));
                var minimum = vm.FontSizeMinimum;
                var maximum = vm.FontSizeMaximum;
                vm.FontSize = 14;
                Pump();
                Assert.AreEqual(minimum, vm.FontSizeMinimum);
                Assert.AreEqual(maximum, vm.FontSizeMaximum);
                BindingOperations.ClearAllBindings(slider);
            }
        }

        [Test]
        public void OptimizationHotkeyIsTheLastSettingsGridItemAndTogglesTheHotkey()
        {
            var hotkeys = new TestHotkeyService();
            using (var vm = new MainViewModel(new TestComputerService(), hotkeys, new TestNotificationService(), false))
            {
                var items = vm.SettingItems;
                Assert.AreEqual(10, items.Count);
                Assert.AreEqual(Localizer.String.OptimizationHotkey, items.Last().Name);
                Assert.IsFalse(items.Last().Value);

                items.Last().Value = true;

                Assert.IsTrue(vm.UseHotkey);
                Assert.AreEqual(1, hotkeys.Registrations);
                Assert.IsTrue(vm.SettingItems.Last().Value);
            }
        }

        [Test]
        public void OperatingSystemsWithoutHotkeyManagerOmitTheHotkeySetting()
        {
            var computer = new TestComputerService { SystemInfo = new OperatingSystem { IsWindowsXpOrGreater = true } };
            using (var vm = new MainViewModel(computer, new TestHotkeyService(), new TestNotificationService(), false))
            {
                var items = vm.SettingItems;
                Assert.AreEqual(9, items.Count);
                Assert.IsFalse(items.Any(item => item.Name == Localizer.String.OptimizationHotkey));
            }
        }

        [Test]
        public void SliderSizedSettingsCoalesceWritesAndFlushOnceOnDispose()
        {
            _store.WriteCount = 0;
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                Assert.AreEqual(0, _store.WriteCount, "Constructing the view model must not rewrite unchanged settings.");
                vm.AutoOptimizationInterval = 5;
                vm.AutoOptimizationInterval = 6;
                vm.AutoOptimizationInterval = 7;
                vm.AutoOptimizationMemoryUsage = 15;
                vm.AutoOptimizationMemoryUsage = 20;
                vm.FontSize = 16;
                vm.FontSize = 17;
                Assert.AreEqual(0, _store.WriteCount, "Dragging a slider must not persist on every tick.");
                Assert.AreEqual(7, Settings.AutoOptimizationInterval);
                Assert.AreEqual(20, Settings.AutoOptimizationMemoryUsage);
                Assert.AreEqual(17, Settings.FontSize);
            }

            Assert.AreEqual(1, _store.WriteCount, "Disposing the view model must flush the pending edits once.");
            Assert.AreEqual(7, Convert.ToInt32(_store.Data.Values["AutoOptimizationInterval"], CultureInfo.InvariantCulture));
            Assert.AreEqual(20, Convert.ToInt32(_store.Data.Values["AutoOptimizationMemoryUsage"], CultureInfo.InvariantCulture));
            Assert.AreEqual(17, Convert.ToDouble(_store.Data.Values["FontSize"], CultureInfo.InvariantCulture));
        }

        [Test]
        public void UnloadedSettingsNeverWriteDefaultsOverStoredConfiguration()
        {
            var baselineField = typeof(Settings).GetField("_baseline", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(baselineField);
            _store.Data.Values["AlwaysOnTop"] = 1;
            Settings.ConfigureStore(_store);
            Assert.IsTrue(Settings.Reload());
            try
            {
                baselineField.SetValue(null, null);
                _store.WriteCount = 0;
                Assert.IsFalse(Settings.Save());
                Assert.AreEqual(0, _store.WriteCount);
            }
            finally
            {
                Settings.ConfigureStore(new MemorySettingsStore());
                Settings.Reload();
            }
        }

        [TestCase(999.0, 72.0)]
        [TestCase(-1.0, 14.0)]
        [TestCase(double.NaN, 14.0)]
        public void FontResourcesUseValidatedValue(double input, double expected)
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                vm.FontSize = input;
                Assert.AreEqual(expected, vm.FontSize);
                Assert.AreEqual(expected, Application.Current.Resources["FontSize"]);
            }
        }

        [Test]
        public void MigrationVerifiesNewTaskBeforeDeletingLegacy()
        {
            var store = TaskStore(true, false);
            StartupTasks.Apply(store, true, Executable, Sid, Account);
            Assert.IsFalse(store.Tasks.ContainsKey(Constants.App.Title));
            Assert.IsTrue(store.Tasks[Name].Enabled);
            Assert.Less(store.Operations.IndexOf("read:" + Name, 2), store.Operations.IndexOf("delete:" + Constants.App.Title));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void FailedRegistrationRestoresBothOriginalTasks(bool existing, bool afterWrite)
        {
            var store = TaskStore(true, existing);
            var before = new Dictionary<string, StartupTask>(store.Tasks);
            store.FailOnce = "register:" + Name;
            store.FailAfterMutation = afterWrite;
            var error = Assert.Throws<InvalidOperationException>(() => StartupTasks.Apply(store, true, Executable, Sid, Account));
            Assert.IsInstanceOf(typeof(IOException), error.InnerException);
            AssertTasksEqual(before, store.Tasks);
            Assert.IsFalse(store.Operations.Contains("delete:" + Constants.App.Title));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LegacyDeletionFailureCompensatesEnableAndDisable(bool enabled)
        {
            var store = TaskStore(true, true);
            var before = new Dictionary<string, StartupTask>(store.Tasks);
            store.FailOnce = "delete:" + Constants.App.Title;
            store.FailAfterMutation = true;
            var error = Assert.Throws<InvalidOperationException>(() => StartupTasks.Apply(store, enabled, Executable, Sid, Account));
            Assert.IsInstanceOf(typeof(IOException), error.InnerException);
            AssertTasksEqual(before, store.Tasks);
        }

        [TestCase("command")]
        [TestCase("principal")]
        [TestCase("trigger")]
        [TestCase("disabled")]
        [TestCase("argument")]
        public void ReplacementVerificationFailureKeepsLegacyTask(string corruption)
        {
            var store = TaskStore(true, false);
            var legacy = store.Tasks[Constants.App.Title];
            store.Corruption = corruption;
            Assert.Throws<InvalidOperationException>(() => StartupTasks.Apply(store, true, Executable, Sid, Account));
            Assert.AreSame(legacy, store.Tasks[Constants.App.Title]);
            Assert.IsFalse(store.Tasks.ContainsKey(Name));
            Assert.IsFalse(store.Operations.Contains("delete:" + Constants.App.Title));
        }

        [Test]
        public void RollbackFailureRetainsBothErrors()
        {
            var store = TaskStore(true, false);
            store.FailOnce = "delete:" + Constants.App.Title;
            store.AlwaysFail = "delete:" + Name;
            var error = Assert.Throws<AggregateException>(() => StartupTasks.Apply(store, true, Executable, Sid, Account));
            Assert.AreEqual(2, error.InnerExceptions.Count);
            Assert.IsTrue(store.Tasks.ContainsKey(Constants.App.Title));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ForeignLegacyTaskIsNeverChanged(bool enabled)
        {
            var store = TaskStore(true, false);
            var foreign = new StartupTask(Constants.App.Title, WindowsDesktopIntegration.BuildTaskXml(Executable, "S-1-5-21-999", "Other"), true, "foreign ACL");
            store.Tasks[Constants.App.Title] = foreign;
            StartupTasks.Apply(store, enabled, Executable, Sid, Account);
            Assert.AreSame(foreign, store.Tasks[Constants.App.Title]);
            Assert.IsFalse(store.Operations.Contains("delete:" + Constants.App.Title));
        }

        [Test]
        public void ForeignCanonicalTaskIsNeverOverwritten()
        {
            var store = TaskStore(true, false);
            store.Tasks[Name] = new StartupTask(Name, WindowsDesktopIntegration.BuildTaskXml(Executable, "Other", "Other"), true, "foreign");
            Assert.Throws<InvalidOperationException>(() => StartupTasks.Apply(store, true, Executable, Sid, Account));
            Assert.IsTrue(store.Operations.All(operation => operation.StartsWith("read:")));
        }

        [TestCase("Password")]
        [TestCase("S4U")]
        [TestCase("ServiceAccount")]
        public void CredentialDependentLegacyTaskIsLeftUntouched(string type)
        {
            var store = TaskStore(true, false);
            var old = store.Tasks[Constants.App.Title];
            store.Tasks[old.Name] = new StartupTask(old.Name, old.Xml.Replace("InteractiveToken", type), old.Enabled, old.SecurityDescriptor);
            Assert.Throws<InvalidOperationException>(() => StartupTasks.Apply(store, true, Executable, Sid, Account));
            Assert.IsTrue(store.Operations.All(operation => operation.StartsWith("read:")));
        }

        [Test]
        public void DisableRemovesOnlyOwnedTasksAndEnablePreservesCanonicalAcl()
        {
            var store = TaskStore(true, true);
            var acl = store.Tasks[Name].SecurityDescriptor;
            StartupTasks.Apply(store, true, Executable, Sid, Account);
            Assert.AreEqual(acl, store.Tasks[Name].SecurityDescriptor);
            Assert.IsTrue(store.Tasks[Name].Enabled);
            StartupTasks.Apply(store, false, Executable, Sid, Account);
            Assert.IsEmpty(store.Tasks);
        }

        [Test]
        public void MatchingTaskWithAUserWritableDescriptorIsRecreatedWithSecureAcl()
        {
            var store = TaskStore(false, true);
            store.Tasks[Name] = new StartupTask(Name, WindowsDesktopIntegration.BuildTaskXml(Executable, Sid, Account), true,
                "D:(A;;FA;;;BU)");

            StartupTasks.Apply(store, true, Executable, Sid, Account);

            Assert.AreEqual(TaskSecurity.SecureSddl, store.Tasks[Name].SecurityDescriptor);
            Assert.IsTrue(store.Operations.Contains("delete:" + Name));
        }

        [Test]
        public void TaskSecurityAcceptsTheFixedAclAndRejectsUserWritableAcls()
        {
            Assert.IsTrue(TaskSecurity.IsTrusted(TaskSecurity.SecureSddl));
            Assert.IsFalse(TaskSecurity.IsTrusted("D:(A;;FA;;;BU)"));
            Assert.IsFalse(TaskSecurity.IsTrusted(null));
            Assert.IsFalse(TaskSecurity.IsTrusted("not a security descriptor"));
        }

        private FaultSettingsStore ConfigureFaultStore()
        {
            var fault = new FaultSettingsStore();
            fault.Inner.Data.Values["RunOnStartup"] = 1;
            fault.Inner.Data.Values["CreateStartMenuShortcut"] = 0;
            Settings.ConfigureStore(fault);
            return fault;
        }

        private static FakeStartupTaskStore TaskStore(bool legacy, bool existing)
        {
            var store = new FakeStartupTaskStore();
            if (legacy) store.Tasks[Constants.App.Title] = new StartupTask(Constants.App.Title,
                WindowsDesktopIntegration.BuildTaskXml(@"C:\Old\Old.exe", Sid, Account), false, "legacy ACL");
            if (existing) store.Tasks[Name] = new StartupTask(Name,
                WindowsDesktopIntegration.BuildTaskXml(@"C:\Old\Canonical.exe", Sid, Account), false, TaskSecurity.SecureSddl);
            return store;
        }

        private static void AssertTasksEqual(IDictionary<string, StartupTask> expected, IDictionary<string, StartupTask> actual)
        {
            CollectionAssert.AreEquivalent(expected.Keys, actual.Keys);
            foreach (var item in expected)
            {
                Assert.AreEqual(item.Value.Xml, actual[item.Key].Xml);
                Assert.AreEqual(item.Value.Enabled, actual[item.Key].Enabled);
                Assert.AreEqual(item.Value.SecurityDescriptor, actual[item.Key].SecurityDescriptor);
            }
        }

        private static void PumpUntil(Func<bool> predicate)
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            do { Pump(); if (predicate()) return; Thread.Sleep(5); } while (DateTime.UtcNow < deadline);
            Assert.Fail("Expected dispatcher callback was not delivered");
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    internal sealed class FaultSettingsStore : ISettingsStore
    {
        internal readonly MemorySettingsStore Inner = new MemorySettingsStore();
        internal bool Fail, Partial, FailRecoveryRead;
        internal int Reads, Writes, Replacements;
        public SettingsData Read()
        {
            Reads++;
            if (FailRecoveryRead) throw new IOException("injected read failure");
            return Inner.Read();
        }
        private void Attempt()
        {
            if (!Fail) return;
            if (Partial) Inner.Data.Values["RunOnStartup"] = 0;
            throw new IOException("injected persistence failure");
        }
        public void Write(IDictionary<string, object> changes, string[] additions, string[] removals)
        { Writes++; Attempt(); Inner.Write(changes, additions, removals); }
        public void Replace(SettingsData replacement) { Replacements++; Attempt(); Inner.Replace(replacement); }
    }

    internal sealed class FakeStartupTaskStore : IStartupTaskStore
    {
        internal readonly Dictionary<string, StartupTask> Tasks = new Dictionary<string, StartupTask>();
        internal readonly List<string> Operations = new List<string>();
        internal string FailOnce, AlwaysFail, Corruption;
        internal bool FailAfterMutation;
        public StartupTask Read(string name)
        {
            Operations.Add("read:" + name);
            StartupTask result;
            return Tasks.TryGetValue(name, out result) ? result : null;
        }
        private void Change(string operation, Action action)
        {
            Operations.Add(operation);
            var fail = operation == FailOnce || operation == AlwaysFail;
            if (operation == FailOnce) FailOnce = null;
            if (!fail || FailAfterMutation) action();
            if (fail) throw new IOException("injected " + operation);
        }
        public void Register(StartupTask task)
        {
            Change("register:" + task.Name, () =>
            {
                var xml = task.Xml;
                if (Corruption == "command") xml = xml.Replace("WinMemoryCleaner.exe", "Wrong.exe");
                if (Corruption == "principal") xml = xml.Replace("HighestAvailable", "LeastPrivilege");
                if (Corruption == "trigger") xml = xml.Replace("LogonTrigger", "BootTrigger");
                if (Corruption == "argument") xml = xml.Replace("</Exec>", "<Arguments>/Wrong</Arguments></Exec>");
                Tasks[task.Name] = new StartupTask(task.Name, xml, Corruption != "disabled" && task.Enabled, task.SecurityDescriptor);
            });
        }
        public void Delete(string name) { Change("delete:" + name, () => Tasks.Remove(name)); }
    }
}
