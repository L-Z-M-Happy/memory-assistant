using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WinMemoryCleaner
{
    internal static class ProtectedFiles
    {
        private static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier SystemAccount = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private const FileSystemRights WriteRights = FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        internal static void RejectReparsePoints(string path)
        {
            var current = Path.GetFullPath(path);
            while (!string.IsNullOrEmpty(current))
            {
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Reparse points are not permitted in a protected deployment path.");
                var parent = Path.GetDirectoryName(current);
                if (parent == current) break;
                current = parent;
            }
        }

        internal static void VerifyDirectory(string path)
        {
            RejectReparsePoints(path);
            VerifySecurity(Directory.GetAccessControl(path));
        }

        internal static void VerifySecurity(FileSystemSecurity security)
        {
            var owner = security.GetOwner(typeof(SecurityIdentifier));
            if (!Administrators.Equals(owner) && !SystemAccount.Equals(owner))
                throw new UnauthorizedAccessException("The deployment directory is not owned by Administrators or SYSTEM.");

            var hasAllowRule = false;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                hasAllowRule = true;
                if ((rule.FileSystemRights & WriteRights) != 0 && !Administrators.Equals(rule.IdentityReference) && !SystemAccount.Equals(rule.IdentityReference))
                    throw new UnauthorizedAccessException("The deployment directory permits an untrusted writer.");
            }

            if (!hasAllowRule)
                throw new UnauthorizedAccessException("The deployment directory has no explicit allow rules.");
        }

        internal static void VerifyFile(string path)
        {
            RejectReparsePoints(path);
            VerifySecurity(File.GetAccessControl(path));
        }

        internal static string EnsureDirectory(string parent, string name, bool readableByUsers)
        {
            if (name != Path.GetFileName(name) || name == "." || name == "..") throw new ArgumentException("Invalid directory name.", "name");
            var path = Path.Combine(Path.GetFullPath(parent), name);
            RejectReparsePoints(path);
            if (!Directory.Exists(path))
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                security.SetOwner(Administrators);
                var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(SystemAccount, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
                if (readableByUsers)
                    security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inheritance, PropagationFlags.None, AccessControlType.Allow));
                Directory.CreateDirectory(path, security);
            }
            VerifyDirectory(path);
            return path;
        }

        internal static void RestrictFile(string path, bool readableByUsers)
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(Administrators);
            security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(SystemAccount, FileSystemRights.FullControl, AccessControlType.Allow));
            if (readableByUsers)
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            File.SetAccessControl(path, security);
        }

    }
}
