using Microsoft.Win32;
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Principal;
using System.Xml;
using System.Threading;

namespace WinMemoryCleaner
{
    internal interface IDesktopIntegration
    {
        bool SetStartup(bool enabled);
        void SetShortcut(bool enabled);
    }

    internal static class DesktopIntegration
    {
        internal static IDesktopIntegration Current = new WindowsDesktopIntegration();
    }

    internal sealed class WindowsDesktopIntegration : IDesktopIntegration
    {
        internal Exception LastStartupError { get; private set; }

        internal static string BuildTaskXml(string path, string sid, string author)
        {
            var document = new XmlDocument();
            document.LoadXml("<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><RegistrationInfo><Author/></RegistrationInfo><Triggers><LogonTrigger><Enabled>true</Enabled><UserId/></LogonTrigger></Triggers><Principals><Principal id=\"Author\"><UserId/><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals><Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings><Actions Context=\"Author\"><Exec><Command/></Exec></Actions></Task>");
            var namespaces = new XmlNamespaceManager(document.NameTable);
            namespaces.AddNamespace("t", document.DocumentElement.NamespaceURI);
            document.SelectSingleNode("//t:Author", namespaces).InnerText = author;
            document.SelectSingleNode("//t:Command", namespaces).InnerText = Path.GetFullPath(path);
            foreach (XmlNode node in document.SelectNodes("//t:UserId", namespaces)) node.InnerText = sid;
            return document.OuterXml;
        }

        private static object Invoke(object target, string method, params object[] args)
        {
            return target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);
        }

        internal static bool MissingTask(Exception error)
        {
            while (error != null)
            {
                if (error is FileNotFoundException || error is DirectoryNotFoundException)
                    return true;
                var native = error as COMException;
                if (native != null && native.ErrorCode == unchecked((int)0x80070002))
                    return true;
                error = error.InnerException;
            }
            return false;
        }

        private static object GetTask(object folder, string name)
        {
            try { return Invoke(folder, "GetTask", name); }
            catch (Exception error) { if (MissingTask(error)) return null; throw; }
        }

        private sealed class TaskStore : IStartupTaskStore, IDisposable
        {
            private object _scheduler, _folder;
            internal TaskStore()
            {
                try
                {
                    _scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                    Invoke(_scheduler, "Connect", Type.Missing, Type.Missing, Type.Missing, Type.Missing);
                    _folder = Invoke(_scheduler, "GetFolder", @"\");
                }
                catch (Exception error)
                {
                    Dispose();
                    throw new InvalidOperationException("Startup task operation failed: connecting to Task Scheduler.", error);
                }
            }
            private static object Property(object task, string name)
            { return task.GetType().InvokeMember(name, BindingFlags.GetProperty, null, task, null); }
            public StartupTask Read(string name)
            {
                var task = GetTask(_folder, name);
                if (task == null) return null;
                try
                {
                    return new StartupTask(name, (string)Property(task, "Xml"), (bool)Property(task, "Enabled"),
                        (string)Invoke(task, "GetSecurityDescriptor", 7));
                }
                finally { Marshal.FinalReleaseComObject(task); }
            }
            public void Register(StartupTask snapshot)
            {
                var doc = new XmlDocument { XmlResolver = null }; doc.LoadXml(snapshot.Xml);
                var ns = new XmlNamespaceManager(doc.NameTable); ns.AddNamespace("t", doc.DocumentElement.NamespaceURI);
                var user = doc.SelectSingleNode("/t:Task/t:Principals/t:Principal/t:UserId", ns).InnerText;
                // Preserve captured ACLs and never fire registration triggers during compensation.
                var flags = 6 | 0x20 | (snapshot.SecurityDescriptor == null ? 0 : 0x10);
                var task = Invoke(_folder, "RegisterTask", snapshot.Name, snapshot.Xml, flags, user, null, 3,
                    (object)snapshot.SecurityDescriptor ?? Type.Missing);
                if (task == null) throw new InvalidOperationException("Task Scheduler did not return the registered task.");
                try { task.GetType().InvokeMember("Enabled", BindingFlags.SetProperty, null, task, new object[] { snapshot.Enabled }); }
                finally { Marshal.FinalReleaseComObject(task); }
            }
            public void Delete(string name)
            {
                try { Invoke(_folder, "DeleteTask", name, 0); }
                catch (Exception error) { if (!MissingTask(error)) throw; }
            }
            public void Dispose()
            {
                if (_folder != null) { Marshal.FinalReleaseComObject(_folder); _folder = null; }
                if (_scheduler != null) { Marshal.FinalReleaseComObject(_scheduler); _scheduler = null; }
            }
        }

