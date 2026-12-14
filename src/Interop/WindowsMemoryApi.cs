using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace WinMemoryCleaner
{
    internal interface IWindowsMemoryApi
    {
        Structs.Windows.MemoryStatusEx ReadMemory();
        void EnablePrivilege(string name);
        void SetSystemInformation(int informationClass, object value);
        void FlushFileCache(bool documentedApiAvailable, bool is64Bit);
        IEnumerable<string> FixedVolumes { get; }
        void FlushVolume(string volume);
        IEnumerable<Process> GetProcesses();
        void EmptyWorkingSet(Process process);
        void ReleaseSelfMemory();
    }

    internal sealed class WindowsMemoryApi : IWindowsMemoryApi
    {
        private readonly Func<int, IntPtr, uint, int> _setSystemInformation;
        internal WindowsMemoryApi() : this(NativeMethods.NtSetSystemInformation) { }
        internal WindowsMemoryApi(Func<int, IntPtr, uint, int> setSystemInformation) { _setSystemInformation = setSystemInformation; }

        public Structs.Windows.MemoryStatusEx ReadMemory()
        {
            var status = new Structs.Windows.MemoryStatusEx();
            if (!NativeMethods.GlobalMemoryStatusEx(status))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return status;
        }

        public void EnablePrivilege(string name)
        {
            using (var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges))
            {
                var state = new Structs.Windows.TokenPrivileges { Count = 1, Attr = Constants.Windows.PrivilegeAttribute.Enabled };
                if (!NativeMethods.LookupPrivilegeValue(null, name, ref state.Luid))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var success = NativeMethods.AdjustTokenPrivileges(identity.Token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
                var error = Marshal.GetLastWin32Error();
                CheckPrivilegeResult(success, error, name);
            }
        }

        internal static void CheckPrivilegeResult(bool success, int error, string name)
        {
            if (!success || error != 0) throw new Win32Exception(error, name + ": " + new Win32Exception(error).Message);
        }

        public void SetSystemInformation(int informationClass, object value)
        {
            var handle = default(GCHandle);
            try
            {
                if (value != null)
                    handle = GCHandle.Alloc(value, GCHandleType.Pinned);
                var status = _setSystemInformation(informationClass,
                    value == null ? IntPtr.Zero : handle.AddrOfPinnedObject(),
                    value == null ? 0 : (uint)Marshal.SizeOf(value));
                if (status < 0)
                {
                    var error = (int)NativeMethods.RtlNtStatusToDosError(status);
                    throw new Win32Exception(error, string.Format(CultureInfo.InvariantCulture,
                        "NtSetSystemInformation({0}): NTSTATUS 0x{1:X8}; {2}", informationClass, status, new Win32Exception(error).Message));
                }
            }
            finally
            {
                if (handle.IsAllocated)
                    handle.Free();
            }
        }

        public void FlushFileCache(bool documentedApiAvailable, bool is64Bit)
        {
            if (documentedApiAvailable)
            {
                if (!NativeMethods.SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            else
            {
                object value = is64Bit
                    ? (object)new Structs.Windows.SystemFileCacheInformation64 { MinimumWorkingSet = -1, MaximumWorkingSet = -1 }
                    : new Structs.Windows.SystemFileCacheInformation32 { MinimumWorkingSet = -1, MaximumWorkingSet = -1 };
                SetSystemInformation(Constants.Windows.SystemInformationClass.SystemFileCacheInformation, value);
            }
        }

        public IEnumerable<string> FixedVolumes
        {
            get { return DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed).Select(drive => drive.Name).ToArray(); }
        }

        public void FlushVolume(string volume)
        {
            using (var handle = NativeMethods.CreateFile(@"\\.\" + volume.TrimEnd(':', '\\') + ":",
                0xC0000000, FileShare.Read | FileShare.Write, IntPtr.Zero, FileMode.Open,
                (int)FileAttributes.Normal, IntPtr.Zero))
            {
                if (handle.IsInvalid || !NativeMethods.FlushFileBuffers(handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        public IEnumerable<Process> GetProcesses() { return Process.GetProcesses(); }
        public void EmptyWorkingSet(Process process)
        {
            if (!NativeMethods.EmptyWorkingSet(process.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public void ReleaseSelfMemory() { App.ReleaseMemory(); }
    }
}
