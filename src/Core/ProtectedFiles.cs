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
        private static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        private static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
        // Include generic and individual write bits; enum FileSystemRights does not map GENERIC_ALL.
        private const int WriteRights = 0x00000002 | 0x00000004 | 0x00000010 | 0x00000040 | 0x00000100 |
            0x00010000 | 0x00040000 | 0x00080000 | 0x10000000 | 0x40000000;

        internal static void RejectReparsePoints(string path)
        {
            var current = Path.GetFullPath(path);
            while (!string.IsNullOrEmpty(current))
            {
                try
                {
                    // File.GetAttributes also inspects dangling links, unlike File.Exists.
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Reparse points are not permitted in a protected deployment path.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }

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
            if (!IsProtectedIdentity(owner))
                throw new UnauthorizedAccessException("The deployment directory is not owned by Administrators, SYSTEM, or TrustedInstaller.");

            var hasAllowRule = false;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                hasAllowRule = true;
                if (((int)rule.FileSystemRights & WriteRights) != 0 &&
                    !IsProtectedIdentity(rule.IdentityReference) &&
                    !CreatorOwner.Equals(rule.IdentityReference))
                    throw new UnauthorizedAccessException("The deployment directory permits an untrusted writer.");
            }

            if (!hasAllowRule)
                throw new UnauthorizedAccessException("The deployment directory has no explicit allow rules.");
        }

        private static bool IsProtectedIdentity(IdentityReference identity)
        {
            return Administrators.Equals(identity) || SystemAccount.Equals(identity) || TrustedInstaller.Equals(identity);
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
