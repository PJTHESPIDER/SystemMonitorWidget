using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

public sealed class CpuTemperatureHelperProtocolTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CompletionWaiter_InitiallyEmptyWaitsForTimeout()
    {
        using var emptyEvent = new ManualResetEvent(false);
        var stopwatch = Stopwatch.StartNew();

        WidgetHostCompletionWaiter.Wait(emptyEvent, () => true, TimeSpan.FromMilliseconds(120));

        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(90), $"Returned after {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task CompletionWaiter_SignaledWhileNonEmptyResetsAndKeepsWaiting()
    {
        using var emptyEvent = new ManualResetEvent(false);
        using var nonEmptyObserved = new ManualResetEventSlim(false);
        var isEmpty = 0;
        emptyEvent.Set();

        var wait = Task.Run(() => WidgetHostCompletionWaiter.Wait(
            emptyEvent,
            () =>
            {
                nonEmptyObserved.Set();
                return Volatile.Read(ref isEmpty) != 0;
            },
            TimeSpan.FromSeconds(5)));

        Assert.True(nonEmptyObserved.Wait(TimeSpan.FromSeconds(2)));
        Assert.False(wait.IsCompleted);
        Assert.False(emptyEvent.WaitOne(0));

        Volatile.Write(ref isEmpty, 1);
        emptyEvent.Set();
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void CompletionWaiter_LastWidgetRemovalAndSignalReturns()
    {
        using var emptyEvent = new ManualResetEvent(false);
        var isEmpty = true;
        emptyEvent.Set();

        WidgetHostCompletionWaiter.Wait(emptyEvent, () => isEmpty, TimeSpan.FromSeconds(5));

        Assert.False(emptyEvent.WaitOne(0));
    }

    [Fact]
    public void RoundTrip_PreservesReadTimeAndValue()
    {
        var message = new CpuTemperatureHelperMessage(1, 1, Now.AddSeconds(-1), 73.25, "CPU Package");
        var line = CpuTemperatureHelperProtocol.Encode(message).AsSpan(0, CpuTemperatureHelperProtocol.Encode(message).Length - 1);
        Assert.True(CpuTemperatureHelperProtocol.TryDecode(line, 0, Now, out var decoded, out var error), error);
        Assert.Equal(message.ReadAtUtc, decoded!.ReadAtUtc);
        Assert.Equal(message.Celsius, decoded.Celsius);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(126)]
    public void Decode_RejectsOutOfRangeTemperature(double temperature)
    {
        var json = Encoding.UTF8.GetBytes($"{{\"Version\":1,\"Sequence\":1,\"ReadAtUtc\":\"{Now:O}\",\"Celsius\":{temperature},\"SensorName\":\"CPU Package\",\"Kind\":\"sample\"}}");
        Assert.False(CpuTemperatureHelperProtocol.TryDecode(json, 0, Now, out _, out _));
    }

    [Fact]
    public void Decode_RejectsUnknownVersionNonIncreasingSequenceAndFutureTime()
    {
        Assert.False(Decode(new(2, 1, Now, 70, "CPU Package"), 0));
        Assert.False(Decode(new(1, 2, Now, 70, "CPU Package"), 2));
        Assert.False(Decode(new(1, 1, Now.AddSeconds(4), 70, "CPU Package"), 0));
    }

    [Fact]
    public void Decode_RejectsOversizeLine()
    {
        Assert.False(CpuTemperatureHelperProtocol.TryDecode(new byte[513], 0, Now, out _, out _));
    }

    [Fact]
    public void Watchdog_HeartbeatResetsInactivityDeadline()
    {
        var watchdog = new CpuTemperatureHelperWatchdog(Now, TimeSpan.FromSeconds(15));
        Assert.False(watchdog.HasExpired(Now.AddSeconds(14)));
        watchdog.RecordValidHeartbeat(Now.AddSeconds(14));
        Assert.False(watchdog.HasExpired(Now.AddSeconds(28)));
        Assert.True(watchdog.HasExpired(Now.AddSeconds(29)));
    }

    [Fact]
    public void Watchdog_ExpiresAfterFifteenSecondsOfSilence()
    {
        var watchdog = new CpuTemperatureHelperWatchdog(Now, TimeSpan.FromSeconds(15));
        Assert.False(watchdog.HasExpired(Now.AddSeconds(14)));
        Assert.True(watchdog.HasExpired(Now.AddSeconds(15)));
    }

    [Fact]
    public async Task Verification_ReadsAndValidatesHelloBeforeClientToken()
    {
        var calls = new System.Collections.Generic.List<string>();
        var result = await CpuTemperatureHelperHandshake.ReadHelloThenTokenAsync(
            () =>
            {
                calls.Add("hello");
                return Task.FromResult("validated hello");
            },
            hello =>
            {
                Assert.Equal("validated hello", hello);
                calls.Add("token");
                return "client token";
            });

        Assert.Equal("validated hello", result.Message);
        Assert.Equal("client token", result.Token);
        Assert.Equal(new[] { "hello", "token" }, calls);
    }

    private static bool Decode(CpuTemperatureHelperMessage message, long previous)
    {
        var encoded = CpuTemperatureHelperProtocol.Encode(message);
        return CpuTemperatureHelperProtocol.TryDecode(encoded.AsSpan(0, encoded.Length - 1), previous, Now, out _, out _);
    }
}

public sealed class CpuTemperatureHelperMergeAndLifecycleTests
{
    [Fact]
    public void BackendCandidateWinsOverHelperCandidate()
    {
        var backend = new ScalarCandidate(45, "°C", "backend", DateTimeOffset.UtcNow, "cpu0");
        var helper = new ScalarCandidate(73, "°C", CpuTemperatureHelperClient.Source, DateTimeOffset.UtcNow, null);
        Assert.Same(backend, ScalarMergePolicy.Resolve(backend, CpuTemperatureCandidatePolicy.Eligible(helper, DateTimeOffset.UtcNow)));
    }

    [Fact]
    public void ExpiredOrFutureHelperCandidateIsIneligibleWithoutChangingReadAt()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = new ScalarCandidate(72, "°C", CpuTemperatureHelperClient.Source, now.AddSeconds(-16), null);
        Assert.Null(CpuTemperatureCandidatePolicy.Eligible(expired, now));
        var future = expired with { ReadAt = now.AddSeconds(4) };
        Assert.Null(CpuTemperatureCandidatePolicy.Eligible(future, now));
        Assert.Equal(now.AddSeconds(4), future.ReadAt);
    }

    [Fact]
    public void LostHelperLeavesStaleProvenanceAndOriginalTimestamp()
    {
        var readAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        var state = new ScalarCollectorState();
        state.ReportSuccess("cpu-temperature", 71, "°C", CpuTemperatureHelperClient.Source, readAt);
        state.ReportNoValue("cpu-temperature", "°C", "LibreHardwareMonitor");
        var stale = state.ToMeasurement("cpu-temperature");
        Assert.Equal(MeasurementStatus.Stale, stale.Status);
        Assert.Equal(CpuTemperatureHelperClient.Source, stale.Source);
        Assert.Equal(readAt, stale.LastSuccessfulUpdate);
    }

    [Fact]
    public async Task ClientRunsOnlyOneAttemptAfterDisconnectOrTimeout()
    {
        foreach (var termination in new[] { "disconnect", "timeout" })
        {
            var attempts = 0;
            var outcome = await CpuTemperatureHelperRunPolicy.RunSingleAttemptAsync(() =>
            {
                attempts++;
                return Task.FromResult(termination);
            });

            Assert.Equal(termination, outcome);
            Assert.Equal(1, attempts);
        }
    }

    [Fact]
    public void IdentityPolicyRejectsDifferentUserSessionPidOrNonElevatedClient()
    {
        var accepted = new CpuTemperatureHelperIdentity("S-1-5-21-user", true, 2);
        Assert.True(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 20, 100, 100, accepted.UserSid, 2, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 21, 20, 100, 100, accepted.UserSid, 2, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 21, 100, 100, accepted.UserSid, 2, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 20, 100, 101, accepted.UserSid, 2, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 20, 100, 100, "S-1-5-21-other", 2, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 20, 100, 100, accepted.UserSid, 3, accepted));
        Assert.False(CpuTemperatureHelperIdentityPolicy.Accept(20, 20, 20, 100, 100, accepted.UserSid, 2, accepted with { IsElevated = false }));
    }
}

