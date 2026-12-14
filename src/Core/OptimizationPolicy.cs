using System;

#pragma warning disable CS1591
namespace WinMemoryCleaner
{
    public static class OptimizationPolicy
    {
        internal static Enums.Memory.Areas NormalizeAreas(Enums.Memory.Areas areas)
        {
            areas &= (Enums.Memory.Areas)255;
            if ((areas & Enums.Memory.Areas.StandbyList) != 0) areas &= ~Enums.Memory.Areas.StandbyListLowPriority;
            return areas;
        }

        internal static OptimizationSelection Capture(OperatingSystem system)
        {
            lock (Settings.SyncRoot)
            {
                var level = Settings.OptimizationLevel;
                var custom = Settings.UseCustomMemoryAreas;
                var areas = custom ? NormalizeAreas(Settings.CustomMemoryAreas) & SupportedAreas(system) : GetAreas(level, system);
                return new OptimizationSelection(level, custom, areas);
            }
        }

        public static Enums.Memory.Areas GetConfiguredAreas(OperatingSystem system) { return Capture(system).Areas; }

        public static Enums.Memory.Areas SupportedAreas(OperatingSystem system)
        {
            if (system == null) throw new ArgumentNullException("system");
            var areas = Enums.Memory.Areas.None;
            if (system.HasCombinedPageList) areas |= Enums.Memory.Areas.CombinedPageList;
            if (system.HasModifiedFileCache) areas |= Enums.Memory.Areas.ModifiedFileCache;
            if (system.HasModifiedPageList) areas |= Enums.Memory.Areas.ModifiedPageList;
            if (system.HasRegistryHive) areas |= Enums.Memory.Areas.RegistryCache;
            if (system.HasStandbyList) areas |= Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority;
            if (system.HasSystemFileCache) areas |= Enums.Memory.Areas.SystemFileCache;
            if (system.HasWorkingSet) areas |= Enums.Memory.Areas.WorkingSet;
            return areas;
        }

        public static Enums.Memory.Areas GetAreas(Enums.Memory.Optimization.Level level, OperatingSystem system)
        {
            if (!Enum.IsDefined(typeof(Enums.Memory.Optimization.Level), level)) throw new ArgumentOutOfRangeException("level");
            var light = Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.CombinedPageList;
            var standard = light | Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.SystemFileCache;
            var deep = (standard & ~Enums.Memory.Areas.StandbyListLowPriority) | Enums.Memory.Areas.StandbyList |
                Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.RegistryCache;
            var areas = (level == Enums.Memory.Optimization.Level.Light ? light :
                level == Enums.Memory.Optimization.Level.Standard ? standard : deep) & SupportedAreas(system);
            // XP/2003 do not have priority standby lists or page combining. Keep Light useful with one supported cache operation.
            if (areas == Enums.Memory.Areas.None && level == Enums.Memory.Optimization.Level.Light && system.HasSystemFileCache)
                areas = Enums.Memory.Areas.SystemFileCache;
            return areas;
        }
    }

    internal sealed class OptimizationSelection
    {
        internal readonly Enums.Memory.Optimization.Level Level;
        internal readonly bool Custom;
        internal readonly Enums.Memory.Areas Areas;
        internal OptimizationSelection(Enums.Memory.Optimization.Level level, bool custom, Enums.Memory.Areas areas)
        { Level = level; Custom = custom; Areas = areas; }

        internal OptimizationResult Execute(IComputerService service, Enums.Memory.Optimization.Reason reason)
        {
            if (Areas == Enums.Memory.Areas.None) return new OptimizationResult();
            return Custom ? service.Optimize(reason, Areas) : service.Optimize(reason, Level);
        }
    }
}
