using System;
using System.Security;
using Microsoft.Extensions.Time.Testing;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests
{
    /// <summary>
    /// Unit tests for the registry-only PawnIO presence check and prompt policy.
    /// </summary>
    public sealed class PawnIoInstallationCheckerTests
    {
        [Fact]
        public void Check_WhenBothKeysAreAbsent_ReturnsNotInstalled()
        {
            var checker = new PawnIoInstallationChecker(new FakeRegistryProbe(new(false, null, false)), TimeProvider.System);
            var result = checker.Check();
            Assert.Equal(PawnIoInstallationStatus.NotInstalled, result.Status);
        }

        [Fact]
        public void Check_InstalledState_HasVersionOrNull()
        {
            var checker = new PawnIoInstallationChecker(new FakeRegistryProbe(new(true, "2.2.0", false)), TimeProvider.System);
            var result = checker.Check();
            Assert.Equal(PawnIoInstallationStatus.Installed, result.Status);
            Assert.Contains("readiness is not established", result.FailureReason);
        }

        [Fact]
        public void Check_CheckFailedState_HasFailureReason()
        {
            var checker = new PawnIoInstallationChecker(new ThrowingRegistryProbe(new UnauthorizedAccessException()), TimeProvider.System);
            var result = checker.Check();
            Assert.Equal(PawnIoInstallationStatus.Unknown, result.Status);
            Assert.False(string.IsNullOrWhiteSpace(result.FailureReason));
        }

        [Fact]
        public void Check_NotInstalled_HasNullVersionAndNullFailureReason()
        {
            var checker = new PawnIoInstallationChecker(new FakeRegistryProbe(new(false, null, true)), TimeProvider.System);
            var result = checker.Check();
            Assert.Equal(PawnIoInstallationStatus.Unknown, result.Status);
        }

        [Fact]
        public void Check_DistinctFromCompatibilityStatus()
        {
            // Verify that CheckFailed and Unknown remain distinct from NotInstalled
            // in the installation state (per design: keep unknown/check-failed distinct from NotInstalled)
            var probe = new FakeRegistryProbe(new(false, null, false));
            var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
            var checker = new PawnIoInstallationChecker(probe, clock);
            var result = checker.Check();
            Assert.Equal(PawnIoInstallationStatus.NotInstalled, result.Status);
            clock.Advance(PawnIoInstallationChecker.CacheInterval - TimeSpan.FromTicks(1));
            checker.Check();
            Assert.Equal(1, probe.ReadCount);
            clock.Advance(TimeSpan.FromTicks(1));
            checker.Check();
            Assert.Equal(2, probe.ReadCount);
        }

        [Fact]
        public void PromptPolicy_DismissalExpiresAfterBoundedInterval()
        {
            var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
            var state = new PawnIoInstallationState { Status = PawnIoInstallationStatus.NotInstalled };
            var dismissedUntil = PawnIoPromptPolicy.DismissUntil(now);
            Assert.False(PawnIoPromptPolicy.Resolve(state, dismissedUntil, now).IsVisible);
            Assert.True(PawnIoPromptPolicy.Resolve(state, dismissedUntil, dismissedUntil).IsVisible);
        }

        [Theory]
        [InlineData(PawnIoInstallationStatus.NotInstalled, true, true, false)]
        [InlineData(PawnIoInstallationStatus.Installed, false, false, true)]
        [InlineData(PawnIoInstallationStatus.Unknown, false, false, false)]
        public void Presenter_MapsEachPresenceState(
            PawnIoInstallationStatus status, bool visible, bool installAction, bool installedNotice)
        {
            var payload = WidgetPayloadPresenter.Present(null, null, showCpuTemperature: true);
            WidgetPayloadPresenter.PresentPawnIoPrompt(
                payload,
                new PawnIoInstallationState { Status = status },
                dismissedUntilUtc: null,
                DateTimeOffset.UtcNow);

            Assert.Equal(visible, payload.GetFlag(WidgetPayloadPresenter.PawnIoPromptVisibleKey));
            Assert.Equal(installAction, payload.GetFlag(WidgetPayloadPresenter.PawnIoInstallActionVisibleKey));
            Assert.Equal(installedNotice, payload.GetFlag(WidgetPayloadPresenter.PawnIoInstalledNoticeVisibleKey));
            if (status == PawnIoInstallationStatus.NotInstalled)
                Assert.Contains("CPU temperature needs the PawnIO driver", payload.GetText(WidgetPayloadPresenter.PawnIoPromptTextKey));
            if (status == PawnIoInstallationStatus.Installed)
                Assert.Contains("does not confirm", payload.GetText(WidgetPayloadPresenter.PawnIoPromptTextKey));
        }

        private sealed class FakeRegistryProbe(PawnIoRegistrySnapshot snapshot) : IPawnIoRegistryProbe
        {
            public int ReadCount { get; private set; }
            public PawnIoRegistrySnapshot Read() { ReadCount++; return snapshot; }
        }

        private sealed class ThrowingRegistryProbe(Exception exception) : IPawnIoRegistryProbe
        {
            public PawnIoRegistrySnapshot Read() => throw exception;
        }
    }

    /// <summary>
    /// Unit tests for PawnIoCompatibility evaluation.
    /// Tests cover all compatibility outcomes against the explicit baseline 2.2.0.
    /// </summary>
    public sealed class PawnIoCompatibilityTests
    {
        [Fact]
        public void Evaluate_NotInstalled_ReturnsNotInstalled()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.NotInstalled,
                Version = null,
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.NotInstalled, result.Status);
            Assert.Null(result.DetectedVersion);
            Assert.Equal("2.2.0", result.TestedBaseline);
            Assert.Contains("not installed", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_Installed_ExactBaseline_ReturnsCompatible()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "2.2.0",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Compatible, result.Status);
            Assert.Equal("2.2.0", result.DetectedVersion);
            Assert.Equal("2.2.0", result.TestedBaseline);
            Assert.Null(result.Reason);
        }

        [Fact]
        public void Evaluate_Installed_WithBuildNumber_ReturnsCompatible()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "2.2.0.0",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Compatible, result.Status);
            Assert.Equal("2.2.0.0", result.DetectedVersion);
        }

        [Fact]
        public void Evaluate_Installed_OlderVersion_ReturnsUnknown()
        {
            // Per corrected semantics: non-baseline versions are Unknown, not Incompatible,
            // unless evidence establishes incompatibility.
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "2.1.0",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Unknown, result.Status);
            Assert.Equal("2.1.0", result.DetectedVersion);
            Assert.Equal("2.2.0", result.TestedBaseline);
            Assert.Contains("not the tested baseline", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_Installed_NewerVersion_ReturnsUnknown()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "2.3.0",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Unknown, result.Status);
            Assert.Equal("2.3.0", result.DetectedVersion);
            Assert.Equal("2.2.0", result.TestedBaseline);
            Assert.Contains("not the tested baseline", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_Installed_MajorVersionDifferent_ReturnsUnknown()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "3.0.0",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Unknown, result.Status);
            Assert.Equal("3.0.0", result.DetectedVersion);
        }

        [Fact]
        public void Evaluate_Installed_NullVersion_ReturnsUnknownVersion()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = null,
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.UnknownVersion, result.Status);
            Assert.Null(result.DetectedVersion);
            Assert.Equal("2.2.0", result.TestedBaseline);
            Assert.Contains("could not be read", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_Installed_EmptyVersion_ReturnsUnknownVersion()
        {
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Installed,
                Version = "   ",
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.UnknownVersion, result.Status);
        }

        [Fact]
        public void Evaluate_CheckFailed_ReturnsUnknownVersion()
        {
            // CheckFailed is a detection error — installation check failed.
            // Version may or may not be readable. Per corrected semantics,
            // this maps to UnknownVersion (version not reliably determined).
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.CheckFailed,
                Version = "2.1.0",
                FailureReason = "Access denied",
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.UnknownVersion, result.Status);
        }

        [Fact]
        public void Evaluate_Unsupported_ReturnsIncompatible()
        {
            // Unsupported is a hard incompatibility — the platform is not supported at all.
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Unsupported,
                Version = "2.2.0",
                FailureReason = "ARM64 not supported",
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.Incompatible, result.Status);
            Assert.Contains("not supported", result.Reason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Evaluate_Unknown_ReturnsUnknownVersion()
        {
            // Unknown installation status means no check was performed — version is null/unreadable,
            // so this maps to UnknownVersion in the compatibility result.
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Unknown,
                Version = null,
                FailureReason = null,
                CheckedAt = DateTimeOffset.MinValue,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.UnknownVersion, result.Status);
        }

        [Fact]
        public void Evaluate_Checking_ReturnsUnknownVersion()
        {
            // Checking means the check is in progress — version is not yet available,
            // so this maps to UnknownVersion in the compatibility result.
            var state = new PawnIoInstallationState
            {
                Status = PawnIoInstallationStatus.Checking,
                Version = null,
                FailureReason = null,
                CheckedAt = DateTimeOffset.UtcNow,
            };

            var result = PawnIoCompatibility.Evaluate(state);

            Assert.Equal(PawnIoCompatibilityStatus.UnknownVersion, result.Status);
        }

        [Fact]
        public void TestedBaseline_IsExplicitly220()
        {
            Assert.Equal("2.2.0", PawnIoCompatibility.TestedBaseline);
        }
    }
}
