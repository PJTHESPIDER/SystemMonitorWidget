using System;
using System.IO;
using System.Text.Json;
using System_Monitor.Models;

namespace System_Monitor.Services
{
    /// <summary>
    /// Wires the diagnostic log to a destination and owns the opt-in
    /// decisions.
    ///
    /// <para><b>Opting in</b></para>
    ///
    /// <para>
    /// The routine log is off by default. A widget that runs inside the
    /// widget host has no console, so a log file is the only useful
    /// destination — and a file nobody asked for is litter. The user opts
    /// in explicitly, in one of two ways:
    /// </para>
    ///
    /// <list type="bullet">
    /// <item><description>
    /// The environment variable <c>SYSTEMMONITOR_DIAGNOSTICS</c> set to
    /// <c>1</c>, <c>true</c> or <c>on</c> turns on the routine log and
    /// writes it to the default log path.
    /// </description></item>
    /// <item><description>
    /// The command-line switch <c>--export-diagnostics &lt;path&gt;</c>
    /// writes the opt-in hardware inventory to the given path. The
    /// inventory is written on request whether or not the routine log is
    /// enabled.
    /// </description></item>
    /// </list>
    ///
    /// <para><b>Startup opt-in file</b></para>
    ///
    /// <para>
    /// A per-user opt-in file may turn the routine log on. It is read once,
    /// during <see cref="Initialize"/>, before diagnostic logging is
    /// configured, and the resulting decision applies for the lifetime of
    /// this provider process. An absent, disabled, malformed or unreadable
    /// file contributes false; it does not override an enabling environment
    /// opt-in.
    /// </para>
    ///
    /// <para><b>Where the log goes</b></para>
    ///
    /// <para>
    /// The default log path is under the user's local application data, in
    /// a <c>SystemMonitor</c> folder. It is per-user, so no elevation is
    /// required and the widget never writes outside the user's own profile.
    /// </para>
    /// </summary>
    public static class DiagnosticHost
    {
        /// <summary>
        /// The environment variable that opts in to the routine log.
        /// </summary>
        public const string OptInEnvironmentVariable = "SYSTEMMONITOR_DIAGNOSTICS";

        /// <summary>
        /// The command-line switch that requests an inventory export.
        /// </summary>
        public const string ExportSwitch = "--export-diagnostics";

        /// <summary>
        /// The name of the log file inside the diagnostics folder.
        /// </summary>
        public const string LogFileName = "systemmonitor.log";

        /// <summary>
        /// The name of the default inventory export file.
        /// </summary>
        public const string DefaultInventoryFileName = "systemmonitor-inventory.txt";

        /// <summary>
        /// The name of the file that can opt in to the routine log at
        /// startup. The file is read once, during
        /// <see cref="Initialize"/>, before diagnostic logging is
        /// configured; the decision then applies for the lifetime of the
        /// provider process.
        /// </summary>
        public const string StartupOptInFileName = "systemmonitor-startup-diagnostics.json";

        private static readonly object InitLock = new();
        private static bool _initialized;

        /// <summary>
        /// The log the process writes to. The same instance as
        /// <see cref="DiagnosticLog.Shared"/>, so every component's events
        /// land in one place.
        /// </summary>
        public static DiagnosticLog Log => DiagnosticLog.Shared;

        /// <summary>
        /// The default path of the routine log file.
        /// </summary>
        public static string DefaultLogPath => Path.Combine(
            DefaultDiagnosticsDirectory,
            LogFileName);

        /// <summary>
        /// The default path of the inventory export.
        /// </summary>
        public static string DefaultInventoryPath => Path.Combine(
            DefaultDiagnosticsDirectory,
            DefaultInventoryFileName);

        /// <summary>
        /// The path of the startup opt-in file inside the diagnostics
        /// folder.
        /// </summary>
        public static string StartupOptInPath => Path.Combine(
            DefaultDiagnosticsDirectory,
            StartupOptInFileName);

        /// <summary>
        /// The directory the diagnostics are written to.
        /// </summary>
        public static string DefaultDiagnosticsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SystemMonitor");

        /// <summary>
        /// True when the environment opts in to the routine log.
        /// </summary>
        public static bool IsOptedIn()
        {
            return IsEnvironmentOptedIn(Environment.GetEnvironmentVariable(OptInEnvironmentVariable));
        }

