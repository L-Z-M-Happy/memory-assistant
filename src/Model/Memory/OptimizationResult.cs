using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

#pragma warning disable CS1591
namespace WinMemoryCleaner
{
    public sealed class OptimizationAreaResult
    {
        public Enums.Memory.Areas Area { get; internal set; }
        public string Name { get; internal set; }
        public bool Success { get; internal set; }
        public string Error { get; internal set; }
        public TimeSpan Duration { get; internal set; }
    }

    public sealed class OptimizationResult
    {
        private readonly List<OptimizationAreaResult> _areas = new List<OptimizationAreaResult>();
        public ReadOnlyCollection<OptimizationAreaResult> Areas { get { return _areas.AsReadOnly(); } }
        public int SuccessCount { get { return _areas.Count(area => area.Success); } }
        public int FailureCount { get { return _areas.Count(area => !area.Success); } }
        public bool HasFailures { get { return FailureCount != 0; } }
        public bool Succeeded { get { return SuccessCount > 0 && !HasFailures; } }
        internal void Add(OptimizationAreaResult result) { _areas.Add(result); }
    }
}
