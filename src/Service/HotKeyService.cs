using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    internal interface IHotkeyApi
    {
        bool Register(Hotkey key);
        bool Unregister(Hotkey key);
    }

    internal sealed class WindowsHotkeyApi : IHotkeyApi
    {
        public bool Register(Hotkey key)
        {
            return NativeMethods.RegisterHotKey(IntPtr.Zero, key.GetHashCode(), (uint)key.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key.Key));
        }
        public bool Unregister(Hotkey key)
        {
            var success = NativeMethods.UnregisterHotKey(IntPtr.Zero, key.GetHashCode());
            return success || Marshal.GetLastWin32Error() == 1419; // ERROR_HOTKEY_NOT_REGISTERED
        }
    }

    /// <summary>Owns registration, removal and message handling on one dispatcher thread.</summary>
    public class HotkeyService : IHotkeyService
    {
        private readonly bool _isSupported = Environment.OSVersion.Version.Major >= 6;
        private readonly Dictionary<Hotkey, Action> _registered = new Dictionary<Hotkey, Action>();
        private readonly Dispatcher _dispatcher;
        private readonly IHotkeyApi _api;
        private bool _disposed;

        /// <summary>Creates the hotkey manager on its owning dispatcher.</summary>
        public HotkeyService() : this(new WindowsHotkeyApi()) { }
        internal HotkeyService(IHotkeyApi api)
        {
            _api = api;
            _dispatcher = Dispatcher.CurrentDispatcher;
            Keys = Enum.GetValues(typeof(Key)).Cast<Key>()
                .Where(key => Regex.IsMatch(key.ToString(), "^([A-Z]|F([1-9]|1[01]))$", RegexOptions.CultureInvariant)).ToList();
            Modifiers = new Dictionary<ModifierKeys, string>
            {
                { ModifierKeys.Control | ModifierKeys.Alt, "CTRL + ALT" },
                { ModifierKeys.Control | ModifierKeys.Shift, "CTRL + SHIFT" },
                { ModifierKeys.Alt | ModifierKeys.Shift, "SHIFT + ALT" }
            };
            if (_isSupported) ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;
        }

        /// <summary>Supported keys, excluding F12 reserved for the debugger.</summary>
        public List<Key> Keys { get; private set; }
        /// <summary>Supported modifier combinations.</summary>
        public Dictionary<ModifierKeys, string> Modifiers { get; private set; }

        private T OnOwner<T>(Func<T> action, T fallback)
        {
            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return fallback;
            try { return _dispatcher.CheckAccess() ? action() : (T)_dispatcher.Invoke(action); }
            catch (InvalidOperationException) { return fallback; }
        }

        /// <summary>Registers on the message-loop thread and records only successful registrations.</summary>
        public bool Register(Hotkey hotkey, Action action)
        {
            if (!_isSupported || hotkey == null || action == null || hotkey.Key == Key.F12) return false;
            return OnOwner(() =>
            {
                if (_disposed) return false;
                if (_registered.ContainsKey(hotkey) && !UnregisterCore(hotkey)) return false;
                if (!_api.Register(hotkey)) return false;
                _registered[hotkey] = action;
                return true;
            }, false);
        }

        /// <summary>Removes the registration only when Windows has released it.</summary>
        public bool Unregister(Hotkey hotkey)
        {
            if (!_isSupported || hotkey == null) return false;
            return OnOwner(() => UnregisterCore(hotkey), false);
        }

        private bool UnregisterCore(Hotkey key)
        {
            if (!_registered.ContainsKey(key)) return true;
            if (!_api.Unregister(key)) return false;
            _registered.Remove(key);
            return true;
        }

        private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
        {
            if (_disposed || msg.message != Constants.Windows.Keyboard.WmHotkey) return;
            var hotkey = new Hotkey((ModifierKeys)((int)msg.lParam & 0xFFFF), KeyInterop.KeyFromVirtualKey(((int)msg.lParam >> 16) & 0xFFFF));
            Action action;
            if (msg.wParam.ToInt64() == hotkey.GetHashCode() && _registered.TryGetValue(hotkey, out action))
            {
                handled = true;
                try { action(); } catch (Exception error) { Logger.Error(error); }
            }
        }

        /// <summary>Releases registrations on their owner thread.</summary>
        public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }
        /// <summary>Releases resources once.</summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!disposing) return;
            OnOwner(() =>
            {
                if (_disposed) return true;
                foreach (var key in _registered.Keys.ToArray()) UnregisterCore(key);
                ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
                _disposed = true;
                return true;
            }, false);
        }
    }
}
