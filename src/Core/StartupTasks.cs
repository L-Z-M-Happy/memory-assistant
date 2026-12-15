using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml;

namespace WinMemoryCleaner
{
    internal static class TaskSecurity
    {
        internal const string SecureSddl = "O:BAG:SYD:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;AU)";

        private static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier SystemAccount = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        private const int TaskWrite = 0x00000004;
        private const int Delete = 0x00010000;
        private const int WriteDac = 0x00040000;
        private const int WriteOwner = 0x00080000;
        private const int GenericAll = 0x10000000;
        private const int GenericWrite = 0x40000000;
        private const int WriteMask = TaskWrite | Delete | WriteDac | WriteOwner | GenericAll | GenericWrite;

        internal static bool IsTrusted(string sddl)
        {
            if (string.IsNullOrWhiteSpace(sddl))
                return false;

            try
            {
                var descriptor = new RawSecurityDescriptor(sddl);
                if (!IsTrustedSid(descriptor.Owner) || descriptor.DiscretionaryAcl == null)
                    return false;

                foreach (GenericAce ace in descriptor.DiscretionaryAcl)
                {
                    var known = ace as KnownAce;
                    if (known == null || !IsAllowAce(known.AceType) || IsTrustedSid(known.SecurityIdentifier))
                        continue;
                    if ((known.AccessMask & WriteMask) != 0)
                        return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsTrustedSid(SecurityIdentifier sid)
        {
            return sid != null && (Administrators.Equals(sid) || SystemAccount.Equals(sid) || TrustedInstaller.Equals(sid));
        }

        private static bool IsAllowAce(AceType type)
        {
            return type == AceType.AccessAllowed ||
                   type == AceType.AccessAllowedCompound ||
                   type == AceType.AccessAllowedObject ||
                   type == AceType.AccessAllowedCallback ||
                   type == AceType.AccessAllowedCallbackObject;
        }
    }

    internal sealed class StartupTask
    {
        internal readonly string Name, Xml, SecurityDescriptor;
        internal readonly bool Enabled;
        internal StartupTask(string name, string xml, bool enabled, string securityDescriptor)
        { Name = name; Xml = xml; Enabled = enabled; SecurityDescriptor = securityDescriptor; }
    }

    internal interface IStartupTaskStore
    {
        StartupTask Read(string name);
        void Register(StartupTask task);
        void Delete(string name);
    }

    // Compensating transaction: every attempted mutation is restorable, including failures after a write.
    internal static class StartupTasks
    {
        private static XmlDocument Document(StartupTask task)
        {
            var document = new XmlDocument { XmlResolver = null };
            document.LoadXml(task.Xml);
            return document;
        }

        private static XmlNamespaceManager Namespaces(XmlDocument document)
        {
            var result = new XmlNamespaceManager(document.NameTable);
            result.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            return result;
        }

        private static string Value(XmlDocument document, XmlNamespaceManager ns, string path)
        {
            var node = document.SelectSingleNode(path, ns);
            return node == null ? string.Empty : node.InnerText;
        }

        private static bool SameUser(string value, string sid, string account)
        { return value.Equals(sid, StringComparison.OrdinalIgnoreCase) || value.Equals(account, StringComparison.OrdinalIgnoreCase); }

        private static bool Owned(StartupTask task, string sid, string account)
        {
            if (task == null) return false;
            var doc = Document(task);
            return SameUser(Value(doc, Namespaces(doc), "/t:Task/t:Principals/t:Principal/t:UserId"), sid, account);
        }

        private static void RequireRestorable(StartupTask task)
        {
            if (task == null) return;
            var doc = Document(task);
            var ns = Namespaces(doc);
            if (doc.SelectNodes("/t:Task/t:Principals/t:Principal", ns).Count != 1 ||
                Value(doc, ns, "/t:Task/t:Principals/t:Principal/t:LogonType") != "InteractiveToken")
                throw new InvalidOperationException("The existing startup task cannot be restored without credentials; it was left unchanged.");
        }

        private static void Verify(StartupTask actual, string path, string sid, string account)
        {
            if (actual == null || !actual.Enabled) throw new InvalidOperationException("The registered startup task is missing or disabled.");
            var doc = Document(actual);
            var ns = Namespaces(doc);
            var principal = "/t:Task/t:Principals/t:Principal";
            var trigger = "/t:Task/t:Triggers/t:LogonTrigger";
            var action = "/t:Task/t:Actions/t:Exec";
            if (doc.SelectNodes("/t:Task/t:Principals/*", ns).Count != 1 ||
                !SameUser(Value(doc, ns, principal + "/t:UserId"), sid, account) ||
                Value(doc, ns, principal + "/t:LogonType") != "InteractiveToken" ||
                Value(doc, ns, principal + "/t:RunLevel") != "HighestAvailable" ||
                doc.SelectNodes("/t:Task/t:Triggers/*", ns).Count != 1 ||
                doc.SelectNodes(trigger, ns).Count != 1 ||
                !SameUser(Value(doc, ns, trigger + "/t:UserId"), sid, account) ||
                Value(doc, ns, trigger + "/t:Enabled").Equals("false", StringComparison.OrdinalIgnoreCase) ||
                doc.SelectNodes("/t:Task/t:Actions/*", ns).Count != 1 ||
                !Path.GetFullPath(Value(doc, ns, action + "/t:Command")).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(Value(doc, ns, action + "/t:Arguments")))
                throw new InvalidOperationException("The registered startup task does not match the requested configuration.");
        }

        private static T Operation<T>(string stage, Func<T> action)
        {
            try { return action(); }
            catch (Exception error) { throw new InvalidOperationException("Startup task operation failed: " + stage + ".", error); }
        }

        private static void Operation(string stage, Action action)
        {
            try { action(); }
            catch (Exception error) { throw new InvalidOperationException("Startup task operation failed: " + stage + ".", error); }
        }

        private static bool IsMissingOperation(Exception error)
        {
            while (error != null)
            {
                if (WindowsDesktopIntegration.MissingTask(error)) return true;
                error = error.InnerException;
            }
            return false;
        }

        private static void Register(IStartupTaskStore store, StartupTask replacement, StartupTask original)
        {
            try
            {
                Operation("registering task '" + replacement.Name + "'", () => store.Register(replacement));
            }
            catch (Exception error)
            {
                // A stale task-store entry can make an in-place update report file-not-found.
                // The original snapshot is retained so the outer transaction can restore it.
                if (original == null || !IsMissingOperation(error)) throw;
                Operation("removing stale task '" + replacement.Name + "' before recreation", () => store.Delete(replacement.Name));
                Operation("recreating task '" + replacement.Name + "'", () => store.Register(replacement));
            }
        }

        internal static void Apply(IStartupTaskStore store, bool enabled, string path, string sid, string account)
        {
            var name = Constants.App.Title + "-" + sid;
            var legacyName = Constants.App.Title;
            var original = Operation("reading task '" + name + "'", () => store.Read(name));
            var legacy = Operation("reading legacy task '" + legacyName + "'", () => store.Read(legacyName));
            if (original != null && !Owned(original, sid, account))
                throw new InvalidOperationException("The per-user startup task belongs to another identity.");
            if (!Owned(legacy, sid, account)) legacy = null;
            RequireRestorable(original);
            RequireRestorable(legacy);
            var touched = false;
            var legacyTouched = false;
            var originalMatches = false;
            var originalSecurityTrusted = original != null && TaskSecurity.IsTrusted(original.SecurityDescriptor);
            if (enabled && original != null)
            {
                try { Verify(original, path, sid, account); originalMatches = true; }
                catch (InvalidOperationException) { originalMatches = false; }
            }
            // A matching task with a user-writable descriptor is not a safe elevated task.
            if (originalMatches && !originalSecurityTrusted)
                originalMatches = false;
            try
            {
                if (enabled && !originalMatches)
                {
                    touched = true;
                    if (original != null && !originalSecurityTrusted)
                        Operation("removing untrusted task '" + name + "' before recreation", () => store.Delete(name));
                    Register(store, new StartupTask(name, WindowsDesktopIntegration.BuildTaskXml(path, sid, account), true,
                        originalSecurityTrusted ? original.SecurityDescriptor : TaskSecurity.SecureSddl), original);
                    var registered = Operation("reading task '" + name + "' after registration", () => store.Read(name));
                    Operation("verifying task '" + name + "'", () => Verify(registered, path, sid, account));
                }
                else if (!enabled && original != null)
                {
                    touched = true;
                    Operation("deleting task '" + name + "'", () => store.Delete(name));
                }
                if (legacy != null)
                {
                    legacyTouched = true;
                    Operation("deleting legacy task '" + legacyName + "'", () => store.Delete(legacyName));
                }
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                // Restore legacy first so an existing startup path is present before removing a new task.
                if (legacyTouched) Restore(store, legacyName, legacy, errors);
                if (touched) Restore(store, name, original, errors);
                if (errors.Count > 1) throw new AggregateException("Startup task change and recovery failed.", errors);
                throw;
            }
        }

        private static void Restore(IStartupTaskStore store, string name, StartupTask original, List<Exception> errors)
        {
            try
            {
                if (original == null) Operation("removing partial task '" + name + "'", () => store.Delete(name));
                else Operation("restoring task '" + name + "'", () => store.Register(original));
            }
            catch (Exception error) { errors.Add(error); }
        }
    }
}
