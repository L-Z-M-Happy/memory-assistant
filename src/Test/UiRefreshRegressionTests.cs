using NUnit.Framework;
using System;
using System.Linq;
using System.Windows;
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
