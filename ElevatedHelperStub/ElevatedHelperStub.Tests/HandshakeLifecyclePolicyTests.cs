using Xunit;
using ElevatedHelperStub;

namespace ElevatedHelperStub.Tests;

public class HandshakeLifecyclePolicyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void Pending_With_Valid_Nonce_And_Identity_Accepts()
    {
        var next = HandshakeLifecyclePolicy.Transition(
            current: HandshakeState.Pending,
            nonceValid: true,
            identityValid: true,
            age: TimeSpan.FromMilliseconds(100),
            timeout: Timeout);

        Assert.Equal(HandshakeState.Accepted, next);
    }

    [Fact]
    public void Pending_With_Expired_Age_Transitions_To_Expired()
    {
        var next = HandshakeLifecyclePolicy.Transition(
            current: HandshakeState.Pending,
            nonceValid: true,
            identityValid: true,
            age: Timeout.Add(TimeSpan.FromMilliseconds(1)),
            timeout: Timeout);

        Assert.Equal(HandshakeState.Expired, next);
    }

    [Fact]
    public void Cancelled_Is_Sticky()
    {
        var next = HandshakeLifecyclePolicy.Transition(
            current: HandshakeState.Cancelled,
            nonceValid: true,
            identityValid: true,
            age: TimeSpan.Zero,
            timeout: Timeout);

        Assert.Equal(HandshakeState.Cancelled, next);
    }

    [Fact]
    public void Accepted_Is_Sticky()
    {
        var next = HandshakeLifecyclePolicy.Transition(
            current: HandshakeState.Accepted,
            nonceValid: true,
            identityValid: true,
            age: TimeSpan.FromMilliseconds(10),
            timeout: Timeout);

        Assert.Equal(HandshakeState.Accepted, next);
    }
}
