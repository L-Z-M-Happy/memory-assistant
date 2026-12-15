using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Security policy for features that persist an elevated executable, such as scheduled startup and the LocalSystem service.
    /// </summary>
    internal static class ProtectedExecutable
    {
        internal static bool IsTrusted(string path)
        {
            try
            {
                Verify(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void Verify(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("An executable path is required.", "path");

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("The executable could not be found.", fullPath);

            if (!GetProtectedRoots().Any(root => IsUnder(fullPath, root)))
                throw new UnauthorizedAccessException("For security, run-on-startup and service operations only run from a protected Program Files installation.");

            var directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrWhiteSpace(directory))
                throw new UnauthorizedAccessException("The executable has no protected parent directory.");

            var matchedRoot = GetProtectedRoots()
                .Where(candidate => IsUnder(fullPath, candidate))
                .OrderByDescending(candidate => candidate.Length)
                .FirstOrDefault();
            if (string.IsNullOrWhiteSpace(matchedRoot))
                throw new UnauthorizedAccessException("The executable is not under a protected Program Files root.");

            // Verify the complete ancestor chain. A writable intermediate directory can
            // otherwise let an attacker replace the executable after this check.
            var normalizedRoot = matchedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var current = directory;
            while (!string.IsNullOrWhiteSpace(current))
            {
                ProtectedFiles.VerifyDirectory(current);
                if (current.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    break;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrWhiteSpace(parent) || parent == current)
                    break;
                current = parent;
            }

            ProtectedFiles.VerifyFile(fullPath);
        }

        internal static bool IsUnder(string path, string directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
                return false;

            var normalizedPath = Path.GetFullPath(path);
            var normalizedDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var prefix = normalizedDirectory + Path.DirectorySeparatorChar;
            return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static IEnumerable<string> GetProtectedRoots()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            return roots.Where(root => !string.IsNullOrWhiteSpace(root))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
