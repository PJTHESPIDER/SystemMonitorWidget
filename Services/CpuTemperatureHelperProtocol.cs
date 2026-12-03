using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace System_Monitor.Services
{
    internal sealed record CpuTemperatureHelperMessage(
        int Version,
        long Sequence,
        DateTimeOffset ReadAtUtc,
        double? Celsius,
        string? SensorName,
        string Kind = "sample",
        uint? ProcessId = null,
        long? ProcessStartTimeUtcTicks = null);

    internal static class CpuTemperatureHelperProtocol
    {
        internal const int CurrentVersion = 1;
        internal const int MaximumLineBytes = 512;
        internal static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(15);
        internal static readonly TimeSpan FutureSkew = TimeSpan.FromSeconds(3);

        internal static byte[] Encode(CpuTemperatureHelperMessage message)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
            if (bytes.Length > MaximumLineBytes)
                throw new InvalidOperationException("Helper protocol message exceeds 512 bytes.");
            return bytes;
        }

        internal static bool TryDecode(
            ReadOnlySpan<byte> line,
            long previousSequence,
            DateTimeOffset now,
            out CpuTemperatureHelperMessage? message,
            out string error)
        {
            message = null;
            error = "Invalid helper message.";
            if (line.Length == 0 || line.Length > MaximumLineBytes)
            {
                error = "Helper message size is invalid.";
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(line.ToArray());
                var root = document.RootElement;
                if (!root.TryGetProperty("Version", out var versionElement) || !versionElement.TryGetInt32(out var version) || version != CurrentVersion)
                {
                    error = "Helper protocol version is unsupported.";
                    return false;
                }
                if (!root.TryGetProperty("Sequence", out var sequenceElement) || !sequenceElement.TryGetInt64(out var sequence) || sequence <= previousSequence)
                {
                    error = "Helper sequence is not increasing.";
                    return false;
                }
                if (!root.TryGetProperty("ReadAtUtc", out var timeElement) || !timeElement.TryGetDateTimeOffset(out var readAt))
                {
                    error = "Helper timestamp is invalid.";
                    return false;
                }
                if (readAt > now + FutureSkew || now - readAt > MaximumAge)
                {
                    error = "Helper sample timestamp is outside the accepted window.";
                    return false;
                }

                var kind = root.TryGetProperty("Kind", out var kindElement) ? kindElement.GetString() : "sample";
                var sensor = root.TryGetProperty("SensorName", out var sensorElement) && sensorElement.ValueKind == JsonValueKind.String
                    ? sensorElement.GetString()
                    : null;
                double? celsius = null;
                if (root.TryGetProperty("Celsius", out var temperatureElement) && temperatureElement.ValueKind != JsonValueKind.Null)
                {
                    if (!temperatureElement.TryGetDouble(out var parsed) || !double.IsFinite(parsed) || parsed <= 0 || parsed > 125)
                    {
                        error = "Helper temperature is outside the accepted range.";
                        return false;
                    }
                    celsius = parsed;
                }

                if (kind == "sample" && (celsius is null || string.IsNullOrWhiteSpace(sensor)))
                {
                    error = "Helper sample is incomplete.";
                    return false;
                }
                if (kind != "sample" && kind != "heartbeat" && kind != "error" && kind != "hello")
                {
                    error = "Helper message kind is unsupported.";
                    return false;
                }
                if (kind == "sample" && !LhmSensorSelection.CandidateNamesFor(LhmSensorKind.CpuTemperatureC)
                    .Contains(sensor, StringComparer.OrdinalIgnoreCase))
                {
                    error = "Helper sensor name is not an allowed CPU temperature sensor.";
                    return false;
                }
                uint? processId = root.TryGetProperty("ProcessId", out var pidElement) && pidElement.ValueKind == JsonValueKind.Number && pidElement.TryGetUInt32(out var parsedPid)
                    ? parsedPid : null;
                long? startTicks = root.TryGetProperty("ProcessStartTimeUtcTicks", out var startElement) && startElement.ValueKind == JsonValueKind.Number && startElement.TryGetInt64(out var parsedStart)
                    ? parsedStart : null;
                if (kind == "hello" && (processId is null || startTicks is null || string.IsNullOrWhiteSpace(sensor)))
                {
                    error = "Helper process identity is incomplete.";
                    return false;
                }
                if (kind == "error" && sensor is not ("DriverOpenFailed" or "NoCpuTemperatureSensor"))
                {
                    error = "Helper error code is unsupported.";
                    return false;
                }

                message = new CpuTemperatureHelperMessage(version, sequence, readAt, celsius, sensor, kind!, processId, startTicks);
                error = string.Empty;
                return true;
            }
            catch (JsonException)
            {
                error = "Helper message is not valid JSON.";
                return false;
            }
            catch (InvalidOperationException)
            {
                error = "Helper message fields are invalid.";
                return false;
            }
            catch (FormatException)
            {
                error = "Helper message fields are invalid.";
                return false;
            }
        }
    }

    internal sealed class CpuTemperatureHelperWatchdog
    {
        private readonly TimeSpan _timeout;
        private long _lastHeartbeatUtcTicks;

        internal CpuTemperatureHelperWatchdog(DateTimeOffset startedAtUtc, TimeSpan timeout)
        {
            if (timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout));
            _timeout = timeout;
            _lastHeartbeatUtcTicks = startedAtUtc.UtcDateTime.Ticks;
        }

        internal void RecordValidHeartbeat(DateTimeOffset receivedAtUtc) =>
            Interlocked.Exchange(ref _lastHeartbeatUtcTicks, receivedAtUtc.UtcDateTime.Ticks);

        internal bool HasExpired(DateTimeOffset nowUtc) =>
            nowUtc.UtcDateTime.Ticks - Interlocked.Read(ref _lastHeartbeatUtcTicks) >= _timeout.Ticks;
    }
}
