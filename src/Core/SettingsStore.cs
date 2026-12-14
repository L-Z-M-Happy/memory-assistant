using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WinMemoryCleaner
{
    internal static class SettingsStoreProvider
    {
        internal static ISettingsStore Current = new RegistrySettingsStore();
    }

    internal sealed class SettingsData
    {
        internal readonly Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.Ordinal);
        internal readonly SortedSet<string> Exclusions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    internal interface ISettingsStore
    {
        SettingsData Read();
        void Write(IDictionary<string, object> changes, string[] additions, string[] removals);
        void Replace(SettingsData replacement);
    }

    internal sealed class MemorySettingsStore : ISettingsStore
    {
        internal readonly SettingsData Data = new SettingsData();
        internal int WriteCount;
        public void Replace(SettingsData replacement)
        {
            lock (Data)
            {
                WriteCount++;
                foreach (var entry in replacement.Values) Data.Values[entry.Key] = entry.Value;
                Data.Exclusions.Clear();
                Data.Exclusions.UnionWith(replacement.Exclusions);
            }
        }
        public SettingsData Read()
        {
            lock (Data)
            {
                var result = new SettingsData();
                foreach (var entry in Data.Values) result.Values.Add(entry.Key, entry.Value);
                result.Exclusions.UnionWith(Data.Exclusions);
                return result;
            }
        }
        public void Write(IDictionary<string, object> changes, string[] additions, string[] removals)
        {
            lock (Data)
            {
                WriteCount++;
                foreach (var entry in changes) Data.Values[entry.Key] = entry.Value;
                Data.Exclusions.ExceptWith(removals);
                Data.Exclusions.UnionWith(additions);
            }
        }
    }

    internal sealed class RegistrySettingsStore : ISettingsStore
    {
        // These are Process.ProcessName values, not executable file names.
        private const string ExclusionValue = "ProcessExclusions";

        private static T Locked<T>(Func<T> action)
        {
            using (var mutex = new Mutex(false, @"Global\WinMemoryCleaner.Settings"))
            {
                var acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(10000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new TimeoutException("Timed out waiting for the settings store.");
                    return action();
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }

        public SettingsData Read() { return Locked(ReadUnlocked); }

        public void Replace(SettingsData replacement)
        {
            Locked(() =>
            {
                using (var key = Registry.LocalMachine.CreateSubKey(Constants.App.Registry.Key.Settings))
                {
                    if (key == null) throw new InvalidOperationException("Cannot open the settings registry key.");
                    foreach (var entry in replacement.Values) key.SetValue(entry.Key, entry.Value);
                    // An explicit empty multi-string also suppresses the legacy exclusion subkey fallback.
                    key.SetValue(ExclusionValue, replacement.Exclusions.ToArray(), RegistryValueKind.MultiString);
                }
                return true;
            });
        }

        private static SettingsData ReadUnlocked()
        {
            var data = new SettingsData();
            using (var key = Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings))
            {
                if (key != null)
                {
                    foreach (var name in key.GetValueNames()) data.Values[name] = key.GetValue(name);
                    var names = key.GetValue(ExclusionValue) as string[];
                    if (names != null)
                    {
                        data.Exclusions.UnionWith(names.Select(Settings.NormalizeProcessName).Where(name => !string.IsNullOrWhiteSpace(name)));
                        return data;
                    }
                }
            }
            using (var key = Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.ProcessExclusionList))
                if (key != null)
                    data.Exclusions.UnionWith(key.GetValueNames().Select(Settings.NormalizeProcessName).Where(name => !string.IsNullOrWhiteSpace(name)));
            return data;
        }

        public void Write(IDictionary<string, object> changes, string[] additions, string[] removals)
        {
            Locked(() =>
            {
                using (var key = Registry.LocalMachine.CreateSubKey(Constants.App.Registry.Key.Settings))
                {
                    if (key == null) throw new InvalidOperationException("Cannot open the settings registry key.");
                    foreach (var entry in changes) key.SetValue(entry.Key, entry.Value);
                    if (additions.Length != 0 || removals.Length != 0)
                    {
                        var current = ReadUnlocked().Exclusions;
                        current.ExceptWith(removals);
                        current.UnionWith(additions);
                        key.SetValue(ExclusionValue, current.ToArray(), RegistryValueKind.MultiString);
                    }
                }
                return true;
            });
        }
    }
}
