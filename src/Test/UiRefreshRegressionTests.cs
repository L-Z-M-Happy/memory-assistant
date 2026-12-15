using NUnit.Framework;
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

#pragma warning disable CS1591
#pragma warning disable CS3016
namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public sealed class UiRefreshRegressionTests
    {
        private Enums.Theme _originalTheme;

        [SetUp]
        public void SetUp()
        {
            Settings.ConfigureStore(new MemorySettingsStore());
            DesktopIntegration.Current = new TestDesktopIntegration();
            if (Application.Current == null) new Application();
            _originalTheme = ThemeManager.Theme;
        }

        [TearDown]
        public void TearDown()
        {
            ThemeManager.Theme = _originalTheme;
        }

        [Test]
        public void ColorBindingsReuseOneCollectionAndFrozenBrushes()
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                var brushes = vm.Brushes;
                Assert.AreSame(brushes, vm.Brushes);
                Assert.Greater(brushes.Count, 100);
                Assert.IsTrue(brushes.All(brush => brush.IsFrozen));
            }
        }

        [TestCase(Enums.Theme.Dark)]
        [TestCase(Enums.Theme.Light)]
        public void ThemeIncludesReadableAccentForeground(Enums.Theme theme)
        {
            ThemeManager.Theme = theme;
            var background = (SolidColorBrush)Application.Current.Resources["Accent"];
            var foreground = (SolidColorBrush)Application.Current.Resources["AccentForeground"];
            var light = Luminance(background.Color);
            var dark = Luminance(foreground.Color);
            var contrast = (Math.Max(light, dark) + 0.05) / (Math.Min(light, dark) + 0.05);
            Assert.GreaterOrEqual(contrast, 4.5, "Normal-size action text must remain readable.");
            Assert.IsTrue(background.IsFrozen);
            Assert.IsTrue(foreground.IsFrozen);
        }

        [Test]
        public void TrayMemoryIconSurvivesOptimizationWithAnUnchangedPercentage()
        {
            using (var notifyIcon = new System.Windows.Forms.NotifyIcon())
            using (var service = new NotificationService(notifyIcon))
            {
                var memory = new Memory(Mocker.CreateMemoryStatusEx(memoryLoad: 50));
                service.Update(memory, false);
                service.Update(memory, true);
                service.Update(memory, false);

                var memoryField = typeof(NotificationService).GetField("_memoryIcon", BindingFlags.Instance | BindingFlags.NonPublic);
                var rotationField = typeof(NotificationService).GetField("_rotationIcons", BindingFlags.Instance | BindingFlags.NonPublic);
                var memoryIcon = (System.Drawing.Icon)memoryField.GetValue(service);
                var rotationIcons = (System.Drawing.Icon[])rotationField.GetValue(service);

                Assert.IsNotNull(memoryIcon);
                Assert.IsFalse(rotationIcons.Contains(notifyIcon.Icon));
                Assert.DoesNotThrow(() => { using (var bitmap = memoryIcon.ToBitmap()) { } });
            }
        }

        [Test]
        public void OptimizationCleanupSurvivesAThrowingRunningListener()
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                var thrown = false;
                PropertyChangedEventHandler throwing = (sender, args) =>
                {
                    if (args.PropertyName == "IsOptimizationRunning" && !vm.IsOptimizationRunning && !thrown)
                    {
                        thrown = true;
                        throw new InvalidOperationException("injected worker cleanup failure");
                    }
                };
                vm.PropertyChanged += throwing;
                try
                {
                    vm.OptimizeCommand.Execute(null);
                    Assert.IsTrue(RegressionTests.WaitUntil(() => thrown && !vm.IsOptimizationRunning && !vm.IsBusy && vm.CanOptimize, 2000));
                }
                finally { vm.PropertyChanged -= throwing; }
            }
        }

        [Test]
        public void OptimizationSetupFailureReleasesTheLifecycleGate()
        {
            using (var vm = new MainViewModel(new TestComputerService(), new TestHotkeyService(), new TestNotificationService(), false))
            {
                PropertyChangedEventHandler throwing = (sender, args) =>
                {
                    if (args.PropertyName == "IsOptimizationRunning")
                        throw new InvalidOperationException("injected notification failure");
                };
                vm.PropertyChanged += throwing;
                try { Assert.DoesNotThrow(() => vm.OptimizeCommand.Execute(null)); }
                finally { vm.PropertyChanged -= throwing; }

                Assert.IsTrue(RegressionTests.WaitUntil(() => vm.CanOptimize, 1000));
                Assert.IsFalse(vm.IsOptimizationRunning);
                Assert.IsFalse(vm.IsBusy);
            }
        }

        [Test]
        public void CapitalizePreservesInternalCasing()
        {
            Assert.AreEqual("Startmenü-Verknüpfung erstellen", "Startmenü-Verknüpfung erstellen".Capitalize());
            Assert.AreEqual("Donasi Anda", "donasi Anda".Capitalize());
            Assert.AreEqual("Hallo. Welt", "hallo. welt".Capitalize());
        }

        [Test]
        public void ProtectedExecutableOnlyAcceptsProgramFilesDescendants()
        {
            Assert.IsTrue(ProtectedExecutable.IsUnder(@"C:\Program Files\MemoryAssistant\App.exe", @"C:\Program Files"));
            Assert.IsTrue(ProtectedExecutable.IsUnder(@"C:\Program Files (x86)\MemoryAssistant\App.exe", @"C:\Program Files (x86)"));
            Assert.IsFalse(ProtectedExecutable.IsUnder(@"C:\Program Files2\MemoryAssistant\App.exe", @"C:\Program Files"));
            Assert.IsFalse(ProtectedExecutable.IsUnder(@"C:\Users\Owner\Downloads\App.exe", @"C:\Program Files"));
        }

        [Test]
        public void ProtectedSecurityRejectsGenericAllAndAllowsCreatorOwner()
        {
            var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            var creatorOwner = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.CreatorOwnerSid, null);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetOwner(administrators);
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(administrators, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(creatorOwner, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            Assert.DoesNotThrow(() => ProtectedFiles.VerifySecurity(security));

            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(users, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            Assert.Throws<UnauthorizedAccessException>(() => ProtectedFiles.VerifySecurity(security));
        }

        [Test]
        public void ProtectedSecurityRejectsAnEmptyDacl()
        {
            var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetOwner(administrators);
            security.SetAccessRuleProtection(true, false);
            Assert.Throws<UnauthorizedAccessException>(() => ProtectedFiles.VerifySecurity(security));
        }

        [Test]
        public void MemoryArcGaugeKeepsItsGlowInsideTheLayoutBounds()
        {
            const int width = 70;
            const int height = 40;
            const int offset = 20;
            var gauge = new MemoryArcGauge
            {
                Width = width,
                Height = height,
                Value = 100,
                StrokeThickness = 5,
                TrackBrush = Brushes.Gray,
                IndicatorBrush = Brushes.DodgerBlue
            };
            var host = new Canvas { Width = 110, Height = 80, Background = Brushes.Transparent };
            Canvas.SetLeft(gauge, offset);
            Canvas.SetTop(gauge, offset);
            host.Children.Add(gauge);
            host.Measure(new Size(110, 80));
            host.Arrange(new Rect(0, 0, 110, 80));
            host.UpdateLayout();

            var bitmap = new RenderTargetBitmap(110, 80, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var pixels = new byte[110 * 80 * 4];
            bitmap.CopyPixels(pixels, 110 * 4, 0);

            for (var y = 0; y < 80; y++)
            for (var x = 0; x < 110; x++)
            {
                var alpha = pixels[(y * 110 + x) * 4 + 3];
                if (alpha == 0) continue;
                Assert.That(x >= offset && x < offset + width && y >= offset && y < offset + height,
                    "Gauge paint escaped its bounds at ({0}, {1}).", x, y);
            }
        }

        [Test]
        public void MemoryArcGaugeRendersAValueWithoutOverflowing()
        {
            var gauge = new MemoryArcGauge
            {
                Width = 92,
                Height = 56,
                Value = 140,
                TrackBrush = Brushes.Gray,
                IndicatorBrush = Brushes.DodgerBlue
            };
            gauge.Measure(new Size(92, 56));
            gauge.Arrange(new Rect(0, 0, 92, 56));
            gauge.UpdateLayout();
            var bitmap = new RenderTargetBitmap(92, 56, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(gauge);
            Assert.AreEqual(92, bitmap.PixelWidth);
            Assert.AreEqual(56, bitmap.PixelHeight);
        }

        [Test]
        public void TrayReadoutIsCircularEvenWhenLegacyNumericSettingIsOff()
        {
            Settings.TrayIconShowMemoryUsage = false;
            using (var notifyIcon = new System.Windows.Forms.NotifyIcon())
            using (var service = new NotificationService(notifyIcon))
            {
                service.Update(new Memory(Mocker.CreateMemoryStatusEx()));
                Assert.IsNotNull(notifyIcon.Icon);
                Assert.AreEqual(32, notifyIcon.Icon.Width);
            }
        }

        [Test]
        public void DisplayBrandPreservesExistingIntegrationIdentity()
        {
            Assert.AreEqual("内存助手", Constants.App.DisplayName);
            Assert.AreEqual("内存助手", Constants.App.ExecutableName);
            Assert.AreEqual("内存助手.exe", Constants.App.ExecutableFileName);
            Assert.AreEqual("内存助手.lnk", Constants.App.Shortcut);
            Assert.AreEqual("Windows Memory Cleaner.lnk", Constants.App.LegacyShortcut);
            Assert.AreEqual("WinMemoryCleaner", Constants.App.Name);
            Assert.AreEqual("Windows Memory Cleaner", Constants.App.Title);
        }

        [Test]
        public void ResourcePrefixesResolveBothThemesAndEnglish()
        {
            var resources = typeof(App).Assembly.GetManifestResourceNames();
            CollectionAssert.Contains(resources, Constants.App.ThemesResourcePath + "DarkTheme.json");
            CollectionAssert.Contains(resources, Constants.App.ThemesResourcePath + "LightTheme.json");
            CollectionAssert.Contains(resources, Constants.App.LocalizationResourcePath + "English.json");
        }

        private static double Luminance(Color color)
        { return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B); }

        private static double Channel(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}
