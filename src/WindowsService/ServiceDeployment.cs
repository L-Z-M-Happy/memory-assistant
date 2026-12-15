using System;
using System.IO;
using System.Threading;

namespace WinMemoryCleaner
{
    internal static class ServiceDeployment
    {
        internal static string Deploy(string source)
        {
            var directory = ProtectedFiles.EnsureDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Constants.App.Name, true);
            var target = Path.Combine(directory, Constants.App.ExecutableFileName);
            if (File.Exists(target))
            {
                ProtectedFiles.VerifyFile(target);
                if (FileIntegrity.HashFile(source) == FileIntegrity.HashFile(target)) return target;
            }
            var staged = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                    ProtectedFiles.RestrictFile(staged, true);
                }
                ReplaceFile(staged, target);
                ProtectedFiles.VerifyFile(target);
                return target;
            }
            finally { Helper.DeleteFile(staged); }
        }

        internal static void ReplaceFile(string staged, string target, int attempts = 40)
        {
            if (attempts < 1) throw new ArgumentOutOfRangeException("attempts");
            // SCM can report Stopped just before the old process releases its mapped image.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(target)) File.Replace(staged, target, null);
                    else File.Move(staged, target);
                    return;
                }
                catch (IOException) { if (attempt + 1 >= attempts) throw; }
                catch (UnauthorizedAccessException) { if (attempt + 1 >= attempts) throw; }
                Thread.Sleep(250);
            }
        }
    }
}
