namespace ElevatedHelperStub;

/// <summary>
/// Synthetic peer identity policy model. This is a policy input, not a verified
/// native Windows process identity; executable basename matching is not authentication.
/// </summary>
public sealed record PeerIdentity(
    long Pid,
    long CreationTimeUtcTicks,
    string ExecutableBasename,
    string UserSid,
    int SessionId,
    bool IsElevated);

public static class PeerIdentityPolicy
{
    public static bool Matches(PeerIdentity expected, PeerIdentity observed) =>
        expected.Pid == observed.Pid
        && expected.CreationTimeUtcTicks == observed.CreationTimeUtcTicks
        && string.Equals(expected.ExecutableBasename, observed.ExecutableBasename, StringComparison.OrdinalIgnoreCase)
        && string.Equals(expected.UserSid, observed.UserSid, StringComparison.Ordinal)
        && expected.SessionId == observed.SessionId
        && expected.IsElevated == observed.IsElevated;
}
