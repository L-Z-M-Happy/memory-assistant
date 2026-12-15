using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

#pragma warning disable CS1591
#pragma warning disable CS3016 // NUnit 2 parameterized attributes use object[]; not a public product API.
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class RegressionTests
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

        [TestCase(16L * 1024 * 1024 * 1024, 512L * 1024 * 1024, 3)]
        [TestCase(1024L * 1024, 1024L, 0)]
        [TestCase(1024L * 1024 * 1024, 1024L * 1024 * 1024, 100)]
        public void PercentageUsesBytesAcrossUnitBoundaries(long total, long used, int expected)
        {
            var stats = new MemoryStats(total - used, total);
            Assert.AreEqual(expected, stats.Used.Percentage);
            Assert.AreEqual(100 - expected, stats.Free.Percentage);
        }

        [TestCase(5, 1, true, false, false)]
        [TestCase(5, 2, true, false, false)]
        [TestCase(6, 1, true, false, false)]
        [TestCase(6, 2, true, true, false)]
        [TestCase(6, 3, true, true, true)]
        [TestCase(10, 0, true, true, true)]
        public void OperatingSystemComparesMajorAndMinor(int major, int minor, bool xp, bool win8, bool win81)
        {
            var os = ComputerService.DetectOperatingSystem(new Version(major, minor), false);
            Assert.AreEqual(xp, os.IsWindowsXpOrGreater);
            Assert.AreEqual(win8, os.IsWindows8OrGreater);
            Assert.AreEqual(win81, os.IsWindows81OrGreater);
        }

        [Test]
        public void NativeStructuresMatchBothPointerWidths()
        {
            Assert.AreEqual(IntPtr.Size == 8 ? 24 : 12, Marshal.SizeOf(typeof(Structs.Windows.MemoryCombineInformationEx)));
            Assert.AreEqual(64, Marshal.SizeOf(typeof(Structs.Windows.SystemFileCacheInformation64)));
            Assert.AreEqual(new IntPtr(60), Marshal.OffsetOf(typeof(Structs.Windows.SystemFileCacheInformation64), "Flags"));
            Assert.AreEqual(36, Marshal.SizeOf(typeof(Structs.Windows.SystemFileCacheInformation32)));
        }

        [Test]
        public void PartiallyAssignedPrivilegeIsRejected()
        {
            var error = Assert.Throws<Win32Exception>(() => WindowsMemoryApi.CheckPrivilegeResult(true, 1300, "test"));
            Assert.AreEqual(1300, error.NativeErrorCode);
        }

        [Test]
        public void NativeStatusIsPreservedAndConvertedWithoutARealSystemCall()
        {
            var api = new WindowsMemoryApi((kind, buffer, length) => unchecked((int)0xC0000061));
            var error = Assert.Throws<Win32Exception>(() => api.SetSystemInformation(80, 2));
            Assert.AreEqual(1314, error.NativeErrorCode);
            StringAssert.Contains("C0000061", error.Message);
        }

        [Test]
        public void InvalidSettingDoesNotDiscardOtherValuesOrRewriteTheStore()
        {
            _store.Data.Values["AlwaysOnTop"] = "invalid boolean";
            _store.Data.Values["AutoOptimizationInterval"] = 12;
            Settings.Reload();
            Assert.IsFalse(Settings.AlwaysOnTop);
            Assert.AreEqual(12, Settings.AutoOptimizationInterval);
            Assert.AreEqual("invalid boolean", _store.Data.Values["AlwaysOnTop"]);
        }

        [Test]
        public void SavingOneValueDoesNotOverwriteAConcurrentWritersOtherValue()
        {
            _store.Write(new Dictionary<string, object> { { "AutoOptimizationInterval", 17 } }, new string[0], new string[0]);
            Settings.AlwaysOnTop = true;
            Settings.Save();
            Settings.Reload();
            Assert.AreEqual(17, Settings.AutoOptimizationInterval);
            Assert.IsTrue(Settings.AlwaysOnTop);
        }

        [Test]
        public void ExclusionDeltasMergeAndNamesRetainTheirIdentity()
        {
            _store.Write(new Dictionary<string, object>(), new[] { "Other App" }, new string[0]);
            Settings.ProcessExclusionList.Add("My App.EXE");
            Settings.Save();
            Settings.Reload();
            CollectionAssert.AreEquivalent(new[] { "My App.EXE", "Other App" }, Settings.GetProcessExclusions());
            Assert.AreEqual("IDLE.EXE", Settings.NormalizeProcessName("IDLE.EXE"));
            Assert.AreEqual("my.exe.helper.exe", Settings.NormalizeProcessName("my.exe.helper.exe"));
        }

        [Test]
        public void FailedAreasAreReturnedAndNoVolumeFailureIsSilentlySkipped()
        {
            var api = new RecordingMemoryApi { FailSet = true, FailVolume = true };
            var service = new ComputerService(api, Mocker.CreateWindows10OS());
            var result = service.Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.ModifiedFileCache);
            Assert.AreEqual(2, result.FailureCount);
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(1, api.VolumeCalls);
            Assert.AreEqual(1, api.ReleaseCalls);
        }

        [Test]
        public void CacheFlushUsesDocumentedApiWithoutBogusVolumeControlRequests()
        {
            var api = new RecordingMemoryApi();
            var result = new ComputerService(api, Mocker.CreateWindows10OS()).Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.SystemFileCache);
            Assert.IsTrue(result.Succeeded);
            Assert.IsTrue(api.DocumentedCacheApi);
            Assert.AreEqual(0, api.SetCalls);
        }

        [Test]
        public void AllMemoryOperationsAreActuallyDispatched()
        {
            var api = new RecordingMemoryApi();
            var service = new ComputerService(api, Mocker.CreateWindows10OS());
            var result = service.Optimize(Enums.Memory.Optimization.Reason.Manual, (Enums.Memory.Areas)223);
            Assert.AreEqual(7, result.SuccessCount);
            Assert.AreEqual(5, api.SetCalls);
            Assert.AreEqual(1, api.CacheCalls);
            Assert.AreEqual(1, api.VolumeCalls);
        }

        [Test]
        public void NoAreasDoesNotInvokeAnyNativeOperation()
        {
            var api = new RecordingMemoryApi();
            var result = new ComputerService(api).Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.None);
            Assert.AreEqual(0, result.Areas.Count);
            Assert.AreEqual(0, api.SetCalls + api.CacheCalls + api.VolumeCalls + api.ReleaseCalls);
        }

        [Test]
        public void EmptyVolumeEnumerationCannotClaimSuccess()
        {
            var api = new RecordingMemoryApi { NoVolumes = true };
            var result = new ComputerService(api, Mocker.CreateWindows10OS()).Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.ModifiedFileCache);
            Assert.AreEqual(1, result.FailureCount);
        }

        [Test]
        public void ResetReleasesTheOldHotkeyWithoutRegisteringADisabledDefault()
        {
            var hotkey = new TestHotkeyService();
            var desktop = (TestDesktopIntegration)DesktopIntegration.Current;
            using (var vm = new MainViewModel(new TestComputerService(), hotkey, new TestNotificationService(), false))
            {
                vm.UseHotkey = true;
                var before = hotkey.Registrations;
                vm.ResetSettingsToDefaultConfigurationCommand.Execute(null);
                Assert.IsFalse(vm.UseHotkey);
                Assert.AreEqual(before, hotkey.Registrations);
                Assert.AreEqual(1, hotkey.Unregistrations);
                Assert.AreEqual(1, desktop.StartupCalls);
                Assert.AreEqual(1, desktop.ShortcutCalls);
            }
        }

        [Test]
        public void FailedResumeMarksHotkeyInvalidAndReachesRetryCaller()
        {
            var hotkey = new TestHotkeyService();
            using (var vm = new MainViewModel(new TestComputerService(), hotkey, new TestNotificationService(), false))
            {
                vm.UseHotkey = true;
                hotkey.RegisterResult = false;
                Assert.Throws<InvalidOperationException>(() => vm.ReinitializeAfterHibernation());
                Assert.IsFalse(vm.IsOptimizationKeyValid);
            }
        }

        [Test]
        public void RepeatedCommandsCannotQueueASecondOptimization()
        {
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                var computer = new TestComputerService { OnOptimize = () => { entered.Set(); release.WaitOne(2000); } };
                using (var vm = new MainViewModel(computer, new TestHotkeyService(), new TestNotificationService(), false))
                {
                    vm.OptimizeCommand.Execute(null);
                    Assert.IsTrue(entered.WaitOne(1000));
                    vm.OptimizeCommand.Execute(null);
                    Assert.AreEqual(1, computer.Calls);
                    release.Set();
                    Assert.IsTrue(WaitUntil(() => !vm.IsOptimizationRunning, 2000));
                }
            }
        }

        [Test]
        public void FailedOptimizationHasFailureNotificationAndDoesNotClaimSuccess()
        {
            var notifications = new TestNotificationService();
            using (var vm = new MainViewModel(new TestComputerService { Fail = true }, new TestHotkeyService(), notifications, false))
            {
                vm.OptimizeCommand.Execute(null);
                Assert.IsTrue(WaitUntil(() => !vm.IsOptimizationRunning, 2000));
                Assert.IsFalse(vm.LastOptimizationSucceeded);
                StringAssert.Contains("injected failure", notifications.LastMessage);
            }
        }

        [Test]
        public void DisposeCancelsAndJoinsMonitorsWithoutTouchingDisposedTokens()
        {
            var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), true);
            var app = (Thread)typeof(MainViewModel).GetField("_appMonitor", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(vm);
            var computer = (Thread)typeof(MainViewModel).GetField("_computerMonitor", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(vm);
            vm.Dispose();
            Assert.IsTrue(app.Join(2000));
            Assert.IsTrue(computer.Join(2000));
            Assert.DoesNotThrow(vm.Dispose);
        }

        [Test]
        public void NumericTrayModeStopsAnExistingRotationTimer()
        {
            using (var icon = new System.Windows.Forms.NotifyIcon())
            using (var service = new NotificationService(icon))
            {
                Settings.TrayIconShowMemoryUsage = false;
                service.Update(new Memory(), true);
                Settings.TrayIconShowMemoryUsage = true;
                service.Update(new Memory(), false);
                Assert.IsNull(typeof(NotificationService).GetField("_rotationTimer", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(service));
            }
        }

        [Test]
        public void BackgroundTrayUpdateDoesNotWaitForTheUIWhileHoldingItsLock()
        {
            using (var icon = new System.Windows.Forms.NotifyIcon())
            using (var service = new NotificationService(icon))
            {
                var worker = new Thread(() => service.Update(new Memory(), true)) { IsBackground = true };
                worker.Start();
                var finished = worker.Join(1000);
                Pump();
                worker.Join(1000);
                Assert.IsTrue(finished, "The background caller must only post to the dispatcher.");
            }
        }

        [Test]
        public void HotkeysUseTheOwningDispatcherAndF12IsNotOffered()
        {
            var native = new RecordingHotkeyApi();
            using (var service = new HotkeyService(native))
            {
                var owner = Thread.CurrentThread.ManagedThreadId;
                Assert.IsFalse(service.Keys.Contains(Key.F12));
                var key = new Hotkey(ModifierKeys.Control | ModifierKeys.Shift, Key.M);
                bool success = false;
                var worker = new Thread(() => { success = service.Register(key, () => { }); service.Unregister(key); }) { IsBackground = true };
                worker.Start();
                var watch = Stopwatch.StartNew();
                while (worker.IsAlive && watch.ElapsedMilliseconds < 2000) { Pump(); Thread.Sleep(5); }
                Assert.IsTrue(worker.Join(500));
                Assert.IsTrue(success);
                Assert.AreEqual(owner, native.ThreadId);
            }
        }

        [Test]
        public void StartupXmlEscapesPathsAndUsesTheCurrentUserHighestInteractiveToken()
        {
            var xml = WindowsDesktopIntegration.BuildTaskXml(@"C:\A&B\Cleaner.exe", "S-1-5-21-test", "A&B");
            var document = new System.Xml.XmlDocument(); document.LoadXml(xml);
            var namespaces = new System.Xml.XmlNamespaceManager(document.NameTable);
            namespaces.AddNamespace("t", document.DocumentElement.NamespaceURI);
            Assert.AreEqual(@"C:\A&B\Cleaner.exe", document.SelectSingleNode("//t:Command", namespaces).InnerText);
            Assert.AreEqual("HighestAvailable", document.SelectSingleNode("//t:RunLevel", namespaces).InnerText);
            Assert.AreEqual("InteractiveToken", document.SelectSingleNode("//t:LogonType", namespaces).InnerText);
            Assert.AreEqual(2, document.SelectNodes("//t:UserId", namespaces).Count);
        }

        [Test]
        public void StartupFailureDoesNotPersistAFalseSuccess()
        {
            ((TestDesktopIntegration)DesktopIntegration.Current).StartupResult = false;
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                vm.RunOnStartup = true;
                Assert.IsFalse(Settings.RunOnStartup);
            }
        }

        [Test]
        public void TopmostCanBeTemporarilyChangedWithoutRemovingTheBinding()
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                var window = new Window();
                window.SetBinding(Window.TopmostProperty, new Binding("AlwaysOnTop") { Source = vm });
                window.SetCurrentValue(Window.TopmostProperty, true);
                window.SetCurrentValue(Window.TopmostProperty, Settings.AlwaysOnTop);
                Assert.IsTrue(BindingOperations.IsDataBound(window, Window.TopmostProperty));
                vm.AlwaysOnTop = true;
                Assert.IsTrue(window.Topmost);
            }
        }

        [Test]
        public void QuotedArgumentsRoundTripWithoutShellExpansion()
        {
            var expected = new[] { "program", "two words", "A&B|C", "%USERNAME%", "a\"b", @"C:\ending\", "" };
            int count;
            var pointer = CommandLineToArgvW(CommandLine.Join(expected), out count);
            try
            {
                var actual = Enumerable.Range(0, count).Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size))).ToArray();
                CollectionAssert.AreEqual(expected, actual);
            }
            finally { LocalFree(pointer); }
        }

        [Test]
        public void ServiceReloadsPersistedConfigurationAndRejectsOverlappingCallbacks()
        {
            _store.Data.Values["AutoOptimizationInterval"] = 0;
            var entered = new ManualResetEvent(false);
            var release = new ManualResetEvent(false);
            var computer = new TestComputerService { OnOptimize = () => { entered.Set(); release.WaitOne(2000); } };
            using (var service = new WinService(computer))
            {
                typeof(WinService).GetField("_lastAutoOptimizationByInterval", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(service, DateTimeOffset.Now.AddDays(-1));
                service.RunScheduledCheck();
                Assert.AreEqual(0, computer.Calls);
                _store.Data.Values["AutoOptimizationInterval"] = 1;
                var first = new Thread(service.RunScheduledCheck) { IsBackground = true };
                first.Start();
                Assert.IsTrue(entered.WaitOne(1000));
                service.RunScheduledCheck();
                Assert.AreEqual(1, computer.Calls);
                release.Set();
                Assert.IsTrue(first.Join(2000));
            }
            entered.Dispose(); release.Dispose();
        }

        [Test]
        public void ProtectedDeploymentsRejectEvenInheritOnlyUntrustedWriteRules()
        {
            var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetOwner(administrators);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(administrators, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(users, System.Security.AccessControl.FileSystemRights.ReadAndExecute, System.Security.AccessControl.AccessControlType.Allow));
            Assert.DoesNotThrow(() => ProtectedFiles.VerifySecurity(security));
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(users, System.Security.AccessControl.FileSystemRights.Write,
                System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.InheritOnly, System.Security.AccessControl.AccessControlType.Allow));
            Assert.Throws<UnauthorizedAccessException>(() => ProtectedFiles.VerifySecurity(security));
        }

        [Test]
        public void DisposingTheTrayServiceReleasesItsContextMenu()
        {
            using (var icon = new System.Windows.Forms.NotifyIcon())
            using (var notification = new NotificationService(icon))
            {
                notification.Initialize();
                var menu = icon.ContextMenuStrip;
                Assert.IsNotNull(menu);
                notification.Dispose();
                Assert.IsTrue(menu.IsDisposed);
            }
        }

        [Test]
        public void ReinitializingTheTrayDisposesItsOldMenu()
        {
            using (var icon = new System.Windows.Forms.NotifyIcon())
            using (var notification = new NotificationService(icon))
            {
                var previous = icon.ContextMenuStrip;
                notification.Initialize();
                Assert.IsTrue(previous.IsDisposed);
                Assert.AreNotSame(previous, icon.ContextMenuStrip);
            }
        }

        [Test]
        public void ProductionAssemblyDoesNotContainNUnitOrTests()
        {
            Assert.IsFalse(typeof(App).Assembly.GetReferencedAssemblies().Any(reference => reference.Name.StartsWith("nunit", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(typeof(App).Assembly.GetTypes().Any(type => type.Namespace == "WinMemoryCleaner.Test"));
        }

        [Test]
        public void UnsupportedSpecificLanguageFallsBackToAnAvailableParent()
        {
            _store.Data.Values["Language"] = "fr-CA";
            Settings.Reload();
            Assert.AreEqual("fr", Settings.Language);
        }

        [Test]
        public void LanguageDeserializationUsesTheTargetCultureForCasing()
        {
            var previous = Localizer.Language;
            try
            {
                Localizer.Language = new Language(new System.Globalization.CultureInfo("tr"));
                Localizer.Language = new Language(new System.Globalization.CultureInfo("en"));
                Assert.AreEqual("Invalid", Localizer.String.Invalid);
            }
            finally { Localizer.Language = previous; }
        }

        internal static bool WaitUntil(Func<bool> predicate, int timeout)
        {
            var watch = Stopwatch.StartNew();
            while (!predicate() && watch.ElapsedMilliseconds < timeout) Thread.Sleep(5);
            return predicate();
        }
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }

    internal sealed class RecordingHotkeyApi : IHotkeyApi
    {
        internal int ThreadId;
        public bool Register(Hotkey key) { ThreadId = Thread.CurrentThread.ManagedThreadId; return true; }
        public bool Unregister(Hotkey key) { ThreadId = Thread.CurrentThread.ManagedThreadId; return true; }
    }

    internal sealed class RecordingMemoryApi : IWindowsMemoryApi
    {
        internal bool FailSet, FailVolume, NoVolumes, DocumentedCacheApi;
        internal int SetCalls, CacheCalls, VolumeCalls, ReleaseCalls;
        public Structs.Windows.MemoryStatusEx ReadMemory() { return Mocker.CreateMemoryStatusEx(); }
        public void EnablePrivilege(string name) { }
        public void SetSystemInformation(int kind, object value) { SetCalls++; if (FailSet) throw new Win32Exception(1314); }
        public void FlushFileCache(bool documentedApiAvailable, bool is64Bit) { CacheCalls++; DocumentedCacheApi = documentedApiAvailable; }
        public IEnumerable<string> FixedVolumes { get { return NoVolumes ? new string[0] : new[] { @"C:\" }; } }
        public void FlushVolume(string volume) { VolumeCalls++; if (FailVolume) throw new Win32Exception(5); }
        public IEnumerable<Process> GetProcesses() { return new Process[0]; }
        public void EmptyWorkingSet(Process process) { }
        public void ReleaseSelfMemory() { ReleaseCalls++; }
    }
}
