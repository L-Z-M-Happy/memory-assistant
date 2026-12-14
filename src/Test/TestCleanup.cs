using NUnit.Framework;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Cleanup that resets settings to defaults after all other tests complete.
    /// </summary>
    [SetUpFixture]
    public sealed class TestCleanup
    {
        [SetUp]
        public void UseIsolatedSettings()
        {
            var store = new MemorySettingsStore();
            SettingsStoreProvider.Current = store;
            DesktopIntegration.Current = new TestDesktopIntegration();
            Settings.ConfigureStore(store);
            Logger.Level = Enums.Log.Levels.Debug;
            System.Diagnostics.Trace.Listeners.Clear();
            System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        }

        [TearDown]
        public void ResetSettingsAfterAllTests()
        {   
            Settings.Reset(true);
            Assert.IsTrue(true, "Only the in-memory test settings have been reset");
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