public sealed class CpuTemperatureHelperPresentationTests
{
    [Theory]
    [InlineData("Idle", true)]
    [InlineData("Stopped", true)]
    [InlineData("Failed", true)]
    [InlineData("Starting", false)]
    [InlineData("Connecting", false)]
    [InlineData("Active", false)]
    public void EnableActionVisibilityComesFromExplicitState(string stateName, bool expectedVisible)
    {
        var state = Enum.Parse<CpuTemperatureHelperUiState>(stateName);
        var payload = new WidgetPayload(
            new System.Collections.Generic.Dictionary<string, string>(),
            new System.Collections.Generic.Dictionary<string, bool>());

        WidgetPayloadPresenter.PresentCpuTemperatureHelperStatus(
            payload,
            new System_Monitor.Models.PawnIoInstallationState { Status = System_Monitor.Models.PawnIoInstallationStatus.Installed },
            state,
            "The helper disconnected.");

        Assert.Equal(expectedVisible, payload.GetFlag(WidgetPayloadPresenter.CpuTemperatureHelperEnableActionVisibleKey));
    }
}

public sealed class CpuTemperatureHelperPathPolicyTests
{
    [Fact]
    public void VerifyAndLock_RequiresProtectedNonReparsePathAndKeepsLock()
    {
        var probe = new FakeLocationProbe();
        var policy = new CpuTemperatureHelperPathPolicy(Path.Combine(Path.GetTempPath(), "FakeProgramFiles"), probe);
        using var verified = policy.VerifyAndLock();
        Assert.EndsWith(Path.Combine("SystemMonitor", "CpuTempHelper", "SystemMonitor.CpuTempHelper.exe"), verified.Path, StringComparison.OrdinalIgnoreCase);
        Assert.True(probe.LockWasOpened);
        Assert.True(probe.CheckedPaths.Count >= 4);
    }

