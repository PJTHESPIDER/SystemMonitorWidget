using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using System_Monitor.Models;
using System_Monitor.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;

internal static class Program
{
    private const int MaximumConsecutiveUnavailableSamples = 3;
    private static long _outSequence;
    private static long _inSequence;

    private static async Task<int> Main(string[] args)
    {
        var watchdog = new CpuTemperatureHelperWatchdog(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(15));
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
                if (watchdog.HasExpired(DateTimeOffset.UtcNow))
                    Environment.Exit(70);
            }
        });
        if (args.Length != 3 || !uint.TryParse(args[1], out var expectedWidgetPid) || !long.TryParse(args[2], out var expectedWidgetStartTicks))
            return 2;

        using var pipe = new NamedPipeClientStream(".", args[0], PipeDirection.InOut, PipeOptions.Asynchronous);
        using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
            if (!CpuTemperatureHelperNative.TryGetHelperServerProcessId(pipe.SafePipeHandle, out var serverPid) || serverPid != expectedWidgetPid)
                return 3;
            using var widget = Process.GetProcessById((int)serverPid);
            if (widget.SessionId != Process.GetCurrentProcess().SessionId || widget.StartTime.ToUniversalTime().Ticks != expectedWidgetStartTicks)
                return 4;
            using var helperIdentity = WindowsIdentity.GetCurrent();
            if (!string.Equals(helperIdentity.User?.Value, CpuTemperatureHelperNative.GetProcessUserSid(serverPid), StringComparison.OrdinalIgnoreCase))
                return 9;

            using (var helperProcess = Process.GetCurrentProcess())
            {
                await WriteMessageAsync(pipe, new CpuTemperatureHelperMessage(
                    1, Interlocked.Increment(ref _outSequence), DateTimeOffset.UtcNow, null, "helper", "hello",
                    (uint)helperProcess.Id, helperProcess.StartTime.ToUniversalTime().Ticks), CancellationToken.None).ConfigureAwait(false);
            }

            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = false,
                IsMemoryEnabled = false,
                IsMotherboardEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false,
                IsPowerMonitorEnabled = false,
            };

            try
            {
                computer.Open();
            }
            catch
            {
                await WriteMessageAsync(pipe, new CpuTemperatureHelperMessage(
                    1, Interlocked.Increment(ref _outSequence), DateTimeOffset.UtcNow, null, "DriverOpenFailed", "error"), CancellationToken.None);
                return 5;
            }

            using var sessionStop = new CancellationTokenSource();
            var heartbeatReader = Task.Run(() => ReadHeartbeatsAsync(pipe, watchdog, sessionStop.Token));
            var sampleLoop = RunCpuSamplingLoopAsync(pipe, computer, sessionStop.Token);
            try
            {
                var completed = await Task.WhenAny(heartbeatReader, sampleLoop).ConfigureAwait(false);
                if (completed == heartbeatReader)
                {
                    try { await heartbeatReader.ConfigureAwait(false); }
                    finally { sessionStop.Cancel(); }
                    try { await sampleLoop.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    return 0;
                }

                var result = await sampleLoop.ConfigureAwait(false);
                sessionStop.Cancel();
                await heartbeatReader.ConfigureAwait(false);
                return result;
            }
            finally
            {
                sessionStop.Cancel();
                try { await heartbeatReader.ConfigureAwait(false); } catch { }
                try { await sampleLoop.ConfigureAwait(false); } catch { }
                computer.Close();
            }
        }
        catch (OperationCanceledException)
        {
            return 7;
        }
        catch (IOException)
        {
            return 0;
        }
        catch
        {
            return 8;
        }
    }

    private static async Task<int> RunCpuSamplingLoopAsync(
        NamedPipeClientStream pipe,
        Computer computer,
        CancellationToken sessionStop)
    {
        var unavailableSamplePolicy = new CpuTemperatureUnavailableSamplePolicy(
            MaximumConsecutiveUnavailableSamples);
        while (true)
        {
            sessionStop.ThrowIfCancellationRequested();
            var devices = new List<LhmDeviceDescriptor>();
            foreach (var hardware in computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu))
            {
                UpdateCpuTree(hardware);
                var sensors = new List<LhmSensorDescriptor>();
                CollectCpuSensors(hardware, sensors);
                devices.Add(new LhmDeviceDescriptor
                {
                    DeviceId = hardware.Identifier?.ToString() ?? "cpu",
                    DisplayName = hardware.Name,
                    IsCpu = true,
                    Sensors = sensors,
                });
            }

            var projection = LhmSnapshotMapper.Project(devices);
            var reading = projection.Readings.FirstOrDefault(r => r.Metric == LhmSensorSelection.CpuTemperatureMetric)?.Measurement;
            if (reading?.Status == MeasurementStatus.Available && reading.Value is { } celsius && reading.Source is { } source)
            {
                unavailableSamplePolicy.RecordAvailable();
                var timestamp = reading.LastSuccessfulUpdate ?? DateTimeOffset.UtcNow;
                var sensorName = source[(source.LastIndexOf(':') + 1)..];
                await WriteMessageAsync(pipe, new CpuTemperatureHelperMessage(
                    1, Interlocked.Increment(ref _outSequence), timestamp, celsius, sensorName), sessionStop).ConfigureAwait(false);
            }
            else
            {
                if (unavailableSamplePolicy.RecordUnavailable())
                {
                    await WriteMessageAsync(pipe, new CpuTemperatureHelperMessage(
                        1, Interlocked.Increment(ref _outSequence), DateTimeOffset.UtcNow, null, "NoCpuTemperatureSensor", "error"), sessionStop).ConfigureAwait(false);
                    return 6;
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(2), sessionStop).ConfigureAwait(false);
        }
    }

    private static void UpdateCpuTree(IHardware hardware)
    {
        hardware.Update();
        foreach (var child in hardware.SubHardware)
            UpdateCpuTree(child);
    }

    private static void CollectCpuSensors(IHardware hardware, List<LhmSensorDescriptor> sensors)
    {
        foreach (var sensor in hardware.Sensors)
        {
            sensors.Add(new LhmSensorDescriptor
            {
                Name = sensor.Name,
                SensorType = sensor.SensorType.ToString(),
                Value = sensor.Value,
                Unit = sensor.SensorType == SensorType.Temperature ? LhmSensorUnit.Celsius : LhmSensorUnit.Unknown,
            });
        }
        foreach (var child in hardware.SubHardware)
            CollectCpuSensors(child, sensors);
    }

    private static async Task ReadHeartbeatsAsync(
        NamedPipeClientStream pipe,
        CpuTemperatureHelperWatchdog watchdog,
        CancellationToken sessionStop)
    {
        while (!sessionStop.IsCancellationRequested)
        {
            var line = await ReadLineAsync(pipe, sessionStop).ConfigureAwait(false);
            if (line is null)
                return;
            if (!CpuTemperatureHelperProtocol.TryDecode(line, _inSequence, DateTimeOffset.UtcNow, out var message, out _)
                || message!.Kind != "heartbeat")
                throw new InvalidDataException("Invalid client heartbeat.");
            _inSequence = message.Sequence;
            watchdog.RecordValidHeartbeat(DateTimeOffset.UtcNow);
        }
    }

    private static async Task WriteMessageAsync(Stream pipe, CpuTemperatureHelperMessage message, CancellationToken cancellationToken)
    {
        var bytes = CpuTemperatureHelperProtocol.Encode(message);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadLineAsync(Stream pipe, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var bytes = new MemoryStream();
        var one = new byte[1];
        while (bytes.Length <= CpuTemperatureHelperProtocol.MaximumLineBytes)
        {
            var count = await pipe.ReadAsync(one, timeout.Token).ConfigureAwait(false);
            if (count == 0)
                return bytes.Length == 0 ? null : throw new InvalidDataException("Partial line at pipe close.");
            if (one[0] == (byte)'\n')
                return bytes.ToArray();
            if (one[0] != (byte)'\r')
                bytes.WriteByte(one[0]);
        }
        throw new InvalidDataException("Line exceeded protocol size limit.");
    }
}