        /// <summary>
        /// True when the given environment value opts in to the routine
        /// log. The accepted truthy spellings are <c>1</c>, <c>true</c>,
        /// <c>on</c> and <c>yes</c>.
        /// </summary>
        /// <param name="value">The environment variable value, or null.</param>
        /// <returns>True when the environment opts in.</returns>
        internal static bool IsEnvironmentOptedIn(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            value = value.Trim();
            return value.Equals("1", StringComparison.Ordinal)
                || value.Equals("true", StringComparison.OrdinalIgnoreCase)
                || value.Equals("on", StringComparison.OrdinalIgnoreCase)
                || value.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The file read behind <see cref="TryReadStartupOptInEnabled"/>, as
        /// an internal seam so tests can exercise the exception boundary
        /// deterministically. Production reads the real file system; tests
        /// substitute a stub.
        /// </summary>
        internal static Func<string, string?> OptInFileReader = path =>
            string.IsNullOrWhiteSpace(path) || !File.Exists(path)
                ? null
                : File.ReadAllText(path);

        /// <summary>
        /// Reads the startup opt-in file and reports whether it opted in.
        ///
        /// <para>
        /// The read itself is fail-safe: an absent file, a malformed file, or
        /// a file that cannot be read or parsed contributes false. The result
        /// means "the file opted in", not merely "the file was read"; the
        /// caller combines it with the environment opt-in.
        /// </para>
        /// </summary>
        /// <param name="path">The opt-in file path, or null for the default.</param>
        /// <param name="enabled">True when the opt-in file opted in.</param>
        /// <returns>True when the opt-in file opted in; false otherwise.</returns>
        public static bool TryReadStartupOptInEnabled(string? path, out bool enabled)
        {
            enabled = false;

            var optInPath = path ?? StartupOptInPath;

            if (!File.Exists(optInPath))
                return false;

            try
            {
                var json = OptInFileReader(optInPath);
                using var document = JsonDocument.Parse(json ?? string.Empty);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return false;

                if (!document.RootElement.TryGetProperty("Enabled", out var enabledToken)
                    || enabledToken.ValueKind != JsonValueKind.True)
                {
                    return false;
                }

                enabled = true;
                return true;
            }
            catch
            {
                // A malformed or unreadable file contributes false. The
                // opt-in is opt-in: an unreadable file does not opt in.
                return false;
            }
        }

        /// <summary>
        /// Combines the startup opt-in file decision with the environment
        /// opt-in into the effective decision for the routine log.
        ///
        /// <para>
        /// The routine log is on when the user opted in through the startup
        /// file or through the environment. A file that did not opt in never
        /// overrides an enabling environment opt-in, and the environment
        /// never overrides a file that did opt in.
        /// </para>
        /// </summary>
        /// <param name="fileOptInEnabled">Whether the opt-in file opted in.</param>
        /// <param name="environmentOptInValue">The environment opt-in value, or null.</param>
        /// <returns>True when the routine log should be enabled.</returns>
        internal static bool ShouldEnableRoutineLog(bool fileOptInEnabled, string? environmentOptInValue)
            => fileOptInEnabled || IsEnvironmentOptedIn(environmentOptInValue);

        /// <summary>
        /// Starts the routine log when the user has opted in.
        ///
        /// <para>
        /// Calling this more than once is harmless: the sink is added only
        /// the first time, so the log does not receive every event twice.
        /// </para>
        /// </summary>
        /// <remarks>
        /// The startup opt-in file is read once, during the first call, and
        /// before the log is configured; the effective decision is retained
        /// for the lifetime of this provider process.
        /// </remarks>
        /// <param name="log">The log to configure, or null for the shared one.</param>
        /// <param name="logPath">The log file path, or null for the default.</param>
        /// <returns>
        /// True when the routine log is now enabled, false when the user has
        /// not opted in.
        /// </returns>
        public static bool Initialize(DiagnosticLog? log = null, string? logPath = null)
            => TryStartRoutineLog(log: log, logPath: logPath);

        /// <summary>
        /// Evaluates the startup opt-in file, combines it with the
        /// environment opt-in, and starts the routine log when opted in.
        ///
        /// <para>
        /// The file decision is read once, during the first call, before the
        /// log is configured, and retained for the lifetime of this provider
        /// process.
        /// </para>
        ///
        /// <para>
        /// An absent, disabled, malformed or unreadable file contributes
        /// false; it never overrides an enabling environment opt-in.
        /// </para>
        /// </summary>
        /// <param name="path">The opt-in file path, or null for the default.</param>
        /// <param name="log">The log to configure, or null for the shared one.</param>
        /// <param name="logPath">The log file path, or null for the default.</param>
        /// <returns>True when the routine log is now enabled, false when the user has not opted in.</returns>
        public static bool TryStartRoutineLog(
            string? path = null,
            DiagnosticLog? log = null,
            string? logPath = null)
        {
            var target = log ?? DiagnosticLog.Shared;

            lock (InitLock)
            {
                if (_initialized)
                    return target.Enabled;

                _initialized = true;

                var fileOptInEnabled = false;
                TryReadStartupOptInEnabled(path, out fileOptInEnabled);
                var optedIn = ShouldEnableRoutineLog(fileOptInEnabled, Environment.GetEnvironmentVariable(OptInEnvironmentVariable));

                if (!optedIn)
                {
                    // Not opted in: nothing is recorded, and nothing is
                    // written to disk.
                    target.Enabled = false;
                    return false;
                }

                var effectiveLogPath = logPath ?? DefaultLogPath;
                target.AddSink(new FileDiagnosticSink(effectiveLogPath));
                target.Enabled = true;

                // Opting in means wanting the whole picture, not just the
                // failures. The successful collection events are recorded at
                // Debug level, and without this they would never reach the
                // log — leaving the user with an empty file and no way to
                // tell "nothing failed" from "nothing ran".
                target.MinimumLevel = DiagnosticLevel.Debug;

                WriteLogStartLine(target, effectiveLogPath);

                return true;
            }
        }

        /// <summary>
        /// Records that the routine log has started.
        ///
        /// <para>
        /// Only the log file's name is recorded, never its full path: the
        /// path contains the user's account name, and a routine log has no
        /// reason to record it. The user knows where they opted in from.
        /// </para>
        /// </summary>
        /// <param name="log">The log to write to.</param>
        /// <param name="path">The full path of the log file.</param>
        public static void WriteLogStartLine(DiagnosticLog log, string path)
        {
            // Minimal build/process correlation header for the opt-in
            // routine log. The assembly version is informational only: it
            // does not by itself identify a commit, so callers must not
            // treat it as one.
            var assemblyVersion = typeof(DiagnosticHost).Assembly.GetName().Version?.ToString() ?? "unknown";
            var processId = Environment.ProcessId;
            var processArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString();
            var utcStart = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + "Z";
            var buildStamp = BuildStamp.ReadBuildStamp(AppContext.BaseDirectory);

            log.Info(
                "diagnostics",
                "log-start",
                "ok",
                detail: $"routine log enabled, writing to {Path.GetFileName(path)}; version={assemblyVersion}; {buildStamp}; pid={processId}; arch={processArchitecture}; utc_start={utcStart}");
        }

        /// <summary>
        /// Looks for the inventory-export switch in the command line.
        /// </summary>
        /// <param name="args">The command-line arguments.</param>
        /// <param name="path">The requested output path, or null when the switch was not present.</param>
        /// <returns>True when the switch was present.</returns>
        public static bool TryGetExportRequest(string[]? args, out string? path)
        {
            path = null;

            if (args is null)
                return false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg is null)
                    continue;

                if (arg.Equals(ExportSwitch, StringComparison.OrdinalIgnoreCase))
                {
                    // The next argument is the path, when there is one.
                    path = i + 1 < args.Length ? args[i + 1] : DefaultInventoryPath;
                    return true;
                }

                // Also accept the "--export-diagnostics=path" form.
                var prefix = ExportSwitch + "=";
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var value = arg.Substring(prefix.Length);
                    path = string.IsNullOrWhiteSpace(value) ? DefaultInventoryPath : value;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Writes the inventory export requested on the command line.
        ///
        /// <para>
        /// This is the only path that writes the inventory, and it runs
        /// only when the user passed the switch.
        /// </para>
        /// </summary>
        /// <param name="args">The command-line arguments.</param>
        /// <param name="snapshot">The snapshot to describe, or null.</param>
        /// <param name="log">The log to report the export to, or null.</param>
        /// <param name="sensorReport">
        /// The sensor backend's state and per-device traces, or null.
        /// </param>
        /// <returns>The path written, or null when no export was requested.</returns>
        public static string? ExportIfRequested(
            string[]? args,
            MetricsSnapshot? snapshot = null,
            DiagnosticLog? log = null,
            LhmSensorBackendReport? sensorReport = null)
        {
            if (!TryGetExportRequest(args, out var path) || path is null)
                return null;

            try
            {
                return DiagnosticInventory.Write(snapshot, path, log, sensorReport);
            }
            catch (Exception ex)
            {
                // The export is a diagnostic convenience: a failure to write
                // it must not prevent the widget from starting.
                (log ?? DiagnosticLog.Shared).Error(
                    "diagnostics",
                    "inventory-export",
                    "failed",
                    detail: ex.GetType().Name);
                return null;
            }
        }
    }
}