    [Fact]
    public void VerifyAndLock_FailsClosedOnReparsePointOrWritableParent()
    {
        var reparse = new CpuTemperatureHelperPathPolicy(Path.Combine(Path.GetTempPath(), "FakeProgramFiles"), new FakeLocationProbe { Reparse = true });
        Assert.Throws<CpuTemperatureHelperPathCheckException>(() => reparse.VerifyAndLock());
        var writable = new CpuTemperatureHelperPathPolicy(Path.Combine(Path.GetTempPath(), "FakeProgramFiles"), new FakeLocationProbe { Writable = true });
        Assert.Throws<CpuTemperatureHelperPathCheckException>(() => writable.VerifyAndLock());
    }

    private sealed class FakeLocationProbe : IHelperLocationProbe
    {
        public bool Reparse { get; init; }
        public bool Writable { get; init; }
        public bool LockWasOpened { get; private set; }
        public System.Collections.Generic.List<string> CheckedPaths { get; } = new();
        public bool IsReparsePoint(string path) { CheckedPaths.Add(path); return Reparse; }
        public bool AllowsNonAdministratorMutation(string path, out HelperAclViolation? violation)
        { violation = Writable ? new HelperAclViolation("S-1-5-32-545", System.Security.AccessControl.FileSystemRights.Write, "non-administrator mutation rule") : null; return Writable; }
        public Stream OpenImageReadLocked(string path) { LockWasOpened = true; return new MemoryStream(); }
    }
}

