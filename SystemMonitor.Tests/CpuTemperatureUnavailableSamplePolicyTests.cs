using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

public sealed class CpuTemperatureUnavailableSamplePolicyTests
{
    [Fact]
    public void ThirdConsecutiveMissFailsAndAvailableReadingResetsCount()
    {
        var policy = new CpuTemperatureUnavailableSamplePolicy(3);

        Assert.False(policy.RecordUnavailable());
        Assert.False(policy.RecordUnavailable());
        policy.RecordAvailable();
        Assert.False(policy.RecordUnavailable());
        Assert.False(policy.RecordUnavailable());
        Assert.True(policy.RecordUnavailable());
    }
}
