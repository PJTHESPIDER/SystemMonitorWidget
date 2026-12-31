using System;

namespace System_Monitor.Services
{
    internal sealed class CpuTemperatureUnavailableSamplePolicy
    {
        private readonly int _maximumConsecutiveMisses;
        private int _consecutiveMisses;

        internal CpuTemperatureUnavailableSamplePolicy(int maximumConsecutiveMisses)
        {
            if (maximumConsecutiveMisses <= 0)
                throw new ArgumentOutOfRangeException(nameof(maximumConsecutiveMisses));
            _maximumConsecutiveMisses = maximumConsecutiveMisses;
        }

        internal bool RecordUnavailable() => ++_consecutiveMisses >= _maximumConsecutiveMisses;

        internal void RecordAvailable() => _consecutiveMisses = 0;
    }
}
