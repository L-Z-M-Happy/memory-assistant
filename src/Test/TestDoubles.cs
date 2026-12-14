using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace WinMemoryCleaner.Test
{
    internal sealed class TestDesktopIntegration : IDesktopIntegration
    {
        internal int StartupCalls, ShortcutCalls;
        internal bool StartupResult = true;
        internal bool LastStartupEnabled, LastShortcutEnabled;
        public bool SetStartup(bool enabled) { StartupCalls++; LastStartupEnabled = enabled; return StartupResult; }
        public void SetShortcut(bool enabled) { ShortcutCalls++; LastShortcutEnabled = enabled; }
    }

    internal sealed class TestComputerService : IComputerService
    {
        internal Action OnOptimize;
        internal bool Fail;
        internal bool FailMemory;
        internal int Calls;
        internal Enums.Memory.Areas LastAreas;
        internal Enums.Memory.Optimization.Level? LastLevel;
        internal OperatingSystem SystemInfo = Mocker.CreateWindows10OS();
        public Memory Memory { get { return new Memory(Mocker.CreateMemoryStatusEx()); } }
        public OperatingSystem OperatingSystem { get { return SystemInfo; } }
        public bool TryGetMemory(out Memory memory) { memory = FailMemory ? null : Memory; return !FailMemory; }
        public OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Optimization.Level level)
        { LastLevel = level; return Optimize(reason, OptimizationPolicy.GetAreas(level, OperatingSystem)); }
        public event Action<byte, string> OnOptimizeProgressUpdate;
        public OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas)
        {
            System.Threading.Interlocked.Increment(ref Calls);
            LastAreas = areas;
            if (OnOptimize != null) OnOptimize();
            var result = new OptimizationResult();
            result.Add(new OptimizationAreaResult { Area = areas, Name = "test", Success = !Fail, Error = Fail ? "injected failure" : null });
            var progress = OnOptimizeProgressUpdate;
            if (progress != null) progress(1, "test");
            return result;
        }
    }

    internal sealed class TestHotkeyService : IHotkeyService
    {
        internal int Registrations, Unregistrations;
        internal bool RegisterResult = true;
        internal Action RegisteredAction;
        public List<Key> Keys { get { return new List<Key> { Key.A, Key.M, Key.F1 }; } }
        public Dictionary<ModifierKeys, string> Modifiers { get { return new Dictionary<ModifierKeys, string> { { ModifierKeys.Control | ModifierKeys.Shift, "CTRL + SHIFT" } }; } }
        public bool Register(Hotkey hotkey, Action action) { Registrations++; if (RegisterResult) RegisteredAction = action; return RegisterResult; }
        public bool Unregister(Hotkey hotkey) { Unregistrations++; return true; }
        public void Dispose() { }
    }

    internal sealed class TestNotificationService : INotificationService
    {
        internal string LastMessage;
        public void Initialize() { }
        public void Loading(bool running) { }
        public void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None) { LastMessage = message; }
        public void Update(Memory memory, bool isOptimizing = false) { }
        public void Dispose() { }
    }
}
