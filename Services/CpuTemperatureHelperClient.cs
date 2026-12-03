using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace System_Monitor.Services
{
    internal static class CpuTemperatureCandidatePolicy
    {
        internal static ScalarCandidate? Eligible(ScalarCandidate? candidate, DateTimeOffset now)
        {
            if (candidate is null || candidate.ReadAt > now + CpuTemperatureHelperProtocol.FutureSkew
                || now - candidate.ReadAt > CpuTemperatureHelperProtocol.MaximumAge)
                return null;
            return candidate;
        }
    }

    internal enum CpuTemperatureHelperUiState
    {
        Idle,
        Starting,
        Connecting,
        Active,
        Stopped,
        Failed,
    }

    internal static class CpuTemperatureHelperHandshake
    {
        internal static async Task<(TMessage Message, TToken Token)> ReadHelloThenTokenAsync<TMessage, TToken>(
            Func<Task<TMessage>> readAndValidateHello,
            Func<TMessage, TToken> readToken)
        {
            var message = await readAndValidateHello().ConfigureAwait(false);
            return (message, readToken(message));
        }
    }

    internal static class CpuTemperatureHelperRunPolicy
    {
        internal static Task<T> RunSingleAttemptAsync<T>(Func<Task<T>> runAttempt) => runAttempt();
    }

    internal readonly record struct CpuTemperatureHelperIdentity(string UserSid, bool IsElevated, uint SessionId);

    internal static class CpuTemperatureHelperIdentityPolicy
    {
        internal static bool Accept(
            uint launchedPid,
            uint connectedPid,
            uint reportedPid,
            long launchedStartTimeUtcTicks,
            long reportedStartTimeUtcTicks,
            string expectedUserSid,
            uint expectedSessionId,
            CpuTemperatureHelperIdentity identity) =>
            launchedPid == connectedPid
            && launchedPid == reportedPid
            && launchedStartTimeUtcTicks == reportedStartTimeUtcTicks
            && identity.IsElevated
            && identity.SessionId == expectedSessionId
            && string.Equals(identity.UserSid, expectedUserSid, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class CpuTemperatureHelperHandshakeException : Exception
    {
        internal CpuTemperatureHelperHandshakeException(
            string reasonCode,
            string message,
            string? statusDetail = null,
            string? diagnosticOnlyDetail = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            ReasonCode = reasonCode;
            StatusDetail = statusDetail;
            DiagnosticOnlyDetail = diagnosticOnlyDetail;
        }

        internal string ReasonCode { get; }
        internal string? StatusDetail { get; }
        internal string? DiagnosticOnlyDetail { get; }
    }

    internal sealed class CpuTemperatureHelperClient : IAsyncDisposable
    {
        internal const string Source = "ElevatedCpuTempHelper";
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);
        private readonly IElevatedHelperLauncher _launcher;
        private readonly CpuTemperatureHelperPathPolicy _pathPolicy;
        private readonly Action<ScalarCandidate?> _publish;
        private readonly Action<CpuTemperatureHelperUiState, string> _status;
        private readonly CancellationTokenSource _shutdown = new();
        private Task? _worker;
        private NamedPipeServerStream? _activePipe;
        private int _started;
        private long _heartbeatSequence;

        internal CpuTemperatureHelperClient(
            IElevatedHelperLauncher launcher,
            CpuTemperatureHelperPathPolicy pathPolicy,
            Action<ScalarCandidate?> publish,
            Action<CpuTemperatureHelperUiState, string> status)
        {
            _launcher = launcher;
            _pathPolicy = pathPolicy;
            _publish = publish;
            _status = status;
        }

        internal bool IsStarted => Volatile.Read(ref _started) != 0;

        internal void Start()
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;
            _worker = Task.Run(RunAsync);
        }

        private async Task RunAsync()
        {
            try
            {
                _publish(null);
                await CpuTemperatureHelperRunPolicy.RunSingleAttemptAsync(RunAttemptAsync).ConfigureAwait(false);
                _publish(null);
            }
            finally { Interlocked.Exchange(ref _started, 0); }
        }

        private async Task<bool> RunAttemptAsync()
        {
            Process? child = null;
            NamedPipeServerStream? pipe = null;
            try
            {
                _status(CpuTemperatureHelperUiState.Starting, "Checking the protected helper installation.");
                var sessionId = Process.GetCurrentProcess().SessionId;
                var pipeName = $"SystemMonitor.CpuTemperature.{sessionId}.{Guid.NewGuid():N}";
                var userSid = CpuTemperatureHelperNative.CurrentUserSid();
                pipe = CpuTemperatureHelperNative.CreateServer(pipeName, userSid);
                Volatile.Write(ref _activePipe, pipe);

                using var verifiedImage = _pathPolicy.VerifyAndLock();
                using var widget = Process.GetCurrentProcess();
                var widgetPid = widget.Id;
                var widgetStartTicks = widget.StartTime.ToUniversalTime().Ticks;
                _status(CpuTemperatureHelperUiState.Starting, "Waiting for Windows administrator approval.");
                var launch = _launcher.StartElevated(verifiedImage.Path, new[]
                {
                    pipeName,
                    widgetPid.ToString(CultureInfo.InvariantCulture),
                    widgetStartTicks.ToString(CultureInfo.InvariantCulture),
                });
                if (launch.WasCancelled)
                {
                    var decline = launch.FailureReason ?? $"Win32Exception; path='{verifiedImage.Path}'; check=runas launch; Win32=1223";
                    _status(CpuTemperatureHelperUiState.Stopped, decline);
                    DiagnosticLog.Shared.Warning("cpu-temperature-helper", "launch", "declined", detail: decline);
                    return false;
                }
                if (launch.Process is null)
                {
                    var launchReason = launch.FailureReason ?? "InvalidOperationException; Process.Start returned no process.";
                    var detail = $"{launchReason}; path='{verifiedImage.Path}'; check=runas launch";
                    _status(CpuTemperatureHelperUiState.Failed, detail);
                    DiagnosticLog.Shared.Error("cpu-temperature-helper", "launch", "failed", detail: detail);
                    return false;
                }

                child = launch.Process;
                int launchedPid;
                long launchedStartTicks;
                try
                {
                    launchedPid = child.Id;
                    var processHandle = child.Handle;
                    if (processHandle == IntPtr.Zero || processHandle == new IntPtr(-1))
                        throw new InvalidOperationException("The helper process handle is unusable.");
                    launchedStartTicks = child.StartTime.ToUniversalTime().Ticks;
                    _ = child.HasExited;
                }
                catch (Exception ex)
                {
                    _status(CpuTemperatureHelperUiState.Failed, $"The launched helper process cannot be tracked ({ex.GetType().Name}).");
                    return false;
                }

                _status(CpuTemperatureHelperUiState.Connecting, "Connecting to the elevated CPU temperature helper.");
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                connectCts.CancelAfter(ConnectTimeout);
                var connectTask = pipe.WaitForConnectionAsync(connectCts.Token);
                var exitedTask = child.WaitForExitAsync(CancellationToken.None);
                var connectWinner = await Task.WhenAny(connectTask, exitedTask).WaitAsync(connectCts.Token).ConfigureAwait(false);
                if (connectWinner == exitedTask)
                {
                    await exitedTask.ConfigureAwait(false);
                    _status(CpuTemperatureHelperUiState.Stopped, "The helper stopped. Click Enable to try again.");
                    return false;
                }
                await connectTask.ConfigureAwait(false);

                if (child.HasExited)
                {
                    _status(CpuTemperatureHelperUiState.Stopped, "The helper stopped. Click Enable to try again.");
                    return false;
                }

                if (!CpuTemperatureHelperNative.TryGetPipeClientProcessId(pipe.SafePipeHandle, out var clientPid)
                    || clientPid != (uint)launchedPid)
                {
                    _status(CpuTemperatureHelperUiState.Failed, "The pipe client is not the helper process that was launched.");
                    return false;
                }
                var handshake = await CpuTemperatureHelperHandshake.ReadHelloThenTokenAsync(
                    () => ReadAndValidateHelloAsync(pipe, (uint)launchedPid, launchedStartTicks, DateTimeOffset.UtcNow, _shutdown.Token),
                    hello => CpuTemperatureHelperNative.ReadClientToken(pipe.SafePipeHandle, clientPid)).ConfigureAwait(false);
                var token = handshake.Token;
                var hello = handshake.Message;
                if (token.UsedImpersonationFallback)
                    System.Diagnostics.Trace.TraceWarning("OpenProcessToken for helper PID {0} failed with Win32 error {1}; used pipe-client impersonation fallback.", clientPid, token.ProcessTokenOpenError);
                if (!string.Equals(token.UserSid, userSid, StringComparison.OrdinalIgnoreCase)
                    || token.SessionId != (uint)sessionId || !token.IsElevated)
                {
                    _status(CpuTemperatureHelperUiState.Failed, "The helper is not elevated in this widget user's Windows session.");
                    return false;
                }
                if (!CpuTemperatureHelperIdentityPolicy.Accept((uint)launchedPid, clientPid,
                    hello.ProcessId ?? 0,
                    launchedStartTicks, hello.ProcessStartTimeUtcTicks ?? -1, userSid, (uint)sessionId,
                    new CpuTemperatureHelperIdentity(token.UserSid, token.IsElevated, token.SessionId)))
                {
                    _status(CpuTemperatureHelperUiState.Failed, "The helper identity, session, or elevation does not match this widget user.");
                    return false;
                }

                using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                var heartbeats = SendHeartbeatsAsync(pipe, heartbeatStop.Token);
                var previousSequence = hello.Sequence;
                _status(CpuTemperatureHelperUiState.Active, "CPU temperature helper is connected.");
                try
                {
                    while (!_shutdown.IsCancellationRequested)
                    {
                        var readTask = ReadLineAsync(pipe, _shutdown.Token);
                        var winner = await Task.WhenAny(readTask, child.WaitForExitAsync(CancellationToken.None)).ConfigureAwait(false);
                        if (winner != readTask)
                        {
                            _ = child.HasExited;
                            _status(CpuTemperatureHelperUiState.Stopped, "The helper stopped. Click Enable to try again.");
                            return false;
                        }
                        var line = await readTask.ConfigureAwait(false);
                        if (line is null)
                        {
                            _status(CpuTemperatureHelperUiState.Stopped, "The helper stopped. Click Enable to try again.");
                            return false;
                        }
                        if (!CpuTemperatureHelperProtocol.TryDecode(line, previousSequence, DateTimeOffset.UtcNow, out var message, out var error))
                        {
                            _status(CpuTemperatureHelperUiState.Failed, $"The CPU temperature helper sent invalid data: {error}");
                            return false;
                        }
                        previousSequence = message!.Sequence;
                        if (message.Kind == "error")
                        {
                            _status(CpuTemperatureHelperUiState.Failed, message.SensorName == "DriverOpenFailed"
                                ? "PawnIO is registered, but the helper could not open the CPU sensor driver."
                                : "PawnIO is registered, but no supported CPU temperature sensor was found.");
                            return false;
                        }
                        if (message.Kind == "sample")
                        {
                            _publish(new ScalarCandidate(message.Celsius!.Value, "°C", Source, message.ReadAtUtc, null));
                            _status(CpuTemperatureHelperUiState.Active, "CPU temperature helper is active.");
                        }
                    }
                }
                finally
                {
                    heartbeatStop.Cancel();
                    try { await heartbeats.ConfigureAwait(false); } catch { }
                }
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                _status(CpuTemperatureHelperUiState.Stopped, "CPU temperature helper stopped.");
                return false;
            }
            catch (OperationCanceledException)
            {
                _status(CpuTemperatureHelperUiState.Stopped, "The helper stopped. Click Enable to try again.");
                return false;
            }
            catch (Exception ex)
            {
                var (statusText, diagnosticDetail) = DescribeFailure(ex, FormatHelperExitStatus(child, ex));
                _status(CpuTemperatureHelperUiState.Failed, statusText);
                DiagnosticLog.Shared.Error("cpu-temperature-helper", "boundary", "failed", detail: diagnosticDetail);
                return false;
            }
            finally
            {
                _publish(null);
                Volatile.Write(ref _activePipe, null);
                pipe?.Dispose();
                child?.Dispose();
            }
            return false;
        }

        internal static async Task<CpuTemperatureHelperMessage> ReadAndValidateHelloAsync(
            Stream pipe,
            uint launchedPid,
            long launchedStartTicks,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            byte[]? helloLine;
            try
            {
                helloLine = await ReadLineAsync(pipe, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("Pipe closed during a message", StringComparison.Ordinal))
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-pipe-closed-mid-message",
                    "The helper pipe closed mid-message during the hello handshake.",
                    innerException: ex);
            }
            catch (InvalidDataException ex)
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-line-too-long",
                    "The helper hello message exceeded 512 bytes.",
                    innerException: ex);
            }

            if (helloLine is null)
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "no-hello-pipe-closed",
                    "The helper closed the pipe without sending a hello message.");
            }

            if (!CpuTemperatureHelperProtocol.TryDecode(helloLine, 0, now, out var decoded, out var decodeError))
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-decode-failed",
                    "The helper hello message could not be decoded.",
                    statusDetail: $"decode={decodeError}");
            }

            if (decoded is null || decoded.Kind != "hello")
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-decode-failed",
                    "The helper hello message could not be decoded.",
                    statusDetail: "decode=Helper message kind is not hello.");
            }

            if (decoded.ProcessId != launchedPid)
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-pid-mismatch",
                    "The helper hello PID did not match the launched process.",
                    diagnosticOnlyDetail: $"launchedPid={launchedPid.ToString(CultureInfo.InvariantCulture)}; reportedPid={(decoded.ProcessId?.ToString(CultureInfo.InvariantCulture) ?? "null")}");
            }

            if (decoded.ProcessStartTimeUtcTicks != launchedStartTicks)
            {
                throw new CpuTemperatureHelperHandshakeException(
                    "hello-starttime-mismatch",
                    "The helper hello start time did not match the launched process.",
                    diagnosticOnlyDetail: $"launchedStartTicks={launchedStartTicks.ToString(CultureInfo.InvariantCulture)}; reportedStartTicks={(decoded.ProcessStartTimeUtcTicks?.ToString(CultureInfo.InvariantCulture) ?? "null")}");
            }

            return decoded;
        }

        internal static bool ShouldWaitForHelperExit(Exception exception) =>
            exception is CpuTemperatureHelperHandshakeException { ReasonCode: "no-hello-pipe-closed" };

        internal static string ReadHelperExitStatus(
            Func<bool> hasExited,
            Func<int> getExitCode,
            Func<int, bool>? waitForExitMs = null,
            bool waitBeforeRead = false)
        {
            try
            {
                if (waitBeforeRead && waitForExitMs is not null)
                {
                    if (!waitForExitMs(1500))
                        return "helperExit=running";
                }
                else if (!hasExited())
                {
                    return "helperExit=running";
                }

                return $"helperExit={getExitCode().ToString(CultureInfo.InvariantCulture)}";
            }
            catch
            {
                return "helperExit=unavailable";
            }
        }

        private static string FormatHelperExitStatus(Process? child, Exception exception) =>
            child is null
                ? "helperExit=unavailable"
                : ReadHelperExitStatus(
                    () => child.HasExited,
                    () => child.ExitCode,
                    ms => child.WaitForExit(ms),
                    waitBeforeRead: ShouldWaitForHelperExit(exception));

        internal static (string StatusText, string DiagnosticDetail) DescribeFailure(
            Exception exception,
            string? helperExitStatus = null)
        {
            if (exception is CpuTemperatureHelperPathCheckException pathFailure)
            {
                var causeType = pathFailure.InnerException?.GetType().Name ?? pathFailure.GetType().Name;
                var native = pathFailure.NativeErrorCode is int code ? $"; Win32={code}" : string.Empty;
                var rights = pathFailure.Rights.HasValue ? unchecked((uint)pathFailure.Rights.Value) : 0u;
                var sid = pathFailure.Sid is null ? string.Empty : $"; SID={pathFailure.Sid}; rights=0x{rights:X8}";
                var pathText = $"Helper check failed: {causeType}; path='{pathFailure.PathChecked}'; check={pathFailure.Check}{sid}{native}";
                return (pathText, pathText);
            }

            var defaultPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "SystemMonitor",
                "CpuTempHelper",
                "SystemMonitor.CpuTempHelper.exe");

            if (exception is CpuTemperatureHelperHandshakeException handshakeFailure)
            {
                var exitPart = string.IsNullOrEmpty(helperExitStatus) ? "helperExit=unavailable" : helperExitStatus;
                var statusExtra = string.IsNullOrEmpty(handshakeFailure.StatusDetail) ? string.Empty : $"; {handshakeFailure.StatusDetail}";
                var statusText = $"Helper check failed: {handshakeFailure.GetType().Name}; path='{defaultPath}'; check=helper handshake; reason={handshakeFailure.ReasonCode}; {exitPart}{statusExtra}";
                var diagnosticDetail = string.IsNullOrEmpty(handshakeFailure.DiagnosticOnlyDetail)
                    ? statusText
                    : $"{statusText}; {handshakeFailure.DiagnosticOnlyDetail}";
                return (statusText, diagnosticDetail);
            }

            var nativeError = exception is System.ComponentModel.Win32Exception win32 ? $"; Win32={win32.NativeErrorCode}" : string.Empty;
            var fallback = $"Helper check failed: {exception.GetType().Name}; path='{defaultPath}'; check=helper launch or connection{nativeError}";
            return (fallback, fallback);
        }

        private async Task SendHeartbeatsAsync(Stream pipe, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                var message = new CpuTemperatureHelperMessage(1, Interlocked.Increment(ref _heartbeatSequence),
                    DateTimeOffset.UtcNow, null, null, "heartbeat");
                var bytes = CpuTemperatureHelperProtocol.Encode(message);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(WriteTimeout);
                await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
                await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]?> ReadLineAsync(Stream pipe, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReadTimeout);
            using var bytes = new MemoryStream();
            var buffer = new byte[1];
            while (bytes.Length <= CpuTemperatureHelperProtocol.MaximumLineBytes)
            {
                var count = await pipe.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (count == 0)
                    return bytes.Length == 0 ? null : throw new InvalidDataException("Pipe closed during a message.");
                if (buffer[0] == (byte)'\n')
                    return bytes.ToArray();
                if (buffer[0] != (byte)'\r')
                    bytes.WriteByte(buffer[0]);
            }
            throw new InvalidDataException("Helper line exceeded 512 bytes.");
        }

        public async ValueTask DisposeAsync()
        {
            _shutdown.Cancel();
            Volatile.Read(ref _activePipe)?.Dispose();
            if (_worker is not null)
            {
                try { await _worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (TimeoutException) { }
                catch (OperationCanceledException) { }
            }
            _shutdown.Dispose();
        }
    }
}