// Pure ACL rule-policy tests only; these use fake rule data and never read filesystem ACLs.
public sealed class CpuTemperatureHelperAclPolicyTests
{
    private static readonly System.Security.Principal.SecurityIdentifier Ti = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private static readonly System.Security.Principal.SecurityIdentifier SystemSid = new("S-1-5-18");
    private static readonly System.Security.Principal.SecurityIdentifier Admins = new("S-1-5-32-544");
    private static readonly System.Security.Principal.SecurityIdentifier Users = new("S-1-5-32-545");
    private static readonly System.Security.Principal.SecurityIdentifier Creator = new("S-1-3-0");
    private static readonly System.Security.Principal.SecurityIdentifier AllPackages = new("S-1-15-2-1");
    private static readonly System.Security.Principal.SecurityIdentifier RestrictedPackages = new("S-1-15-2-2");

    [Fact]
    public void ProgramFilesIcaclsFixture_IsNotMutable()
    {
        var rules = new[]
        {
            Rule(Ti, System.Security.AccessControl.FileSystemRights.FullControl),
            Rule(Ti, System.Security.AccessControl.FileSystemRights.FullControl, ci: true, inheritOnly: true),
            Rule(SystemSid, System.Security.AccessControl.FileSystemRights.Modify),
            Rule(SystemSid, System.Security.AccessControl.FileSystemRights.FullControl, oi: true, ci: true, inheritOnly: true),
            Rule(Admins, System.Security.AccessControl.FileSystemRights.Modify),
            Rule(Admins, System.Security.AccessControl.FileSystemRights.FullControl, oi: true, ci: true, inheritOnly: true),
            Rule(Users, System.Security.AccessControl.FileSystemRights.ReadAndExecute),
            Rule(Users, (System.Security.AccessControl.FileSystemRights)unchecked((int)0xA0000000), oi: true, ci: true, inheritOnly: true),
            Rule(Creator, System.Security.AccessControl.FileSystemRights.FullControl, oi: true, ci: true, inheritOnly: true),
            Rule(AllPackages, System.Security.AccessControl.FileSystemRights.ReadAndExecute),
            Rule(AllPackages, (System.Security.AccessControl.FileSystemRights)unchecked((int)0xA0000000), oi: true, ci: true, inheritOnly: true),
            Rule(RestrictedPackages, System.Security.AccessControl.FileSystemRights.ReadAndExecute),
            Rule(RestrictedPackages, (System.Security.AccessControl.FileSystemRights)unchecked((int)0xA0000000), oi: true, ci: true, inheritOnly: true),
        };
        Assert.Equal(13, rules.Length);
        var hasViolation = CpuTemperatureHelperAclPolicy.TryGetViolation(rules, out var violation);
        Assert.False(hasViolation, $"{violation?.Reason}; SID={violation?.Sid}; rights={violation?.Rights}");
    }

