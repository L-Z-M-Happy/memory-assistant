using System;
using System.IO;
using System.Security.Cryptography;

namespace WinMemoryCleaner
{
    internal static class FileIntegrity
    {
        internal static string HashFile(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
    }
}
