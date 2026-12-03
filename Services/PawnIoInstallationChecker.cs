using System;
using Microsoft.Win32;
using System_Monitor.Models;

namespace System_Monitor.Services
{
    internal readonly record struct PawnIoRegistrySnapshot(
        bool UninstallKeyExists,
        string? DisplayVersion,
        bool ServiceKeyExists);

    internal interface IPawnIoRegistryProbe
    {
        PawnIoRegistrySnapshot Read();
    }

    internal sealed class PawnIoRegistryProbe : IPawnIoRegistryProbe
    {
        private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
        private const string ServicePath = @"SYSTEM\CurrentControlSet\Services\PawnIO";

        public PawnIoRegistrySnapshot Read()
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var uninstallKey = baseKey.OpenSubKey(UninstallPath, writable: false);
            using var serviceKey = baseKey.OpenSubKey(ServicePath, writable: false);
            return new PawnIoRegistrySnapshot(
                uninstallKey is not null,
                uninstallKey?.GetValue("DisplayVersion")?.ToString(),
                serviceKey is not null);
        }
    }

    /// <summary>
    /// Read-only, registry-only PawnIO registration check. A registered
    /// version is evidence of installation metadata, not proof the driver
    /// is loaded or that CPU temperature can be read.
    /// </summary>
    public sealed class PawnIoInstallationChecker : IPawnIoInstallationChecker
    {
        public static readonly TimeSpan CacheInterval = TimeSpan.FromMinutes(5);

        private readonly object _gate = new();
        private readonly IPawnIoRegistryProbe _probe;
        private readonly TimeProvider _clock;
        private readonly TimeSpan _cacheInterval;
        private PawnIoInstallationState? _cached;
        private DateTimeOffset _cacheExpiresAt;

        public PawnIoInstallationChecker()
            : this(new PawnIoRegistryProbe(), TimeProvider.System, CacheInterval)
        {
        }

        internal PawnIoInstallationChecker(IPawnIoRegistryProbe probe, TimeProvider clock, TimeSpan? cacheInterval = null)
        {
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _cacheInterval = cacheInterval ?? CacheInterval;
        }

        public PawnIoInstallationState Check()
        {
            lock (_gate)
            {
                var now = _clock.GetUtcNow();
                if (_cached is not null && now < _cacheExpiresAt)
                    return _cached;

                PawnIoInstallationState state;
                try
                {
                    var snapshot = _probe.Read();
                    if (Version.TryParse(snapshot.DisplayVersion, out var version) && version != new Version(0, 0))
                    {
                        state = new PawnIoInstallationState
                        {
                            Status = PawnIoInstallationStatus.Installed,
                            Version = snapshot.DisplayVersion,
                            FailureReason = "Registry registration found; driver readiness is not established.",
                            CheckedAt = now,
                        };
                    }
                    else if (!snapshot.UninstallKeyExists && !snapshot.ServiceKeyExists)
                    {
                        state = new PawnIoInstallationState
                        {
                            Status = PawnIoInstallationStatus.NotInstalled,
                            CheckedAt = now,
                        };
                    }
                    else
                    {
                        // Missing or invalid uninstall metadata, or a service
                        // key by itself, cannot distinguish an incomplete or
                        // leftover registration from a working installation.
                        state = Unknown(now, "PawnIO registry metadata is incomplete or ambiguous.");
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or
                                           System.IO.IOException or PlatformNotSupportedException)
                {
                    state = Unknown(now, "PawnIO registry state could not be read.");
                }

                _cached = state;
                _cacheExpiresAt = now + _cacheInterval;
                return state;
            }
        }

        public void Invalidate()
        {
            lock (_gate)
            {
                _cached = null;
                _cacheExpiresAt = DateTimeOffset.MinValue;
            }
        }

        private static PawnIoInstallationState Unknown(DateTimeOffset now, string reason) => new()
        {
            Status = PawnIoInstallationStatus.Unknown,
            FailureReason = reason,
            CheckedAt = now,
        };
    }
}
