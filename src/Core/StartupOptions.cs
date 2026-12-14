using System;
using System.Linq;

namespace WinMemoryCleaner
{
    internal sealed class StartupOptions
    {
        internal Enums.StartupType Type = Enums.StartupType.App;
        internal Enums.Memory.Areas Areas;
        internal Enums.Memory.Optimization.Level? Level;

        internal static StartupOptions Parse(string[] arguments)
        {
            var result = new StartupOptions();
            foreach (var raw in arguments ?? new string[0])
            {
                var argument = (raw ?? string.Empty).Trim().TrimStart('-', '/');
                Enums.Memory.Optimization.Level level;
                var levelName = argument.StartsWith("Level:", StringComparison.OrdinalIgnoreCase) ? argument.Substring(6) : argument;
                if (Enum.GetNames(typeof(Enums.Memory.Optimization.Level)).Contains(levelName, StringComparer.OrdinalIgnoreCase) && Enum.TryParse(levelName, true, out level))
                {
                    if (result.Type != Enums.StartupType.App || result.Areas != Enums.Memory.Areas.None || result.Level != null)
                        throw new ArgumentException("Specify one optimization level, without service commands or memory-area overrides.");
                    result.Level = level;
                    continue;
                }
                Enums.Memory.Areas area;
                if (Enum.TryParse(argument, true, out area) && area.IsValid() && area != Enums.Memory.Areas.None && (area & ~(Enums.Memory.Areas)255) == 0)
                {
                    if (result.Type != Enums.StartupType.App || result.Level != null)
                        throw new ArgumentException("Memory-area overrides cannot be combined with a level or service command.");
                    result.Areas |= area;
                    continue;
                }
                Enums.StartupType type;
                if (argument.Equals(Constants.App.CommandLineArgument.Install, StringComparison.OrdinalIgnoreCase)) type = Enums.StartupType.Installation;
                else if (argument.Equals(Constants.App.CommandLineArgument.Uninstall, StringComparison.OrdinalIgnoreCase)) type = Enums.StartupType.Uninstallation;
                else if (argument.Equals(Constants.App.CommandLineArgument.Reset, StringComparison.OrdinalIgnoreCase)) type = Enums.StartupType.Reset;
                else if (argument.Equals(Constants.App.CommandLineArgument.Service, StringComparison.OrdinalIgnoreCase)) type = Enums.StartupType.Service;
                else throw new ArgumentException("Unknown command-line argument: " + raw);
                if (result.Type != Enums.StartupType.App || result.Level != null || result.Areas != Enums.Memory.Areas.None)
                    throw new ArgumentException("Service and reset commands must be used separately.");
                result.Type = type;
            }
            if (result.Level != null || result.Areas != Enums.Memory.Areas.None) result.Type = Enums.StartupType.Silent;
            return result;
        }
    }
}