        public bool SetStartup(bool enabled)
        {
            LastStartupError = null;
            try
            {
                var taskSupported = Environment.OSVersion.Version.Major >= 6;

                // Portable copies may start from the user's Run key (with the normal UAC prompt
                // from the application manifest), but must never be the target of an elevated task.
                if (enabled && (!taskSupported || !ProtectedExecutable.IsTrusted(App.Path)))
                {
                    SetUserRunValue(true);
                    if (taskSupported)
                    {
                        try { ApplyScheduledTask(false); }
                        catch (Exception error) { Logger.Warning("Could not remove stale startup task: " + error.GetMessage()); }
                    }
                    return true;
                }

                // A HighestAvailable task must never point at a user-writable executable.
                if (enabled) ProtectedExecutable.Verify(App.Path);

                if (taskSupported)
                    ApplyScheduledTask(enabled);

                // Keep only one mechanism: clear any portable/legacy Run entry on the protected path.
                SetUserRunValue(false);
                return true;
            }
            catch (Exception error) { LastStartupError = error; Logger.Error(error); return false; }
        }

        private static void SetUserRunValue(bool enabled)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (run == null) throw new InvalidOperationException("Cannot open the startup registry key.");
                run.DeleteValue(Constants.App.Title, false);
                if (enabled)
                    run.SetValue(Constants.App.DisplayName, CommandLine.Quote(App.Path));
                else
                    run.DeleteValue(Constants.App.DisplayName, false);
            }
        }

        private static void ApplyScheduledTask(bool enabled)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var mutex = new Mutex(false, @"Global\WinMemoryCleaner.Startup." + identity.User.Value))
            {
                var acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(10000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new TimeoutException("Timed out waiting for startup task coordination.");
                    using (var store = new TaskStore()) StartupTasks.Apply(store, enabled, App.Path, identity.User.Value, identity.Name);
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }

        public void SetShortcut(bool enabled)
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            // A user-controlled Start Menu junction must not redirect an elevated write or delete.
            ProtectedFiles.RejectReparsePoints(programs);
            var path = Path.Combine(programs, Constants.App.Shortcut);
            var legacyPath = Path.Combine(programs, Constants.App.LegacyShortcut);
            if (!enabled) { DeleteShortcut(path); DeleteShortcut(legacyPath); return; }
            ProtectedFiles.RejectReparsePoints(path);
            ProtectedFiles.RejectReparsePoints(legacyPath);

            // Write to a random file in the same directory, then replace the directory entry.
            // IPersistFile.Save follows links, so never point it directly at the destination.
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var link = (ShellInterop.IShellLink)new ShellInterop.ShellLink();
            try
            {
                link.SetDescription(Constants.App.DisplayName);
                link.SetPath(App.Path);
                link.SetWorkingDirectory(Path.GetDirectoryName(App.Path));
                ((IPersistFile)link).Save(temporaryPath, false);
                ProtectedFiles.RejectReparsePoints(temporaryPath);
                ProtectedFiles.RejectReparsePoints(path);
                ReplaceShortcut(temporaryPath, path);
                DeleteShortcut(legacyPath);
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
            }
        }

        private static void ReplaceShortcut(string temporaryPath, string path)
        {
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to overwrite a shortcut that is a reparse point.");
                File.Replace(temporaryPath, path, null);
                return;
            }

            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException)
            {
                if (!File.Exists(path)) throw;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to overwrite a shortcut that is a reparse point.");
                File.Replace(temporaryPath, path, null);
            }
        }

        internal static void DeleteShortcut(string path)
        {
            ProtectedFiles.RejectReparsePoints(path);
            // File.Delete already succeeds when absent, but preserves access/sharing failures.
            File.Delete(path);
        }
    }
}
