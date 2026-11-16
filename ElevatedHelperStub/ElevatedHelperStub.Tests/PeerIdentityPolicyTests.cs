using Xunit;
using ElevatedHelperStub;

namespace ElevatedHelperStub.Tests;

public class PeerIdentityPolicyTests
{
    private static PeerIdentity Expected() => new(
        Pid: 4242,
        CreationTimeUtcTicks: 1337,
        ExecutableBasename: "SystemMonitor.exe",
        UserSid: "S-1-5-21-1000-2000-3000-1001",
        SessionId: 1,
        IsElevated: true);

    [Fact]
    public void Accepts_Expected_Peer()
    {
        Assert.True(PeerIdentityPolicy.Matches(Expected(), Expected()));
    }

    [Fact]
    public void Rejects_Mismatched_Pid()
    {
        var observed = Expected() with { Pid = 4243 };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Mismatched_CreationTime()
    {
        var observed = Expected() with { CreationTimeUtcTicks = 1338 };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Mismatched_ExecutableBasename()
    {
        var observed = Expected() with { ExecutableBasename = "Other.exe" };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Mismatched_UserSid()
    {
        var observed = Expected() with { UserSid = "S-1-5-21-9999-2000-3000-1001" };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Mismatched_SessionId()
    {
        var observed = Expected() with { SessionId = 2 };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Mismatched_ElevationFlag()
    {
        var observed = Expected() with { IsElevated = false };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }

    [Fact]
    public void Rejects_Nonce_Correct_But_Identity_Incorrect()
    {
        var observed = Expected() with { Pid = 4243 };

        Assert.False(PeerIdentityPolicy.Matches(Expected(), observed));
    }
}
