using System;

namespace WinMemoryCleaner
{
    /// <summary>An immutable completion result for one accepted optimization request.</summary>
    public sealed class OptimizationCompletedEventArgs : EventArgs
    {
        internal OptimizationCompletedEventArgs(int requestId, bool succeeded)
        { RequestId = requestId; Succeeded = succeeded; }

        /// <summary>Gets the request that completed.</summary>
        public int RequestId { get; private set; }

        /// <summary>Gets the outcome captured before another request can start.</summary>
        public bool Succeeded { get; private set; }
    }
}
