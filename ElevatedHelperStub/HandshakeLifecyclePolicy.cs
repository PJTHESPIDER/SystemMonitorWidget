namespace ElevatedHelperStub;

public enum HandshakeState
{
    Pending,
    Accepted,
    Expired,
    Cancelled,
    Terminal
}

public static class HandshakeLifecyclePolicy
{
    public static HandshakeState Transition(
        HandshakeState current,
        bool nonceValid,
        bool identityValid,
        TimeSpan? age,
        TimeSpan? timeout)
    {
        if (current is HandshakeState.Cancelled or HandshakeState.Terminal)
        {
            return current;
        }

        if (current is HandshakeState.Expired or HandshakeState.Accepted)
        {
            return current;
        }

        if (current is not HandshakeState.Pending)
        {
            return HandshakeState.Terminal;
        }

        if (age.HasValue && timeout.HasValue && age.Value > timeout.Value)
        {
            return HandshakeState.Expired;
        }

        if (nonceValid && identityValid)
        {
            return HandshakeState.Accepted;
        }

        return HandshakeState.Pending;
    }
}