    [Theory]
    [InlineData(System.Security.AccessControl.FileSystemRights.Write)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Modify)]
    public void UsersMutationRuleApplyingToObject_IsRejected(System.Security.AccessControl.FileSystemRights rights) =>
        Assert.True(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(Users, rights) }, out _));

    [Fact]
    public void InheritOnlyUsersMutation_IsSkippedForObject() =>
        Assert.False(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(Users, System.Security.AccessControl.FileSystemRights.Modify, inheritOnly: true) }, out _));

    [Fact]
    public void CreatorOwnerFullControlApplyingToObject_IsRejected() =>
        Assert.True(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(Creator, System.Security.AccessControl.FileSystemRights.FullControl) }, out _));

    [Fact]
    public void GenericWriteApplyingToObject_IsRejected() =>
        Assert.True(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(Users, (System.Security.AccessControl.FileSystemRights)unchecked((int)0x40000000)) }, out _));

    [Fact]
    public void DenyWriteRule_IsIgnored() =>
        Assert.False(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(Users, System.Security.AccessControl.FileSystemRights.Write, allow: false) }, out _));

    [Fact]
    public void NonSidIdentity_FailsClosed() =>
        Assert.True(CpuTemperatureHelperAclPolicy.TryGetViolation(new[] { Rule(new System.Security.Principal.NTAccount("BUILTIN", "Users"), System.Security.AccessControl.FileSystemRights.Read) }, out _));

    private static HelperAclRule Rule(System.Security.Principal.IdentityReference identity,
        System.Security.AccessControl.FileSystemRights rights, bool oi = false, bool ci = false,
        bool inheritOnly = false, bool allow = true) => new(identity, rights,
        (oi ? System.Security.AccessControl.InheritanceFlags.ObjectInherit : System.Security.AccessControl.InheritanceFlags.None) |
        (ci ? System.Security.AccessControl.InheritanceFlags.ContainerInherit : System.Security.AccessControl.InheritanceFlags.None),
        inheritOnly ? System.Security.AccessControl.PropagationFlags.InheritOnly : System.Security.AccessControl.PropagationFlags.None,
        allow ? System.Security.AccessControl.AccessControlType.Allow : System.Security.AccessControl.AccessControlType.Deny);
}

