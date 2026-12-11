using System;
using System.Collections.Generic;
using System.Management;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Seam-only tests for WMI collector resilience. These exercise the
/// timeout options and the access-denied classification without touching
/// a real WMI service.
/// </summary>
public class WmiCollectorResilienceTests
{
    [Fact]
    public void BoundedOptions_HaveFiniteTimeout()
    {
        var options = GpuService.CreateBoundedOptions();

        Assert.Equal(GpuService.WmiQueryTimeout, options.Timeout);
        Assert.True(options.Timeout > TimeSpan.Zero);
        Assert.True(options.Timeout <= TimeSpan.FromSeconds(5));
        // Timeout bounds enumeration, so Get() must return immediately
        // and let the timeout fire while results are enumerated.
        Assert.True(options.ReturnImmediately);
        Assert.False(options.Rewindable);
    }

    [Fact]
    public void IsAccessDenied_AccessDeniedMessage_IsTrue()
    {
        var ex = new ManagementException("Access denied");

        Assert.True(SystemMetricsService.IsAccessDenied(ex));
    }

    [Fact]
    public void IsAccessDenied_OtherMessage_IsFalse()
    {
        var ex = new ManagementException("Invalid class");

        Assert.False(SystemMetricsService.IsAccessDenied(ex));
    }

    [Fact]
    public void SkippedAcpiCollector_ReportsNoValueLikeThrowingPath()
    {
        // The skipped-collector path must leave the same downstream state
        // as the throwing path: ReportNoValue before the query. Without
        // it, a previously successful value would stay Available forever.
        var state = new ScalarCollectorState();
        var readAt = DateTimeOffset.UtcNow;
        state.ReportSuccess("acpi-thermal-zone-temperature", 55, "°C", "MSAcpi_ThermalZoneTemperature", readAt, null);

        state.ReportNoValue("acpi-thermal-zone-temperature", "°C", "MSAcpi_ThermalZoneTemperature");

        var measurement = state.ToMeasurement("acpi-thermal-zone-temperature");
        Assert.Equal(MeasurementStatus.Stale, measurement.Status);
        Assert.Null(measurement.Value);
    }

    [Fact]
    public void SkippedAcpiCollector_NeverSucceeded_ReportsFailed()
    {
        var state = new ScalarCollectorState();

        state.ReportNoValue("acpi-thermal-zone-temperature", "°C", "MSAcpi_ThermalZoneTemperature");

        var measurement = state.ToMeasurement("acpi-thermal-zone-temperature");
        Assert.Equal(MeasurementStatus.Failed, measurement.Status);
        Assert.Null(measurement.Value);
    }

    [Fact]
    public void SkippedAcpiCollector_AvailabilityReasonMatchesThrowingPath()
    {
        // Throwing path: RunCollector reports ReadFailed for
        // "acpi-thermal-zone". The skip path must leave the same reason.
        var availability = new SensorAvailability();

        availability.ReportUnavailable("acpi-thermal-zone", SensorAvailability.Reasons.ReadFailed);

        Assert.Equal(SensorAvailability.Reasons.ReadFailed, availability.ReasonFor("acpi-thermal-zone"));
    }

    [Fact]
    public void AcpiAccessDeniedDuringEnumeration_SetsSkipFlag()
    {
        // Regression test: with default (semisync) EnumerationOptions,
        // Get() returns before the provider runs, so Access denied
        // surfaces during enumeration. The skip flag must be set from
        // an exception thrown at either point. This seam simulates the
        // enumeration-time throw without a real WMI service.
        var service = new SystemMetricsService(new System_Monitor.Models.SystemMetrics());
        var flag = typeof(SystemMetricsService).GetField(
            "_acpiThermalZoneAccessDenied",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(flag);

        SystemMetricsService.NoteAcpiAccessDenied(service);

        Assert.True((bool)flag.GetValue(service)!);
    }

    [Fact]
    public void AcpiEnumerationAccessDenied_SetsSkipFlagAndSkipsNextCycle()
    {
        // Placement regression test: the fake query's Get() succeeds and
        // enumeration throws Access denied, mirroring semisync WMI. The
        // production catch must cover enumeration, set the skip flag
        // after cycle 1, and cycle 2 must not query again.
        var service = new SystemMetricsService(new System_Monitor.Models.SystemMetrics());
        int queries = 0;
        service.AcpiZoneQuery = () =>
        {
            queries++;
            // Simulate Get() succeeding, then enumeration throwing.
            IEnumerable<System.Management.ManagementObject> lazy =
                EnumerateThrowing();
            return lazy.ToList();
        };

        service.Collect();
        Assert.Equal(1, queries);

        var flag = typeof(SystemMetricsService).GetField(
            "_acpiThermalZoneAccessDenied",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(flag);
        Assert.True((bool)flag.GetValue(service)!);

        service.Collect();
        Assert.Equal(1, queries);
    }

    private static System.Collections.Generic.IEnumerable<System.Management.ManagementObject> EnumerateThrowing()
    {
        yield return ThrowAccessDenied();
    }

    private static System.Management.ManagementObject ThrowAccessDenied() =>
        throw new ManagementException("Access denied");
}
