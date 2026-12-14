using System;
using System.Linq;
using System.Text;

namespace WinMemoryCleaner
{
    internal static class CommandLine
    {
        // Windows CommandLineToArgvW/CRT quoting, without involving cmd.exe or expanding environment variables.
        internal static string Quote(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            if (value.IndexOf('\0') >= 0) throw new ArgumentException("Arguments cannot contain NUL.", "value");
            var result = new StringBuilder("\"");
            var slashes = 0;
            foreach (var character in value)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') result.Append('\\', slashes * 2 + 1);
                else result.Append('\\', slashes);
                slashes = 0;
                result.Append(character);
            }
            result.Append('\\', slashes * 2);
            return result.Append('"').ToString();
        }
        internal static string Join(params string[] values) { return string.Join(" ", values.Select(Quote)); }
    }
}