public sealed class CpuTemperatureHelperHandshakeDiagnosticsTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private const uint LaunchedPid = 4242;
    private const long LaunchedStartTicks = 639000000000000000L;

    [Fact]
    public async Task ReadAndValidateHelloAsync_EmptyStream_ThrowsNoHelloPipeClosed()
    {
        using var pipe = new MemoryStream();
        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("no-hello-pipe-closed", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=3");
        Assert.StartsWith("Helper check failed: ", status);
        Assert.Contains("reason=no-hello-pipe-closed", status);
        Assert.Contains("helperExit=3", status);
        Assert.Equal(status, detail);
    }

    [Theory]
    [InlineData("not-json\n", "decode=Helper message is not valid JSON.")]
    [InlineData("{\"Version\":1,\"Sequence\":1,\"ReadAtUtc\":\"2026-01-01T12:00:00Z\",\"Celsius\":55.0,\"SensorName\":\"CPU Package\",\"Kind\":\"sample\"}\n", "decode=Helper message kind is not hello.")]
    public async Task ReadAndValidateHelloAsync_InvalidOrNonHelloPayload_ThrowsHelloDecodeFailed(string payload, string expectedDecode)
    {
        using var pipe = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-decode-failed", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=running");
        Assert.StartsWith("Helper check failed: ", status);
        Assert.Contains("reason=hello-decode-failed", status);
        Assert.Contains("helperExit=running", status);
        Assert.Contains(expectedDecode, status);
        Assert.Equal(status, detail);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_OutOfWindowTimestamp_IncludesDecodeReasonInStatus()
    {
        var hello = new CpuTemperatureHelperMessage(1, 1, Now.AddSeconds(-20), null, "hello", "hello", LaunchedPid, LaunchedStartTicks);
        using var pipe = new MemoryStream(CpuTemperatureHelperProtocol.Encode(hello));

        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-decode-failed", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=running");
        Assert.Contains("reason=hello-decode-failed", status);
        Assert.Contains("decode=Helper sample timestamp is outside the accepted window.", status);
        Assert.Equal(status, detail);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_UnsupportedVersion_IncludesDecodeReasonInStatus()
    {
        var hello = new CpuTemperatureHelperMessage(2, 1, Now, null, "hello", "hello", LaunchedPid, LaunchedStartTicks);
        using var pipe = new MemoryStream(CpuTemperatureHelperProtocol.Encode(hello));

        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-decode-failed", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=running");
        Assert.Contains("reason=hello-decode-failed", status);
        Assert.Contains("decode=Helper protocol version is unsupported.", status);
        Assert.Equal(status, detail);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_PidMismatch_SeparatesStatusFromDiagnosticDetail()
    {
        var hello = new CpuTemperatureHelperMessage(1, 1, Now, null, "hello", "hello", 9999, LaunchedStartTicks);
        using var pipe = new MemoryStream(CpuTemperatureHelperProtocol.Encode(hello));

        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-pid-mismatch", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=4");
        Assert.StartsWith("Helper check failed: ", status);
        Assert.Contains("reason=hello-pid-mismatch", status);
        Assert.Contains("helperExit=4", status);
        Assert.DoesNotContain("launchedPid", status);
        Assert.DoesNotContain("reportedPid", status);
        Assert.Contains("reason=hello-pid-mismatch", detail);
        Assert.Contains("helperExit=4", detail);
        Assert.Contains("launchedPid=4242", detail);
        Assert.Contains("reportedPid=9999", detail);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_StartTimeMismatch_SeparatesStatusFromDiagnosticDetail()
    {
        const long reportedTicks = 639000000000000123L;
        var hello = new CpuTemperatureHelperMessage(1, 1, Now, null, "hello", "hello", LaunchedPid, reportedTicks);
        using var pipe = new MemoryStream(CpuTemperatureHelperProtocol.Encode(hello));

        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-starttime-mismatch", ex.ReasonCode);
        var (status, detail) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=running");
        Assert.StartsWith("Helper check failed: ", status);
        Assert.Contains("reason=hello-starttime-mismatch", status);
        Assert.Contains("helperExit=running", status);
        Assert.DoesNotContain("launchedStartTicks", status);
        Assert.DoesNotContain("reportedStartTicks", status);
        Assert.Contains("reason=hello-starttime-mismatch", detail);
        Assert.Contains("helperExit=running", detail);
        Assert.Contains($"launchedStartTicks={LaunchedStartTicks}", detail);
        Assert.Contains($"reportedStartTicks={reportedTicks}", detail);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_OversizeLine_ThrowsHelloLineTooLong()
    {
        using var pipe = new MemoryStream(new byte[CpuTemperatureHelperProtocol.MaximumLineBytes + 2]);
        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-line-too-long", ex.ReasonCode);
        var (status, _) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=unavailable");
        Assert.StartsWith("Helper check failed: ", status);
        Assert.Contains("reason=hello-line-too-long", status);
        Assert.Contains("helperExit=unavailable", status);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_MidMessagePipeClose_ThrowsHelloPipeClosedMidMessage()
    {
        using var pipe = new MemoryStream(Encoding.UTF8.GetBytes("{\"Version\":1"));
        var ex = await Assert.ThrowsAsync<CpuTemperatureHelperHandshakeException>(() =>
            CpuTemperatureHelperClient.ReadAndValidateHelloAsync(pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None));

        Assert.Equal("hello-pipe-closed-mid-message", ex.ReasonCode);
        var (status, _) = CpuTemperatureHelperClient.DescribeFailure(ex, "helperExit=unavailable");
        Assert.Contains("reason=hello-pipe-closed-mid-message", status);
        Assert.Contains("helperExit=unavailable", status);
    }

    [Fact]
    public async Task ReadAndValidateHelloAsync_ValidHello_ReturnsDecodedMessage()
    {
        var hello = new CpuTemperatureHelperMessage(1, 1, Now, null, "hello", "hello", LaunchedPid, LaunchedStartTicks);
        using var pipe = new MemoryStream(CpuTemperatureHelperProtocol.Encode(hello));

        var decoded = await CpuTemperatureHelperClient.ReadAndValidateHelloAsync(
            pipe, LaunchedPid, LaunchedStartTicks, Now, System.Threading.CancellationToken.None);

        Assert.Equal("hello", decoded.Kind);
        Assert.Equal(LaunchedPid, decoded.ProcessId);
        Assert.Equal(LaunchedStartTicks, decoded.ProcessStartTimeUtcTicks);
    }

    [Fact]
    public void ReadHelperExitStatus_FormatsExitedRunningAndUnavailable()
    {
        Assert.Equal("helperExit=5", CpuTemperatureHelperClient.ReadHelperExitStatus(() => true, () => 5));
        Assert.Equal("helperExit=running", CpuTemperatureHelperClient.ReadHelperExitStatus(() => false, () => 0));
        Assert.Equal("helperExit=unavailable", CpuTemperatureHelperClient.ReadHelperExitStatus(() => throw new InvalidOperationException(), () => 0));
        Assert.Equal("helperExit=unavailable", CpuTemperatureHelperClient.ReadHelperExitStatus(() => true, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void ReadHelperExitStatus_WaitsOnlyForNoHelloPipeClosed()
    {
        Assert.True(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("no-hello-pipe-closed", "closed")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("hello-decode-failed", "bad")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("hello-pid-mismatch", "pid")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("hello-starttime-mismatch", "ticks")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("hello-line-too-long", "long")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(
            new CpuTemperatureHelperHandshakeException("hello-pipe-closed-mid-message", "mid")));
        Assert.False(CpuTemperatureHelperClient.ShouldWaitForHelperExit(new InvalidDataException("other")));

        int? waitedMs = null;
        var exitedAfterWait = CpuTemperatureHelperClient.ReadHelperExitStatus(
            () => false,
            () => 3,
            ms => { waitedMs = ms; return true; },
            waitBeforeRead: true);
        Assert.Equal(1500, waitedMs);
        Assert.Equal("helperExit=3", exitedAfterWait);

        var exitCodeCalled = false;
        var stillRunning = CpuTemperatureHelperClient.ReadHelperExitStatus(
            () => false,
            () => { exitCodeCalled = true; return 3; },
            ms => { waitedMs = ms; return false; },
            waitBeforeRead: true);
        Assert.Equal(1500, waitedMs);
        Assert.False(exitCodeCalled);
        Assert.Equal("helperExit=running", stillRunning);

        var waitThrew = CpuTemperatureHelperClient.ReadHelperExitStatus(
            () => false,
            () => 3,
            _ => throw new InvalidOperationException(),
            waitBeforeRead: true);
        Assert.Equal("helperExit=unavailable", waitThrew);

        var waitedOnNonNoHello = false;
        var noWaitResult = CpuTemperatureHelperClient.ReadHelperExitStatus(
            () => false,
            () => 3,
            _ => { waitedOnNonNoHello = true; return true; },
            waitBeforeRead: false);
        Assert.False(waitedOnNonNoHello);
        Assert.Equal("helperExit=running", noWaitResult);
    }
}

public sealed class CpuTemperatureHelperNativeSelfTokenTests
{
    [Fact]
    public void GetProcessUserSid_CurrentProcess_MatchesWindowsIdentityUserSid()
    {
        var expected = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        Assert.False(string.IsNullOrEmpty(expected));
        var actual = CpuTemperatureHelperNative.GetProcessUserSid((uint)Environment.ProcessId);
        Assert.Equal(expected, actual, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadClientToken_CurrentProcess_MatchesWindowsIdentityUserSidWithoutPipe()
    {
        var expected = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        Assert.False(string.IsNullOrEmpty(expected));
        using var dummyPipe = new Microsoft.Win32.SafeHandles.SafePipeHandle(IntPtr.Zero, ownsHandle: false);
        var info = CpuTemperatureHelperNative.ReadClientToken(dummyPipe, (uint)Environment.ProcessId);
        Assert.False(info.UsedImpersonationFallback);
        Assert.Equal(expected, info.UserSid, StringComparer.OrdinalIgnoreCase);
    }
}

// Native boundary tests require a real Windows pipe/token environment and
// are kept separate from the fake-based unit tests above. No native boundary
// or hardware acceptance test is run as part of this test file.
