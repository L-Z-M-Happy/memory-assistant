namespace WinMemoryCleaner
{
    /// <summary>
    /// IMemoryService
    /// </summary>
    public interface IMemoryService
    {
        /// <summary>
        /// Gets the memory info (RAM)
        /// </summary>
        Memory Memory { get; }

        /// <summary>Attempts to obtain a fresh sample; a failed sample must not drive automatic optimization.</summary>
        bool TryGetMemory(out Memory memory);

        /// <summary>Optimizes the supported memory areas for a preset level.</summary>
        OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Optimization.Level level);

        /// <summary>
        /// Optimize the computer
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        OptimizationResult Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas);
    }
}
