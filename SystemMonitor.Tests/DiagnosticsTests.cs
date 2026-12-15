using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// The xUnit collection that owns the shared diagnostic-host state used by
/// the opt-in tests. Tests that touch the static initialization flag, the
/// reader seam, or the opt-in environment variable must run inside this
/// collection so they cannot run in parallel with each other.
/// </summary>
[CollectionDefinition("DiagnosticHostState")]
public class DiagnosticHostState { }

[Collection("DiagnosticHostState")]
public class DiagnosticsTests
{
    private string? _savedDiagnosticEnvValue;
    private Func<string, string?>? _savedOptInFileReader;
    private int _optInFileReaderInvocationCount;

    private void SaveDiagnosticEnv()
    {
        _savedDiagnosticEnvValue = Environment.GetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable);
    }

    private void RestoreDiagnosticEnv()
    {
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, _savedDiagnosticEnvValue, EnvironmentVariableTarget.Process);
    }

    private void SetOptInFileReader(Func<string, string?> reader)
    {
        _savedOptInFileReader = DiagnosticHost.OptInFileReader;
        DiagnosticHost.OptInFileReader = reader;
        _optInFileReaderInvocationCount = 0;
    }

    private void RestoreOptInFileReader()
    {
        DiagnosticHost.OptInFileReader = _savedOptInFileReader ?? throw new InvalidOperationException("No previous opt-in file reader was recorded.");
    }

    private void InstallCountingOptInFileReader()
    {
        var inner = DiagnosticHost.OptInFileReader;
        SetOptInFileReader(path =>
        {
            _optInFileReaderInvocationCount++;
            return inner(path);
        });
    }

    private void ResetOptInFileReaderInvocationCount()
    {
        _optInFileReaderInvocationCount = 0;
    }

    private int GetOptInFileReaderInvocationCount() => _optInFileReaderInvocationCount;

    // ------------------------------------------------------------------
    // Rate limiting
    // ------------------------------------------------------------------

    [Fact]
    public void RepeatedEvents_AreCollapsedAfterTheRepeatLimit()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog { RepeatLimit = 3 };
        log.AddSink(sink);

        for (var i = 0; i < 10; i++)
            log.Warning("LHM", "read", "failed", detail: "attempt");

        // The first three occurrences are reported in full. The fourth is
        // reported as a summary, and the rest are suppressed until the
        // summary interval elapses.
        var events = sink.Events;
        Assert.Equal(4, events.Count);

        Assert.Equal("failed", events[0].Status);
        Assert.Equal("attempt", events[0].Detail);
        Assert.Equal("attempt", events[1].Detail);
        Assert.Equal("attempt", events[2].Detail);

        // The fourth line says how many were suppressed rather than
        // repeating the event.
        Assert.Contains("suppressed", events[3].Detail);
    }

    [Fact]
    public void DifferentEvents_DoNotSuppressEachOther()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog { RepeatLimit = 1 };
        log.AddSink(sink);

        log.Warning("LHM", "read", "failed");
        log.Warning("LHM", "read", "failed");
        log.Error("nvidia-smi", "query", "failed");
        log.Error("nvidia-smi", "query", "failed");

        // The two backends are tracked independently.
        var backends = sink.Events.Select(e => e.Backend).Distinct().ToList();
        Assert.Equal(2, backends.Count);
    }

    [Fact]
    public void EventsBelowTheMinimumLevel_AreNotRecorded()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Warning };
        log.AddSink(sink);

        log.Info("LHM", "read", "ok");
        log.Debug("LHM", "read", "ok");
        log.Warning("LHM", "read", "failed");
        log.Error("LHM", "read", "failed");

        Assert.Equal(2, sink.Events.Count);
        Assert.All(sink.Events, e => Assert.True(e.Level >= DiagnosticLevel.Warning));
    }

    [Fact]
    public void ADisabledLog_RecordsNothing()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog { Enabled = false };
        log.AddSink(sink);

        log.Error("LHM", "read", "failed");

        Assert.Empty(sink.Events);
    }

    [Fact]
    public void ResetRateLimiting_MakesTheNextEventReportInFullAgain()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog { RepeatLimit = 1 };
        log.AddSink(sink);

        log.Warning("LHM", "read", "failed", detail: "the reason");
        log.Warning("LHM", "read", "failed", detail: "the reason");
        log.Warning("LHM", "read", "failed", detail: "the reason");

        log.ResetRateLimiting();

        log.Warning("LHM", "read", "failed", detail: "the reason");

        // The last event is reported in full, not as a suppression summary.
        Assert.Equal("the reason", sink.Events.Last().Detail);
    }

    [Fact]
    public void ARepeatedEvent_IsSummarizedAgainAfterTheSummaryInterval()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog(time) { RepeatLimit = 1, SummaryInterval = TimeSpan.FromMinutes(10) };
        log.AddSink(sink);

        log.Warning("LHM", "read", "failed");
        log.Warning("LHM", "read", "failed");
        log.Warning("LHM", "read", "failed");

        // Nothing new: the interval has not elapsed.
        Assert.Equal(2, sink.Events.Count);

        time.Advance(TimeSpan.FromMinutes(11));

        log.Warning("LHM", "read", "failed");

        Assert.Equal(3, sink.Events.Count);
        Assert.Contains("suppressed", sink.Events[2].Detail);
    }

    // ------------------------------------------------------------------
    // Event content
    // ------------------------------------------------------------------

    [Fact]
    public void AnEvent_RecordsTheBackendOperationStatusAndElapsedTime()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        log.Info("LHM", "read", "ok", elapsed: TimeSpan.FromMilliseconds(12.5), detail: "devices=2");

        var e = Assert.Single(sink.Events);
        Assert.Equal("LHM", e.Backend);
        Assert.Equal("read", e.Operation);
        Assert.Equal("ok", e.Status);
        Assert.Equal(TimeSpan.FromMilliseconds(12.5), e.Elapsed);
        Assert.Equal("devices=2", e.Detail);
    }

    [Fact]
    public void TheFormattedLine_ContainsTheBackendOperationStatusAndElapsedTime()
    {
        var line = new DiagnosticEvent(
            DateTimeOffset.UtcNow,
            DiagnosticLevel.Warning,
            "LHM",
            "read",
            "failed",
            TimeSpan.FromMilliseconds(3),
            "detail").Format();

        Assert.Contains("LHM", line);
        Assert.Contains("read", line);
        Assert.Contains("failed", line);
        Assert.Contains("3.0ms", line);
        Assert.Contains("WARNING", line);
    }

    // ------------------------------------------------------------------
    // Scrubbing
    // ------------------------------------------------------------------

    [Fact]
    public void Scrub_RemovesWindowsPaths()
    {
        var scrubbed = DiagnosticDetail.Scrub("could not open C:\\Users\\someone\\AppData\\Local\\thing.dll");

        Assert.DoesNotContain("someone", scrubbed);
        Assert.Contains("<path>", scrubbed);
    }

    [Fact]
    public void Scrub_RemovesQuotedPaths()
    {
        var scrubbed = DiagnosticDetail.Scrub("failed to open \"D:\\Program Files\\Vendor\\tool.exe\"");

        Assert.DoesNotContain("Vendor", scrubbed);
        Assert.Contains("<path>", scrubbed);
    }

    [Fact]
    public void Scrub_TruncatesVeryLongText()
    {
        var scrubbed = DiagnosticDetail.Scrub(new string('x', 500));

        Assert.True(scrubbed.Length <= DiagnosticDetail.MaxLength);
    }

    [Fact]
    public void Describe_KeepsTheExceptionTypeButNotTheMessage()
    {
        var described = DiagnosticDetail.Describe(
            new InvalidOperationException("could not read C:\\secret\\path\\file.txt"));

        // The type is what makes the failure actionable.
        Assert.Contains("InvalidOperationException", described);
        // The path is a machine identifier and does not belong in a log.
        Assert.DoesNotContain("secret", described);
    }

    [Fact]
    public void Describe_OfNull_IsEmpty()
    {
        Assert.Equal(string.Empty, DiagnosticDetail.Describe(null));
    }

    [Fact]
    public void Describe_WithHResult_IncludesTheHResultAndTheExceptionType()
    {
        var described = DiagnosticDetail.Describe(
            new InvalidOperationException("could not read C:\\secret\\path\\file.txt"),
            unchecked((int)0x80070005));

        // The failure detail now carries the HResult and the exception type,
        // and the machine-identifying path text is scrubbed.
        Assert.Contains("hresult=0x80070005", described);
        Assert.Contains("InvalidOperationException", described);
        Assert.DoesNotContain("secret", described);
        Assert.Contains("<path>", described);
    }

    [Fact]
    public void BuildUpdateFailureDetail_CarriesNoDeviceIdentifier()
    {
        // The routine log's contract is that it carries no device
        // identifiers. The update-failure detail must therefore contain
        // the hardware type and the scrubbed exception description, and
        // nothing that identifies the device.
        var detail = LibreHardwareMonitorSource.BuildUpdateFailureDetail(
            LibreHardwareMonitor.Hardware.HardwareType.GpuNvidia,
            new InvalidOperationException("could not read C:\\secret\\path\\file.txt"));

        Assert.Contains("type=GpuNvidia", detail);
        Assert.Contains("InvalidOperationException", detail);
        Assert.DoesNotContain("id=", detail);
        Assert.DoesNotContain("/gpu-nvidia/0", detail);
        Assert.DoesNotContain("secret", detail);
    }

    // ------------------------------------------------------------------
    // Sensor availability
    // ------------------------------------------------------------------

    [Fact]
    public void AnUnavailableSensor_IsExplainedOnce()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        var availability = new SensorAvailability(log);

        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);
        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);
        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);

        var events = sink.Events.Where(e => e.Operation == "gpu-temperature").ToList();

        // The explanation is given once. The repeats are not reported as
        // new problems, so the user is not alarmed again and again.
        Assert.Single(events);
        Assert.Equal("unavailable", events[0].Status);
        Assert.Equal(SensorAvailability.Reasons.NotPresent, events[0].Detail);
    }

    [Fact]
    public void AnUnavailableSensor_HasAReasonTheWidgetCanShow()
    {
        var availability = new SensorAvailability();

        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);

        Assert.Equal(
            SensorAvailability.Reasons.NotPresent,
            availability.ReasonFor("gpu-temperature"));
    }

    [Fact]
    public void ARecoveredSensor_ClearsItsReasonAndIsReportedOnce()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        var availability = new SensorAvailability(log);

        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);
        availability.ReportAvailable("gpu-temperature");

        Assert.Null(availability.ReasonFor("gpu-temperature"));
        Assert.Contains(sink.Events, e => e.Status == "recovered");
    }

    [Fact]
    public void ARecoveredSensor_ReportsItsNextFailureInFullAgain()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        var availability = new SensorAvailability(log);

        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.NotPresent);
        availability.ReportAvailable("gpu-temperature");
        availability.ReportUnavailable("gpu-temperature", SensorAvailability.Reasons.ReadFailed);

        var failures = sink.Events
            .Where(e => e.Operation == "gpu-temperature" && e.Status == "unavailable")
            .ToList();

        Assert.Equal(2, failures.Count);
        Assert.Equal(SensorAvailability.Reasons.ReadFailed, failures[1].Detail);
    }

    [Fact]
    public void AnAvailableSensorThatNeverFailed_HasNoReason()
    {
        var availability = new SensorAvailability();

        availability.ReportAvailable("gpu-temperature");

        Assert.Null(availability.ReasonFor("gpu-temperature"));
    }

    // ------------------------------------------------------------------
    // The opt-in inventory export
    // ------------------------------------------------------------------

    [Fact]
    public void TheInventory_DescribesTheDevicesAndTheMetrics()
    {
        var snapshot = MetricsSnapshot.Create(
            DateTimeOffset.UtcNow,
            cpus: new[]
            {
                new HardwareDevice
                {
                    DeviceId = "/intelcpu/0",
                    DisplayName = "Intel Core i7",
                    Vendor = "Intel",
                    DeviceClass = DeviceClass.Cpu,
                },
            },
            gpus: new[]
            {
                new HardwareDevice
                {
                    DeviceId = "/gpu-nvidia/0",
                    DisplayName = "Test GPU",
                    Vendor = "NVIDIA",
                    DeviceClass = DeviceClass.Gpu,
                    GpuIntegration = GpuIntegration.Discrete,
                    PciDeviceKey = "VEN_10DE&DEV_1E91",
                    InstanceId = "instance-1",
                },
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "/gpu-nvidia/0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(42, "%", "LHM"),
                },
            },
            gpuLoadPercent: Measurement.AvailableValue(42, "%", "LHM"));

        var text = DiagnosticInventory.Build(snapshot);

        Assert.Contains("Test GPU", text);
        Assert.Contains("VEN_10DE&DEV_1E91", text);
        Assert.Contains("LoadPercent", text);
        Assert.Contains("gpu_load_percent", text);
    }

    [Fact]
    public void TheInventory_OfNoSnapshot_SaysSoRatherThanFailing()
    {
        var text = DiagnosticInventory.Build(null);

        Assert.Contains("No snapshot", text);
    }

    [Fact]
    public void TheInventory_IsWrittenOnlyWhenAsked()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "inventory.txt");

        try
        {
            DiagnosticInventory.Write(null, path);

            Assert.True(File.Exists(path));
            Assert.Contains("SystemMonitor diagnostic inventory", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    // ------------------------------------------------------------------
    // The startup opt-in file
    // ------------------------------------------------------------------

    [Fact]
    public void StartupOptIn_TrueFile_OptsIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            File.WriteAllText(path, "{ \"Enabled\": true }");

            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.True(enabled);
            Assert.True(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_FalseFile_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            File.WriteAllText(path, "{ \"Enabled\": false }");

            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_AbsentFile_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_MalformedFile_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            File.WriteAllText(path, "{ this is not json ");

            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_MissingEnabledProperty_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            File.WriteAllText(path, "{ }");

            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_NonBooleanEnabledValue_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            File.WriteAllText(path, "{ \"Enabled\": \"yes\" }");

            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_WhenTheFileReadFails_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        File.WriteAllText(path, "{ \"Enabled\": true }");

        SetOptInFileReader(_ => throw new IOException("simulated read failure"));
        try
        {
            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            RestoreOptInFileReader();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StartupOptIn_WhenTheFileReadIsUnauthorized_DoesNotOptIn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        File.WriteAllText(path, "{ \"Enabled\": true }");

        SetOptInFileReader(_ => throw new UnauthorizedAccessException("simulated access failure"));
        try
        {
            var enabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out var optedIn);

            Assert.False(enabled);
            Assert.False(optedIn);
        }
        finally
        {
            RestoreOptInFileReader();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheEnvironmentOptsInEvenWhenTheFileReadFails()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        File.WriteAllText(path, "{ \"Enabled\": true }");

        SetOptInFileReader(_ => throw new IOException("simulated read failure"));
        SaveDiagnosticEnv();
        try
        {
            var fileOptInEnabled = false;
            var fileEnabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out fileOptInEnabled);

            Assert.False(fileOptInEnabled);
            Assert.False(fileEnabled);

            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
            try
            {
                Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled, "1"));
            }
            finally
            {
                RestoreDiagnosticEnv();
            }
        }
        finally
        {
            RestoreOptInFileReader();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheEnvironmentOptsInEvenWhenTheFileReadIsUnauthorized()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        File.WriteAllText(path, "{ \"Enabled\": true }");

        SetOptInFileReader(_ => throw new UnauthorizedAccessException("simulated access failure"));
        SaveDiagnosticEnv();
        try
        {
            var fileOptInEnabled = false;
            var fileEnabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out fileOptInEnabled);

            Assert.False(fileOptInEnabled);
            Assert.False(fileEnabled);

            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "yes", EnvironmentVariableTarget.Process);
            try
            {
                Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled, "yes"));
            }
            finally
            {
                RestoreDiagnosticEnv();
            }
        }
        finally
        {
            RestoreOptInFileReader();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Initialization_WhenInitiallyDisabled_RemainsDisabled_AfterInputsBecomeEnabled()
    {
        var savedInitialized = GetInitializedState();
        SetInitializedState(false);
        SaveDiagnosticEnv();

        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-init-disabled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var optInPath = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        var logPath = Path.Combine(directory, "systemmonitor.log");
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Debug };
        var sink = new InMemoryDiagnosticSink();
        log.AddSink(sink);
        InstallCountingOptInFileReader();

        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
        try
        {
            // First initialization: not opted in, so the routine log stays off.
            Assert.False(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
            Assert.False(log.Enabled);
            Assert.Empty(sink.Events);
            var readsAfterFirstDisable = _optInFileReaderInvocationCount;

            // The inputs now opt in; a second initialization must retain the
            // first decision rather than re-reading the opt-in state.
            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
            try
            {
                Assert.False(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
                Assert.False(log.Enabled);
                Assert.Empty(sink.Events);
            }
            finally
            {
                Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
            }

            // The second initialization must not have re-read the opt-in file.
            Assert.Equal(readsAfterFirstDisable, _optInFileReaderInvocationCount);
        }
        finally
        {
            RestoreDiagnosticEnv();
            RestoreOptInFileReader();
            SetInitializedState(savedInitialized);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Initialization_WhenInitiallyEnabled_RemainsEnabled_AfterInputsBecomeDisabled()
    {
        var savedInitialized = GetInitializedState();
        SetInitializedState(false);
        SaveDiagnosticEnv();

        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-init-enabled-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var optInPath = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        var logPath = Path.Combine(directory, "systemmonitor.log");
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Debug };
        var sink = new InMemoryDiagnosticSink();
        log.AddSink(sink);
        InstallCountingOptInFileReader();

        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
        try
        {
            // First initialization: opted in through the environment, so the
            // routine log starts. Use a local log so the shared process log is
            // not mutated for the rest of the suite.
            Assert.True(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
            Assert.True(log.Enabled);
            Assert.NotEmpty(sink.Events);

            // The inputs now opt out; a second initialization must retain the
            // first decision rather than re-reading the opt-in state.
            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
            try
            {
                Assert.True(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
                Assert.True(log.Enabled);
                Assert.NotEmpty(sink.Events);
            }
            finally
            {
                Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
            }
        }
        finally
        {
            RestoreDiagnosticEnv();
            RestoreOptInFileReader();
            SetInitializedState(savedInitialized);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Initialization_FileDisabledThenEnabled_RetainsDisabledDecision()
    {
        var savedInitialized = GetInitializedState();
        SetInitializedState(false);
        SaveDiagnosticEnv();

        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-init-file-dis-then-en-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var optInPath = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        var logPath = Path.Combine(directory, "systemmonitor.log");
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Debug };
        var sink = new InMemoryDiagnosticSink();
        log.AddSink(sink);
        InstallCountingOptInFileReader();

        // File initially disabled, env unset.
        File.WriteAllText(optInPath, "{ \"Enabled\": false }");
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
        try
        {
            // First initialization: file says false, env unset -> disabled.
            Assert.False(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
            Assert.False(log.Enabled);
            Assert.Empty(sink.Events);
            var readsAfterFirst = _optInFileReaderInvocationCount;

            // Rewrite file to enabled; second initialization must retain disabled decision.
            File.WriteAllText(optInPath, "{ \"Enabled\": true }");
            try
            {
                Assert.False(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
                Assert.False(log.Enabled);
                Assert.Empty(sink.Events);
            }
            finally
            {
                // No env change to restore.
            }

            // Second init must not have re-read the file.
            Assert.Equal(readsAfterFirst, _optInFileReaderInvocationCount);
        }
        finally
        {
            RestoreDiagnosticEnv();
            RestoreOptInFileReader();
            SetInitializedState(savedInitialized);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Initialization_FileEnabledThenDisabled_RetainsEnabledDecision()
    {
        var savedInitialized = GetInitializedState();
        SetInitializedState(false);
        SaveDiagnosticEnv();

        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-init-file-en-then-dis-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var optInPath = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        var logPath = Path.Combine(directory, "systemmonitor.log");
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Debug };
        var sink = new InMemoryDiagnosticSink();
        log.AddSink(sink);
        InstallCountingOptInFileReader();

        // File initially enabled, env unset.
        File.WriteAllText(optInPath, "{ \"Enabled\": true }");
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, null, EnvironmentVariableTarget.Process);
        try
        {
            // First initialization: file says true, env unset -> enabled.
            Assert.True(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
            Assert.True(log.Enabled);
            Assert.NotEmpty(sink.Events);
            var readsAfterFirst = _optInFileReaderInvocationCount;

            // Rewrite file to disabled; second initialization must retain enabled decision.
            File.WriteAllText(optInPath, "{ \"Enabled\": false }");
            try
            {
                Assert.True(DiagnosticHost.TryStartRoutineLog(path: optInPath, log: log, logPath: logPath));
                Assert.True(log.Enabled);
                Assert.NotEmpty(sink.Events);
            }
            finally
            {
                // No env change to restore.
            }

            // Second init must not have re-read the file.
            Assert.Equal(readsAfterFirst, _optInFileReaderInvocationCount);
        }
        finally
        {
            RestoreDiagnosticEnv();
            RestoreOptInFileReader();
            SetInitializedState(savedInitialized);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void ResetDiagnosticHostInitializationState()
    {
        // Test-only reset of the private read-once flag so each initialization
        // scenario starts from a fresh provider-process state. This is test
        // setup, not a production reset hook.
        var field = typeof(DiagnosticHost).GetField(
            "_initialized",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(null, false);
    }

    private static bool GetInitializedState()
    {
        var field = typeof(DiagnosticHost).GetField(
            "_initialized",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return (bool)field!.GetValue(null)!;
    }

    private static void SetInitializedState(bool value)
    {
        var field = typeof(DiagnosticHost).GetField(
            "_initialized",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(null, value);
    }


    [Fact]
    public void EnvironmentOptIn_AcceptsTheTruthySpellings()
    {
        SaveDiagnosticEnv();
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
        try
        {
            Assert.True(DiagnosticHost.IsEnvironmentOptedIn("1"));
            Assert.True(DiagnosticHost.IsEnvironmentOptedIn("true"));
            Assert.True(DiagnosticHost.IsEnvironmentOptedIn("on"));
            Assert.True(DiagnosticHost.IsEnvironmentOptedIn("yes"));
        }
        finally
        {
            RestoreDiagnosticEnv();
        }
    }

    [Fact]
    public void EnvironmentOptIn_RejectsTheFalsySpellings()
    {
        SaveDiagnosticEnv();
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "0", EnvironmentVariableTarget.Process);
        try
        {
            Assert.False(DiagnosticHost.IsEnvironmentOptedIn("0"));
            Assert.False(DiagnosticHost.IsEnvironmentOptedIn("false"));
            Assert.False(DiagnosticHost.IsEnvironmentOptedIn("off"));
            Assert.False(DiagnosticHost.IsEnvironmentOptedIn("no"));
        }
        finally
        {
            RestoreDiagnosticEnv();
        }
    }

    // ------------------------------------------------------------------
    // Combined environment / file opt-in
    // ------------------------------------------------------------------

    [Fact]
    public void TheCombinedOptIn_IsOffWhenNeitherFileNorEnvironmentOptIn()
    {
        Assert.False(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled: false, environmentOptInValue: null));
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheFileOptsIn()
    {
        Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled: true, environmentOptInValue: null));
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheEnvironmentOptsIn()
    {
        SaveDiagnosticEnv();
        Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
        try
        {
            Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled: false, environmentOptInValue: "1"));
        }
        finally
        {
            RestoreDiagnosticEnv();
        }
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenBothFileAndEnvironmentOptIn()
    {
        Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled: true, environmentOptInValue: "1"));
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheEnvironmentOptsInEvenWithAnAbsentFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");

        try
        {
            var fileOptInEnabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out _);

            SaveDiagnosticEnv();
            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "true", EnvironmentVariableTarget.Process);
            try
            {
                Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled, "true"));
            }
            finally
            {
                RestoreDiagnosticEnv();
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheCombinedOptIn_IsOnWhenTheEnvironmentOptsInEvenWithAMalformedFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-diag-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "systemmonitor-startup-diagnostics.json");
        File.WriteAllText(path, "{ this is not json ");

        try
        {
            var fileOptInEnabled = DiagnosticHost.TryReadStartupOptInEnabled(path, out _);

            Assert.False(fileOptInEnabled);

            SaveDiagnosticEnv();
            Environment.SetEnvironmentVariable(DiagnosticHost.OptInEnvironmentVariable, "1", EnvironmentVariableTarget.Process);
            try
            {
                Assert.True(DiagnosticHost.ShouldEnableRoutineLog(fileOptInEnabled, "1"));
            }
            finally
            {
                RestoreDiagnosticEnv();
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    // ------------------------------------------------------------------
    // The opt-in switch
    // ------------------------------------------------------------------

    [Fact]
    public void TheExportSwitch_IsFoundInBothForms()
    {
        Assert.True(DiagnosticHost.TryGetExportRequest(
            new[] { "--export-diagnostics", "out.txt" }, out var path));
        Assert.Equal("out.txt", path);

        Assert.True(DiagnosticHost.TryGetExportRequest(
            new[] { "--export-diagnostics=out2.txt" }, out var path2));
        Assert.Equal("out2.txt", path2);
    }

    [Fact]
    public void WithoutTheExportSwitch_NoExportIsRequested()
    {
        Assert.False(DiagnosticHost.TryGetExportRequest(
            new[] { "-RegisterProcessAsComServer" }, out var path));
        Assert.Null(path);
    }

    [Fact]
    public void TheLogStartLine_DoesNotLeakTheLogPath()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        // The log file's own path contains the user's account name, so the
        // start line reports only the file's name.
        var path = Path.Combine("C:\\Users\\someone\\AppData\\Local", "systemmonitor.log");

        DiagnosticHost.WriteLogStartLine(log, path);

        var e = Assert.Single(sink.Events);
        Assert.DoesNotContain("someone", e.Detail);
        Assert.DoesNotContain("Users", e.Detail);
        Assert.Contains("systemmonitor.log", e.Detail);
    }

    [Fact]
    public void TheLogStartLine_IncludesBuildProcessCorrelation()
    {
        var sink = new InMemoryDiagnosticSink();
        var log = new DiagnosticLog();
        log.AddSink(sink);

        DiagnosticHost.WriteLogStartLine(log, "systemmonitor.log");

        var e = Assert.Single(sink.Events);
        Assert.Contains("systemmonitor.log", e.Detail);
        Assert.Contains("version=", e.Detail);
        // No build-info.json next to the test host: stamp is "build unknown".
        Assert.Contains("build unknown", e.Detail);
        Assert.Contains("pid=", e.Detail);
        Assert.Contains("arch=", e.Detail);
        Assert.Contains("utc_start=", e.Detail);
    }

    [Fact]
    public void OptingIn_RecordsTheSuccessfulCollectionEventsToo()
    {
        // A user who opts in wants to know what the widget is doing, not
        // only what went wrong. The successful collection events are
        // recorded at Debug level, so opting in has to lower the threshold.
        var log = new DiagnosticLog { MinimumLevel = DiagnosticLevel.Info };
        var sink = new InMemoryDiagnosticSink();
        log.AddSink(sink);

        log.Debug("collector", "cpu-load", "ok");
        Assert.Empty(sink.Events);

        log.MinimumLevel = DiagnosticLevel.Debug;
        log.Debug("collector", "cpu-load", "ok");

        Assert.Single(sink.Events);
    }
}

/// <summary>
/// Tests for <see cref="BuildStamp.FormatBuildStamp"/> — the pure
/// parse/format helper for the build-info.json provenance stamp.
/// </summary>
public sealed class BuildStampTests
{
    [Fact]
    public void CleanStamp_FormatsShortHash()
    {
        var json = """{"packageVersion":"0.1.14.0","commit":"abc1234deadbeef","commitShort":"abc1234","branch":"fix/x","dirty":false,"builtAtUtc":"2026-12-14T00:00:00Z","runtime":"win-x64"}""";
        Assert.Equal("build abc1234", BuildStamp.FormatBuildStamp(json));
    }

    [Fact]
    public void DirtyStamp_AppendsDirtySuffix()
    {
        var json = """{"commitShort":"abc1234","dirty":true}""";
        Assert.Equal("build abc1234-dirty", BuildStamp.FormatBuildStamp(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"commitShort":""}""")]
    [InlineData("""{"commitShort":123}""")]
    [InlineData("""[]""")]
    public void UnusableStamp_IsUnknown(string? json)
    {
        Assert.Equal("build unknown", BuildStamp.FormatBuildStamp(json));
    }

    [Fact]
    public void MissingDirtyField_TreatedAsClean()
    {
        Assert.Equal("build abc1234", BuildStamp.FormatBuildStamp("""{"commitShort":"abc1234"}"""));
    }
}
