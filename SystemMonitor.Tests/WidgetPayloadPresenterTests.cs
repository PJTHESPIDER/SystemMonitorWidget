using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Tests for the manufacturer-neutral widget payload.
///
/// <para>
/// These exercise the presenter against fixtures for every GPU vendor,
/// every device count, and every combination of missing sensors. A test
/// here proves the payload logic behaves correctly for a given input; it
/// does not prove that a real machine of that type produces those readings.
/// </para>
/// </summary>
public class WidgetPayloadPresenterTests
{
    private static readonly DateTimeOffset SampleTime =
        new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    // --- Fixture helpers -------------------------------------------------

    private static HardwareDevice Gpu(
        string deviceId,
        string name,
        string? vendor = null,
        GpuIntegration integration = GpuIntegration.Unknown,
        string? instanceId = null) =>
        new()
        {
            DeviceId = deviceId,
            DisplayName = name,
            Vendor = vendor,
            DeviceClass = DeviceClass.Gpu,
            GpuIntegration = integration,
            InstanceId = instanceId,
        };

    private static HardwareDevice Cpu(string deviceId, string name, string? vendor = null) =>
        new()
        {
            DeviceId = deviceId,
            DisplayName = name,
            Vendor = vendor,
            DeviceClass = DeviceClass.Cpu,
        };

    private static DeviceReading Read(string deviceId, string metric, double? value, string? unit = "%") =>
        new()
        {
            DeviceId = deviceId,
            Metric = metric,
            Measurement = value.HasValue
                ? Measurement.AvailableValue(value.Value, unit, "test")
                : Measurement.Unsupported("test"),
        };

    private static DeviceReading Failed(string deviceId, string metric) =>
        new() { DeviceId = deviceId, Metric = metric, Measurement = Measurement.Failed("test") };

    private static MetricsSnapshot Snapshot(
        IEnumerable<HardwareDevice>? cpus = null,
        IEnumerable<HardwareDevice>? gpus = null,
        IEnumerable<DeviceReading>? readings = null,
        DateTimeOffset? timestamp = null,
        IReadOnlyList<string>? gpuTrackedExtraInstanceIds = null,
        Measurement? cpuTemperatureC = null,
        Measurement? gpuVramUsedBytes = null,
        Measurement? gpuVramTotalBytes = null,
        string? gpuVramUsedDeviceId = null,
        string? gpuVramTotalDeviceId = null) =>
        MetricsSnapshot.Create(
            timestamp ?? SampleTime,
            cpus: cpus,
            gpus: gpus,
            readings: readings,
            gpuTrackedExtraInstanceIds: gpuTrackedExtraInstanceIds,
            cpuTemperatureC: cpuTemperatureC,
            gpuVramUsedBytes: gpuVramUsedBytes,
            gpuVramTotalBytes: gpuVramTotalBytes,
            gpuVramUsedDeviceId: gpuVramUsedDeviceId,
            gpuVramTotalDeviceId: gpuVramTotalDeviceId);

    // =====================================================================
    // Payload / template binding compatibility
    // =====================================================================

    /// <summary>
    /// Every template must bind only to names the payload produces. A
    /// template that references a name the payload does not carry would
    /// render as an empty string, which is indistinguishable from a real
    /// value.
    /// </summary>
    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void Template_BindsOnlyToNamesThePayloadProduces(WidgetLayoutSize size)
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot());
        var template = WidgetTemplates.BuildTemplate(size);

        var referenced = TemplateBindings.ExtractPropertyNames(template);

        Assert.NotEmpty(referenced);

        foreach (var name in referenced)
        {
            Assert.True(
                payload.Contains(name),
                $"The {size} template references '{name}', which the payload does not produce.");
        }
    }

    /// <summary>
    /// The same check for the empty payload: a template must still bind
    /// when there is nothing at all to show.
    /// </summary>
    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void Template_BindsOnlyToNamesTheEmptyPayloadProduces(WidgetLayoutSize size)
    {
        var payload = WidgetPayloadPresenter.Present(null);
        var template = WidgetTemplates.BuildTemplate(size);

        foreach (var name in TemplateBindings.ExtractPropertyNames(template))
        {
            Assert.True(
                payload.Contains(name),
                $"The {size} template references '{name}', which the empty payload does not produce.");
        }
    }

    /// <summary>
    /// Every size's template is valid JSON, and none of them carries a
    /// root-level action row.
    ///
    /// <para>
    /// The host renders that row as buttons after the card body, and the
    /// board does not scroll, so the row competes with the figures for the
    /// card's height and the overflow is clipped. Removing the row gives
    /// the body the whole card.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void Template_IsValidJsonAndCarriesNoActionRow(WidgetLayoutSize size)
    {
        var template = WidgetTemplates.BuildTemplate(size);

        using var document = JsonDocument.Parse(template);

        Assert.Equal("AdaptiveCard", document.RootElement.GetProperty("type").GetString());
        Assert.False(
            document.RootElement.TryGetProperty("actions", out _),
            $"The {size} template still carries an actions array.");
    }

    /// <summary>
    /// The payload serializes to JSON whose flags are real booleans, so a
    /// template's <c>$when</c> condition can evaluate them.
    /// </summary>
    [Fact]
    public void Payload_FlagsAreJsonBooleans()
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot());
        using var document = JsonDocument.Parse(payload.ToJson());

        Assert.Equal(
            JsonValueKind.True,
            document.RootElement.GetProperty(WidgetPayloadPresenter.GpuDevicePresentKey).ValueKind);

        Assert.Equal(
            JsonValueKind.True,
            document.RootElement.GetProperty(WidgetPayloadPresenter.ExtraAvailableKey(1)).ValueKind);

        Assert.Equal(
            JsonValueKind.String,
            document.RootElement.GetProperty(WidgetPayloadPresenter.GpuKey).ValueKind);
    }

    // =====================================================================
    // Vendor fixtures
    // =====================================================================

    [Fact]
    public void AmdOnly_NamesTheAmdCard()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "AMD Ryzen 9 5950X", "AMD") },
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-amd-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 12.0),
                Read("gpu0", "TemperatureC", 55.0, "°C"),
                Read("gpu0", "VramUsedBytes", 2_147_483_648.0, "B"),
                Read("gpu0", "VramTotalBytes", 12_884_901_888.0, "B"),
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("AMD Radeon RX 6700 XT", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal("AMD", payload.GetText(WidgetPayloadPresenter.GpuVendorKey));
        Assert.Equal("discrete", payload.GetText(WidgetPayloadPresenter.GpuIntegrationKey));
        Assert.Equal("12.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal("55.0°C", payload.GetText(WidgetPayloadPresenter.GpuTempKey));
    }

    [Fact]
    public void NvidiaOnly_NamesTheNvidiaCard()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H", "Intel") },
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 2070 Super", "NVIDIA", GpuIntegration.Unknown, "pci-nv-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 25.0),
                Read("gpu0", "TemperatureC", 61.0, "°C"),
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("NVIDIA GeForce RTX 2070 Super", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal("NVIDIA", payload.GetText(WidgetPayloadPresenter.GpuVendorKey));

        // The integration class is unknown for an NVIDIA card, so no
        // classification is shown at all.
        Assert.Equal(string.Empty, payload.GetText(WidgetPayloadPresenter.GpuIntegrationKey));
        Assert.DoesNotContain("integrated", payload.GetText(WidgetPayloadPresenter.GpuLabelKey));
        Assert.DoesNotContain("discrete", payload.GetText(WidgetPayloadPresenter.GpuLabelKey));
    }

    [Fact]
    public void IntelOnly_ShowsTheIntegratedClassBecauseItIsKnown()
    {
        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "Intel(R) UHD Graphics", "Intel", GpuIntegration.Integrated, "pci-intel-0") },
            readings: new[] { Read("gpu0", "LoadPercent", 7.0) });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("Intel(R) UHD Graphics", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal("integrated", payload.GetText(WidgetPayloadPresenter.GpuIntegrationKey));
        Assert.Contains("integrated", payload.GetText(WidgetPayloadPresenter.GpuLabelKey));
    }

    [Fact]
    public void Hybrid_PresentsTheDiscreteCardAndListsTheOtherOne()
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot());

        // The default policy prefers the discrete card.
        Assert.Equal("NVIDIA GeForce RTX 3080", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal("discrete", payload.GetText(WidgetPayloadPresenter.GpuIntegrationKey));

        // The integrated card is described as an additional device.
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuSectionPresentKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.ExtraAvailableKey(1)));
        Assert.Contains("Intel(R) UHD Graphics 630", payload.GetText(WidgetPayloadPresenter.ExtraKey(1)));
        Assert.Contains("integrated", payload.GetText(WidgetPayloadPresenter.ExtraKey(1)));
    }

    [Fact]
    public void NoGpu_ReportsNoDeviceAndNoValues()
    {
        var snapshot = Snapshot(cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuDevicePresentKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuSectionPresentKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuTempKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal(0, payload.GetText(WidgetPayloadPresenter.GpuExtrasKey).Length);
    }

    [Fact]
    public void CpuNameAndVendor_AreShownWhenKnown()
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot());

        Assert.Equal("Intel Core i7-10875H", payload.GetText(WidgetPayloadPresenter.CpuNameKey));
        Assert.Equal("Intel", payload.GetText(WidgetPayloadPresenter.CpuVendorKey));
    }

    [Fact]
    public void CpuNameAndVendor_AreUnavailableWhenUnknown()
    {
        var snapshot = Snapshot(cpus: new[] { Cpu("cpu0", "Unknown Processor", null) });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuVendorKey));
        Assert.Equal("Unknown Processor", payload.GetText(WidgetPayloadPresenter.CpuNameKey));
    }

    // =====================================================================
    // Long device names
    // =====================================================================

    [Fact]
    public void LongDeviceName_IsTruncatedSoItCannotOverflowTheLayout()
    {
        const string longName =
            "NVIDIA GeForce RTX 4080 SUPER Founders Edition Triple Fan Edition";

        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", longName, "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            readings: new[] { Read("gpu0", "LoadPercent", 10.0) });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        var label = payload.GetText(WidgetPayloadPresenter.GpuLabelKey);
        Assert.True(label.Length <= 40, $"The label was {label.Length} characters: '{label}'.");
        Assert.Contains("…", label);

        var compact = payload.GetText(WidgetPayloadPresenter.GpuLabelCompactKey);
        Assert.True(compact.Length <= 24, $"The compact label was {compact.Length} characters: '{compact}'.");

        // The full name is still available for the tooltip-style fields.
        Assert.Equal(longName, payload.GetText(WidgetPayloadPresenter.GpuNameKey));
    }

    [Fact]
    public void LongDeviceName_AdditionalDeviceLineIsTruncated()
    {
        const string longName =
            "AMD Radeon RX 7900 XTX Liquid Extreme 24GB Reference Edition";

        var snapshot = Snapshot(
            gpus: new[]
            {
                // The NVIDIA card has telemetry so it becomes primary.
                // The AMD card with the long name ALSO has telemetry (load),
                // so it qualifies as an extra device.
                Gpu("gpu0", "NVIDIA RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0"),
                Gpu("gpu1", longName, "AMD", GpuIntegration.Discrete, "pci-1"),
            },
            // Both cards have load readings. The NVIDIA card (pci-0) wins the
            // primary selection because it appears first in the list with equal
            // telemetry and integration class, and its instance id is lower.
            // The AMD card (pci-1) becomes the extra.
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 10.0),
                Read("gpu1", "LoadPercent", 5.0),
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-1" });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        var extra = payload.GetText(WidgetPayloadPresenter.ExtraKey(1));
        Assert.Contains("…", extra);
        Assert.True(extra.Length < 80, $"The extra line was {extra.Length} characters: '{extra}'.");
    }

    [Fact]
    public void LongDeviceName_KeepsItsClassificationWithinTheLimit()
    {
        // The finished label must fit the space it was given, even when
        // the classification is appended after the name is shortened.
        var device = Gpu(
            "gpu0",
            "NVIDIA GeForce RTX 4080 SUPER Founders Edition Triple Fan Edition",
            "NVIDIA",
            GpuIntegration.Discrete,
            "pci-0");

        var label = WidgetPayloadPresenter.ComposeDeviceLabel(device, maxLength: 40);

        Assert.True(label.Length <= 40, $"The label was {label.Length} characters: '{label}'.");
        Assert.Contains("discrete", label);
    }

    // =====================================================================
    // Missing sensors
    // =====================================================================

    [Fact]
    public void MissingTemperatureAndVram_AreUnavailableNeverZero()
    {
        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[] { Read("gpu0", "LoadPercent", 12.0) });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("12.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuTempKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
    }

    [Fact]
    public void FailedReading_IsUnavailableAndExposesNoExceptionText()
    {
        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 12.0),
                Failed("gpu0", "TemperatureC"),
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuTempKey));
        AssertNoRawFailureText(payload);
    }

    [Fact]
    public void StaleReading_IsMarkedStaleNotPresentedAsCurrent()
    {
        var stale = Measurement.Stale(SampleTime.AddMinutes(-5), "test");

        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading { DeviceId = "gpu0", Metric = "LoadPercent", Measurement = stale },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void NoRawExceptionTextReachesThePayload()
    {
        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[] { Failed("gpu0", "LoadPercent"), Failed("gpu0", "TemperatureC") });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        AssertNoRawFailureText(payload);
    }

    // =====================================================================
    // System-level collectors: a failed read is not a measured zero
    // =====================================================================

    [Fact]
    public void AFailedSystemCollector_IsUnavailableNotZero()
    {
        // A system-level collector that could not read its metric must not
        // present the model's initial value. Zero is a legitimate
        // measurement — a genuinely idle network, a genuinely empty disk —
        // and a failed read must not be indistinguishable from one.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            cpuLoadPercent: Measurement.Failed("Windows CPU counters"),
            ramUsedBytes: Measurement.Failed("GlobalMemoryStatusEx"),
            diskPercent: Measurement.Failed("DriveInfo"),
            networkDownloadBytesPerSec: Measurement.Failed("NetworkInterface"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.RamUsedKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.DiskPercentKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.NetDownKey));
    }

    [Fact]
    public void AMeasuredZeroSystemCollector_IsPresentedAsAValue()
    {
        // The other half of the rule: a collector that read a genuine
        // zero must show it, not "N/A".
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            cpuLoadPercent: Measurement.AvailableValue(0, "%", "Windows CPU counters"),
            ramUsedBytes: Measurement.AvailableValue(0, "bytes", "GlobalMemoryStatusEx"),
            networkDownloadBytesPerSec: Measurement.AvailableValue(0, "bytes/sec", "NetworkInterface"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("0.0%", payload.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal("0 B", payload.GetText(WidgetPayloadPresenter.RamUsedKey));
        Assert.Equal("0 B/s", payload.GetText(WidgetPayloadPresenter.NetDownKey));
    }

    [Fact]
    public void AStaleSystemCollector_IsMarkedStale()
    {
        // A value read in an earlier cycle and not refreshed is kept, but
        // it is marked stale so the widget does not imply it is current.
        var stale = Measurement.Stale(SampleTime.AddMinutes(-5), "GlobalMemoryStatusEx");

        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: stale,
            ramTotalBytes: Measurement.AvailableValue(2048, "bytes", "GlobalMemoryStatusEx"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamUsedKey));
    }

    [Fact]
    public void APercentageThatWasNotComputed_IsUnavailableRatherThanZero()
    {
        // A capacity of zero produces no percentage: the ratio is
        // undefined. The collector therefore reports the percentage as
        // unavailable, and the widget must show it as unavailable too —
        // not as "0.0%", which is a number the machine never reported.
        //
        // The used and total figures are still real readings, so they are
        // presented; only the percentage is absent.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: Measurement.AvailableValue(0, "bytes", "GlobalMemoryStatusEx"),
            ramTotalBytes: Measurement.AvailableValue(0, "bytes", "GlobalMemoryStatusEx"),
            ramPercent: Measurement.Failed("GlobalMemoryStatusEx"),
            diskUsedBytes: Measurement.AvailableValue(0, "bytes", "DriveInfo"),
            diskTotalBytes: Measurement.AvailableValue(0, "bytes", "DriveInfo"),
            diskPercent: Measurement.Failed("DriveInfo"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.RamPercentKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.DiskPercentKey));

        // The combined figure falls back to the used and total figures
        // without a percentage, rather than inventing one.
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.RamKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.DiskKey));
    }

    [Fact]
    public void AMeasuredZeroPercentage_IsPresentedAsZero()
    {
        // The other half of the rule, and the one the fix must not break:
        // a genuinely empty disk reads zero percent, and zero is a
        // measurement. It must reach the widget as "0.0%".
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: Measurement.AvailableValue(0, "bytes", "GlobalMemoryStatusEx"),
            ramTotalBytes: Measurement.AvailableValue(2048, "bytes", "GlobalMemoryStatusEx"),
            ramPercent: Measurement.AvailableValue(0.0, "%", "GlobalMemoryStatusEx"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("0.0%", payload.GetText(WidgetPayloadPresenter.RamPercentKey));
    }

    // =====================================================================
    // The ACPI thermal-zone average
    //
    // It comes from an unidentified sensor, so it is published as a scalar
    // measurement rather than as a device reading. The lookup must read
    // the scalar field, not go looking for a device reading that the
    // collector never produces.
    // =====================================================================

    [Fact]
    public void TheAcpiThermalZoneAverage_IsPresentedWhenItWasRead()
    {
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            acpiThermalZoneTemperatureC: Measurement.AvailableValue(41.5, "°C", "MSAcpi_ThermalZoneTemperature"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("41.5°C", payload.GetText(WidgetPayloadPresenter.AcpiThermalZoneTempKey));
    }

    [Fact]
    public void TheAcpiThermalZoneAverage_IsUnavailableWhenItWasNotRead()
    {
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            acpiThermalZoneTemperatureC: Measurement.Failed("MSAcpi_ThermalZoneTemperature"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.AcpiThermalZoneTempKey));
    }

    [Fact]
    public void TheAcpiThermalZoneAverage_IsNeverPresentedAsACpuOrGpuTemperature()
    {
        // The zone names no component, so its reading must not leak into
        // the CPU or GPU temperature keys.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                Read("gpu0", "TemperatureC", 55.0, "°C"),
            },
            cpuTemperatureC: Measurement.AvailableValue(84.0, "°C", "LibreHardwareMonitor"),
            gpuTemperatureC: Measurement.AvailableValue(55.0, "°C", "LibreHardwareMonitor"),
            gpuTemperatureDeviceId: "gpu0",
            acpiThermalZoneTemperatureC: Measurement.AvailableValue(41.5, "°C", "MSAcpi_ThermalZoneTemperature"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("84.0°C", payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("55.0°C", payload.GetText(WidgetPayloadPresenter.GpuTempKey));
        Assert.Equal("41.5°C", payload.GetText(WidgetPayloadPresenter.AcpiThermalZoneTempKey));
    }

    [Fact]
    public void AFailedSystemCollector_DoesNotSetTheSampleTime()
    {
        // The sample time is the most recent *successful* reading. A
        // failed read carries no successful-update time, so it must not
        // move the timestamp forward.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            cpuLoadPercent: Measurement.Failed("Windows CPU counters"),
            ramUsedBytes: Measurement.AvailableValue(1024, "bytes", "GlobalMemoryStatusEx"));

        var sample = WidgetPayloadPresenter.MostRecentSuccessfulSample(snapshot);

        Assert.NotNull(sample);
        Assert.True(sample > SampleTime);
    }

    [Fact]
    public void NoSuccessfulReadingAtAll_LeavesTheSampleTimeUnavailable()
    {
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            cpuLoadPercent: Measurement.Failed("Windows CPU counters"),
            ramUsedBytes: Measurement.Failed("GlobalMemoryStatusEx"));

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.SampleTimeKey));
    }

    // =====================================================================
    // Selection: disappearing, unavailable, identical names
    // =====================================================================

    [Fact]
    public void SelectedDevice_PresentsThatDevice()
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot(), "pci-intel-0");

        Assert.Equal("Intel(R) UHD Graphics 630", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.Equal("integrated", payload.GetText(WidgetPayloadPresenter.GpuIntegrationKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuSelectionMissingKey));
    }

    [Fact]
    public void SelectedDevice_ThatDisappears_FallsBackToTheDefaultAndSaysSo()
    {
        // The Intel card was removed from the machine.
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot(), "pci-intel-that-was-removed");

        // The default policy takes over, so the widget keeps working.
        Assert.Equal("NVIDIA GeForce RTX 3080", payload.GetText(WidgetPayloadPresenter.GpuNameKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuSelectionMissingKey));
        Assert.Contains("unavailable", payload.GetText(WidgetPayloadPresenter.GpuSelectionNoticeKey));
    }

    [Fact]
    public void SelectedDevice_ThatBecomesUnavailable_ShowsNoValuesForIt()
    {
        var snapshot = Snapshot(
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[] { Failed("gpu0", "LoadPercent") });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-0");

        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuDevicePresentKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void SelectedDevice_ThatDisappearsAndNoGpuRemains_ReportsNoDevice()
    {
        var snapshot = Snapshot(cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-intel-that-was-removed");

        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuDevicePresentKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuSectionPresentKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void TwoGpusWithIdenticalNames_AreDistinguishedByInstanceId()
    {
        var snapshot = IdenticalNameSnapshot();

        // The names are identical, so only the instance id can say which
        // card is meant.
        var first = WidgetPayloadPresenter.Present(snapshot, "pci-a");
        var second = WidgetPayloadPresenter.Present(snapshot, "pci-b");

        Assert.Equal("10.0%", first.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal("90.0%", second.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void SelectionIsNeverResolvedByDisplayName()
    {
        // Two cards share a name; the selection names one of them by
        // instance id. Matching by name would pick the first one.
        var payload = WidgetPayloadPresenter.Present(IdenticalNameSnapshot(), "pci-b");

        Assert.Equal("90.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    // =====================================================================
    // Provenance
    // =====================================================================

    [Fact]
    public void SampleTime_IsTheMostRecentSuccessfulReadingNotThePublishTime()
    {
        var readAt = SampleTime.AddSeconds(-40);

        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = new Measurement
                    {
                        Value = 12.0,
                        Unit = "%",
                        Status = MeasurementStatus.Available,
                        LastSuccessfulUpdate = readAt,
                    },
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal(
            readAt.ToString("h:mm:ss tt", System.Globalization.CultureInfo.CurrentCulture),
            payload.GetText(WidgetPayloadPresenter.SampleTimeKey));

        // The reading is older than the sample, so the widget says so.
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));
    }

    [Fact]
    public void SampleTime_IsNotStaleWhenTheReadingIsFromThisCollection()
    {
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = new Measurement
                    {
                        Value = 12.0,
                        Unit = "%",
                        Status = MeasurementStatus.Available,
                        LastSuccessfulUpdate = SampleTime.AddSeconds(-2),
                    },
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot);

        Assert.False(payload.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));
    }

    [Fact]
    public void LastUpdatedIsTheSampleTimeNotThePublishTime()
    {
        var payload = WidgetPayloadPresenter.Present(HybridSnapshot());

        Assert.Equal(
            payload.GetText(WidgetPayloadPresenter.SampleTimeKey),
            payload.GetText(WidgetPayloadPresenter.LastUpdatedKey));
    }

    [Fact]
    public void SampleTime_IsUnavailableWhenNothingHasEverRead()
    {
        var payload = WidgetPayloadPresenter.Present(Snapshot());

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.SampleTimeKey));
    }

    // =====================================================================
    // Repeated-snapshot freshness
    //
    // Present() uses the snapshot's own timestamp for staleness by default,
    // so presenting the same snapshot multiple times produces the same
    // staleness result. When the presenter is called with an explicit
    // currentTime that has advanced beyond the stale threshold, the payload
    // must reflect the now-stale measurements.
    // =====================================================================

    [Fact]
    public void RepeatedPresentation_WithAdvancedTime_MarksMeasurementsStale()
    {
        // Snapshot collected at T=0 with CPU/GPU load readings from T=-5s.
        // The readings are fresh at T=0 (age=5s < 30s threshold).
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            cpuLoadPercent: Measurement.AvailableValue(25.0, "%", "test", SampleTime.AddSeconds(-5)),
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", SampleTime.AddSeconds(-5)),
                },
            });

        // First presentation at snapshot time — measurements are fresh.
        var payloadInitial = WidgetPayloadPresenter.Present(snapshot);

        Assert.Equal("25.0%", payloadInitial.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal("30.0%", payloadInitial.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.False(payloadInitial.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));

        // Same snapshot, but presented 40 seconds later — measurements are now stale.
        var laterTime = SampleTime.AddSeconds(40);
        var payloadLater = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(laterTime));

        // The established stale-display policy:
        // - Individual old measurement fields show a stale marker.
        // - The SampleIsStaleKey flag is set to true, indicating the overall
        //   snapshot's most recent successful reading is older than the threshold.
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payloadLater.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payloadLater.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.True(payloadLater.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));

        // Confirm the snapshot and its measurements are unchanged (immutability).
        Assert.Equal(SampleTime, snapshot.Timestamp);
        Assert.Equal(MeasurementStatus.Available, snapshot.CpuLoadPercent!.Status);
        Assert.Equal(MeasurementStatus.Available, snapshot.Readings[0]!.Measurement.Status);
    }

    [Fact]
    public void MixedAgeSnapshot_StalesCpuAndGpuButKeepsFreshRamAndNetwork()
    {
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var fresh = now.AddSeconds(-1);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            cpuLoadPercent: Measurement.AvailableValue(25, "%", "test", old),
            ramUsedBytes: Measurement.AvailableValue(100, "B", "test", fresh),
            networkDownloadBytesPerSec: Measurement.AvailableValue(12, "B/s", "test", fresh),
            readings: new[] { new DeviceReading { DeviceId = "gpu0", Metric = "LoadPercent", Measurement = Measurement.AvailableValue(30, "%", "test", old) } });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamUsedKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetDownKey));
        Assert.Equal(MeasurementStatus.Available, snapshot.CpuLoadPercent!.Status);
        Assert.Equal(25, snapshot.CpuLoadPercent.Value);
        Assert.Equal(old, snapshot.CpuLoadPercent.LastSuccessfulUpdate);
        Assert.Equal(MeasurementStatus.Available, snapshot.Readings[0]!.Measurement.Status);
        Assert.Equal(30, snapshot.Readings[0].Measurement.Value);
        Assert.Equal(old, snapshot.Readings[0].Measurement.LastSuccessfulUpdate);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void EveryCardSize_BindsExceptionalStaleNoticeToAggregateFlag()
    {
        // Original conditional stale notice with hardcoded text
        Assert.Contains("Telemetry is stale", WidgetTemplates.SmallTemplate);
        Assert.Contains("Telemetry is stale", WidgetTemplates.MediumTemplate);
        Assert.Contains("Telemetry is stale", WidgetTemplates.LargeTemplate);
        Assert.Contains("$when", WidgetTemplates.SmallTemplate);
        Assert.Contains("$when", WidgetTemplates.MediumTemplate);
        Assert.Contains("$when", WidgetTemplates.LargeTemplate);
    }

    [Fact]
    public void RepeatedPresentation_WithoutAdvancingTime_DoesNotMarkStale()
    {
        // Presenting the same snapshot multiple times without advancing time
        // should not change the staleness result.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            cpuLoadPercent: Measurement.AvailableValue(25.0, "%", "test", SampleTime.AddSeconds(-5)),
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", SampleTime.AddSeconds(-5)),
                },
            });

        var payload1 = WidgetPayloadPresenter.Present(snapshot);
        var payload2 = WidgetPayloadPresenter.Present(snapshot);
        var payload3 = WidgetPayloadPresenter.Present(snapshot);

        Assert.False(payload1.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));
        Assert.False(payload2.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));
        Assert.False(payload3.GetFlag(WidgetPayloadPresenter.SampleIsStaleKey));
        Assert.Equal(payload1.GetText(WidgetPayloadPresenter.CpuKey), payload2.GetText(WidgetPayloadPresenter.CpuKey));
        Assert.Equal(payload2.GetText(WidgetPayloadPresenter.CpuKey), payload3.GetText(WidgetPayloadPresenter.CpuKey));
    }

    // =====================================================================
    // Publication-time aging for GPU memory, RAM/disk compact, network, and extras
    // =====================================================================

    [Fact]
    public void GpuMemoryPresentation_StalesWhenMeasurementsAreOld()
    {
        // Snapshot with GPU VRAM readings from 40 seconds ago
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(4_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Used", old),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(8_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Total", old),
                },
            });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuMemoryCapacityCompactKey));
    }

    [Fact]
    public void GpuMemoryPresentation_KeepsFreshWhenMeasurementsAreCurrent()
    {
        // Snapshot with GPU VRAM readings from 5 seconds ago (within threshold)
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(4_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Used", fresh),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(8_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Total", fresh),
                },
            });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuMemoryCapacityCompactKey));
        Assert.Contains("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void GpuMemoryPresentation_CombinedFigureStalesWhenEitherMeasurementIsOld()
    {
        // Used is fresh but total is old -> combined figure should be stale
        // Individual used figure remains fresh
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(4_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Used", fresh),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(8_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Total", old),
                },
            });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        // Combined display (GpuVramKey) is stale because total is stale
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        // Individual used figure (GpuVramUsedKey) is fresh because it's within threshold
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        // Compact capacity is stale because it's a combined display
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuMemoryCapacityCompactKey));
    }

    [Fact]
    public void RamDiskCompactCapacity_StalesWhenMeasurementsAreOld()
    {
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: Measurement.AvailableValue(1024, "B", "test", old),
            ramTotalBytes: Measurement.AvailableValue(4096, "B", "test", old),
            diskUsedBytes: Measurement.AvailableValue(2048, "B", "test", old),
            diskTotalBytes: Measurement.AvailableValue(8192, "B", "test", old));

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamCapacityCompactKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.DiskCapacityCompactKey));
    }

    [Fact]
    public void RamDiskCompactCapacity_KeepsFreshWhenMeasurementsAreCurrent()
    {
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: Measurement.AvailableValue(1024, "B", "test", fresh),
            ramTotalBytes: Measurement.AvailableValue(4096, "B", "test", fresh),
            diskUsedBytes: Measurement.AvailableValue(2048, "B", "test", fresh),
            diskTotalBytes: Measurement.AvailableValue(8192, "B", "test", fresh));

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamCapacityCompactKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.DiskCapacityCompactKey));
        Assert.Contains("KB", payload.GetText(WidgetPayloadPresenter.RamCapacityCompactKey));
        Assert.Contains("KB", payload.GetText(WidgetPayloadPresenter.DiskCapacityCompactKey));
    }

    [Fact]
    public void RamDiskCompactCapacity_StalesWhenEitherMeasurementIsOld()
    {
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            ramUsedBytes: Measurement.AvailableValue(1024, "B", "test", fresh),
            ramTotalBytes: Measurement.AvailableValue(4096, "B", "test", old));

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamCapacityCompactKey));
    }

    [Fact]
    public void NetworkSpeed_StalesWhenMeasurementsAreOld()
    {
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            networkDownloadBytesPerSec: Measurement.AvailableValue(1024, "B/s", "test", old),
            networkUploadBytesPerSec: Measurement.AvailableValue(512, "B/s", "test", old));

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetDownKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetUpKey));
    }

    [Fact]
    public void NetworkSpeed_KeepsFreshWhenMeasurementsAreCurrent()
    {
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            networkDownloadBytesPerSec: Measurement.AvailableValue(2048, "B/s", "test", fresh),
            networkUploadBytesPerSec: Measurement.AvailableValue(2048, "B/s", "test", fresh));

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, null, new FixedTimeProvider(now));

        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetDownKey));
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetUpKey));
        Assert.Contains("KB/s", payload.GetText(WidgetPayloadPresenter.NetDownKey));
        Assert.Contains("KB/s", payload.GetText(WidgetPayloadPresenter.NetUpKey));
    }

    [Fact]
    public void ExtraDeviceLoadAndTemp_StalesWhenMeasurementsAreOld()
    {
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0"),
                Gpu("gpu1", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-1"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", SampleTime.AddSeconds(-5)),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(10.0, "%", LhmSnapshotMapper.SourceName + ":GPU Core", old),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "TemperatureC",
                    Measurement = Measurement.AvailableValue(55.0, "°C", LhmSnapshotMapper.SourceName + ":GPU Core", old),
                },
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-1" });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        var extra = payload.GetText(WidgetPayloadPresenter.ExtraKey(1));
        Assert.Contains(WidgetPayloadPresenter.StaleMarker, extra);
        Assert.Contains("stale", extra, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtraDeviceLoadAndTemp_KeepsFreshWhenMeasurementsAreCurrent()
    {
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0"),
                Gpu("gpu1", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-1"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", SampleTime.AddSeconds(-5)),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(10.0, "%", LhmSnapshotMapper.SourceName + ":GPU Core", fresh),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "TemperatureC",
                    Measurement = Measurement.AvailableValue(55.0, "°C", LhmSnapshotMapper.SourceName + ":GPU Core", fresh),
                },
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-1" });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        var extra = payload.GetText(WidgetPayloadPresenter.ExtraKey(1));
        Assert.DoesNotContain(WidgetPayloadPresenter.StaleMarker, extra);
        Assert.Contains("10.0%", extra);
        Assert.Contains("55.0°C", extra);
    }

    [Fact]
    public void ExtraDeviceLoadAndTemp_PartiallyStale_ShowsMixedResult()
    {
        var now = SampleTime.AddSeconds(40);
        var fresh = now.AddSeconds(-5);
        var old = SampleTime.AddSeconds(-5);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0"),
                Gpu("gpu1", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-1"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", SampleTime.AddSeconds(-5)),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(10.0, "%", LhmSnapshotMapper.SourceName + ":GPU Core", fresh),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "TemperatureC",
                    Measurement = Measurement.AvailableValue(55.0, "°C", LhmSnapshotMapper.SourceName + ":GPU Core", old),
                },
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-1" });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        var extra = payload.GetText(WidgetPayloadPresenter.ExtraKey(1));
        Assert.Contains("10.0%", extra); // load is fresh
        Assert.Contains(WidgetPayloadPresenter.StaleMarker, extra); // temp is stale
    }

    [Fact]
    public void MixedAgeSnapshot_GpuMemoryRamDiskNetworkExtras_EachAgesIndependently()
    {
        var now = SampleTime.AddSeconds(40);
        var old = SampleTime.AddSeconds(-5);
        var fresh = now.AddSeconds(-1);
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0"),
                Gpu("gpu1", "AMD Radeon RX 6700 XT", "AMD", GpuIntegration.Discrete, "pci-1"),
            },
            ramUsedBytes: Measurement.AvailableValue(1024, "B", "test", fresh),
            ramTotalBytes: Measurement.AvailableValue(4096, "B", "test", fresh),
            networkDownloadBytesPerSec: Measurement.AvailableValue(1024, "B/s", "test", fresh),
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(30.0, "%", "test", fresh),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(4_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Used", old),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(8_000_000_000.0, "B", LhmSnapshotMapper.SourceName + ":GPU Memory Total", old),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "LoadPercent",
                    Measurement = Measurement.AvailableValue(10.0, "%", LhmSnapshotMapper.SourceName + ":GPU Load", old),
                },
                new DeviceReading
                {
                    DeviceId = "gpu1",
                    Metric = "TemperatureC",
                    Measurement = Measurement.AvailableValue(55.0, "°C", LhmSnapshotMapper.SourceName + ":GPU Temperature", old),
                },
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-1" });

        var payload = WidgetPayloadPresenter.PresentForPublication(snapshot, "pci-0", new FixedTimeProvider(now));

        // GPU VRAM is stale
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));

        // RAM compact is fresh
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.RamCapacityCompactKey));

        // Network is fresh
        Assert.NotEqual(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.NetDownKey));

        // Extra device is stale (load and temp are old)
        var extra = payload.GetText(WidgetPayloadPresenter.ExtraKey(1));
        Assert.Contains(WidgetPayloadPresenter.StaleMarker, extra);
    }

    [Fact]
    public void AScalarFromAnotherDevice_IsNotPresentedForTheSelectedDevice()
    {
        // The user selected the integrated card. The snapshot's scalar
        // load describes the discrete card, so it must not appear under
        // the integrated card's name.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuLoadPercent: Measurement.AvailableValue(30.0, "%", "test", SampleTime),
            gpuLoadDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-intel-0");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void AScalarFromAnotherDevice_IsPresentedForTheDeviceItDescribes()
    {
        // The same snapshot, with the discrete card selected. The scalar
        // describes that card, so it is presented.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuLoadPercent: Measurement.AvailableValue(30.0, "%", "test", SampleTime),
            gpuLoadDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("30.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void AnUnattributedScalar_IsNotPresentedForAnyDevice()
    {
        // A figure with no device id describes no particular card, so it
        // is never presented under any card's name.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuLoadPercent: Measurement.AvailableValue(30.0, "%", "test", SampleTime),
            gpuLoadDeviceId: null);

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void TheFallbacksUtilization_IsPresentedForTheDeviceItDescribes()
    {
        // The backend could not read the load, but the reconciled nvidia-smi
        // fallback did, and it describes the discrete card. The scalar
        // carries that card's id, so it is presented under that card — and
        // only under that card.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuLoadPercent: Measurement.AvailableValue(40.0, "%", "nvidia-smi", SampleTime),
            gpuLoadDeviceId: "gpu1");

        var forTheFallbackDevice = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");
        var forTheOtherDevice = WidgetPayloadPresenter.Present(snapshot, "pci-intel-0");

        Assert.Equal("40.0%", forTheFallbackDevice.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal(
            WidgetPayloadPresenter.NotAvailable,
            forTheOtherDevice.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void AMeasuredZeroLoad_IsPresentedAsZeroRatherThanAsUnavailable()
    {
        // An idle card reads zero utilization. That is a measurement, and it
        // must reach the widget as "0.0%" rather than as "N/A".
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuLoadPercent: Measurement.AvailableValue(0.0, "%", "nvidia-smi", SampleTime),
            gpuLoadDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("0.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void TheUsedAndTotalMemoryFiguresAreAttributedSeparately()
    {
        // The used figure came from the reconciled NVIDIA fallback for the
        // discrete card; the capacity came from the Windows counters, which
        // name no device. The capacity must not be presented as the
        // discrete card's, because it may describe a different card
        // entirely.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            gpuVramUsedBytes: Measurement.AvailableValue(4_000_000_000.0, "B", "test", SampleTime),
            gpuVramTotalBytes: Measurement.AvailableValue(8_000_000_000.0, "B", "test", SampleTime),
            gpuVramUsedDeviceId: "gpu0",
            gpuVramTotalDeviceId: null);

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        // The used figure is presented. The combined key shows the used
        // amount alone, without a capacity: an unattributed capacity must
        // not be paired with this card's usage, because the percentage
        // that pairing produces is a number no device reports.
        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void ADeviceLevelReading_WinsOverTheScalarForTheSameDevice()
    {
        // The device reported its own load. The scalar also describes that
        // device, but the device's own reading is the more direct one.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 42.0),
            },
            gpuLoadPercent: Measurement.AvailableValue(30.0, "%", "test", SampleTime),
            gpuLoadDeviceId: "gpu0");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("42.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    [Fact]
    public void AFailedDeviceReading_IsNotReplacedByAnotherDevicesScalar()
    {
        // The device reported the metric but the read failed. The scalar
        // describes a different card, so it must not be substituted: the
        // failed reading stands, and the widget says the value is
        // unavailable rather than showing another card's figure.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                Failed("gpu0", "LoadPercent"),
            },
            gpuLoadPercent: Measurement.AvailableValue(30.0, "%", "test", SampleTime),
            gpuLoadDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuKey));
    }

    // =====================================================================
    // Combined GPU memory
    //
    // A "used / total (percent)" figure is a claim that the two numbers
    // describe the same memory pool of the same device. These tests pin
    // the cases in which that claim does not hold, and what the widget
    // shows instead.
    // =====================================================================

    /// <summary>
    /// The provenance label of a reading from the device-identified
    /// backend, naming the sensor it came from. The sensor's name is the
    /// source's own declaration of which memory pool it measures.
    /// </summary>
    private static string BackendSensor(string sensorName) =>
        $"{LhmSnapshotMapper.SourceName}:{sensorName}";

    [Fact]
    public void CompatibleMemoryFigures_AreCombinedWithAPercentage()
    {
        // The card reported its own dedicated memory usage and its own
        // dedicated memory capacity. The two describe one pool of one
        // device, so the ratio is presented.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        Assert.Equal("3.7 GB / 7.5 GB (50.0%)", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void TheSameDeviceFromTwoSources_IsCombinedWhenBothNameTheSamePool()
    {
        // The used figure came from the vendor-neutral fallback and the
        // capacity from the device-identified backend. They are different
        // sources, but they name the same device and both describe
        // dedicated video memory, so the ratio is a fact about that card.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
                },
            },
            gpuVramUsedBytes: Measurement.AvailableValue(
                4_000_000_000.0, "B", "nvidia-smi", SampleTime),
            gpuVramUsedDeviceId: "gpu0",
            gpuVramTotalBytes: Measurement.AvailableValue(
                8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
            gpuVramTotalDeviceId: "gpu0");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB / 7.5 GB (50.0%)", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void MemoryFiguresForDifferentDevices_AreNotCombined()
    {
        // One card's usage paired with another card's capacity. The
        // percentage would be a number no device reports, so the used
        // amount is shown on its own.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
                Gpu("gpu1", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
            },
            gpuVramTotalBytes: Measurement.AvailableValue(
                8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
            gpuVramTotalDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void AnUnattributedCapacity_IsNotCombinedWithAnAttributedUsage()
    {
        // The capacity names no device, so it may be any card's capacity —
        // very often the integrated part's, whose size bears no relation
        // to the discrete card's.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
            },
            gpuVramTotalBytes: Measurement.AvailableValue(
                8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
            gpuVramTotalDeviceId: null);

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void DedicatedAndSharedMemory_AreNotCombined()
    {
        // The card's dedicated VRAM on one side, shared system memory on
        // the other. Their ratio is a coincidence, not a usage percentage.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        8_000_000_000.0, "B", BackendSensor("D3D Shared Memory Total"), SampleTime),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-intel-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void AZeroCapacity_IsNotCombined()
    {
        // A capacity of zero cannot produce a ratio at all.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        0.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void AMissingCapacity_IsNotCombined()
    {
        // The card reported no capacity sensor at all.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.Unsupported(BackendSensor("GPU Memory Total")),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void TwoFiguresFromTheSameFamily_AreCombined()
    {
        // The card's drivers name their memory sensors plainly, without
        // saying which pool they describe. The two figures share a family
        // and describe one device, so the ratio is a fact about the card
        // and is presented.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        8_000_000_000.0, "B", BackendSensor("Memory Total"), SampleTime),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB / 7.5 GB (50.0%)", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void TwoFiguresFromDifferentFamilies_AreNotCombined()
    {
        // The card named one figure's pool and the other's family. They
        // are two different families, and nothing says they describe the
        // same pool, so the ratio is not presented.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramTotalBytes",
                    Measurement = Measurement.AvailableValue(
                        8_000_000_000.0, "B", BackendSensor("Memory Total"), SampleTime),
                },
            });

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-nv-0");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void TheBackendFiguresForOneCard_AreCombinedIntoARatio()
    {
        // End to end through the real mapping, not a hand-built snapshot:
        // the backend's sensors are projected onto the domain model, and
        // the resulting figures are presented. The sensor's own name
        // survives the projection, which is what lets the presenter know
        // the two figures describe one pool of one card.
        var projection = LhmSnapshotMapper.Project(new[] { LhmFixtures.NvidiaGpu() });
        var snapshot = projection.ToSnapshot(SampleTime);

        var payload = WidgetPayloadPresenter.Present(
            snapshot,
            @"PCI\VEN_10DE&DEV_1E91&SUBSYS_14581458\4&7AADB68&0&0008");

        // 1233 MB used of 8192 MB total: 15.05%, shown to one decimal.
        Assert.Equal("1.2 GB / 8.0 GB (15.1%)", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }

    [Fact]
    public void AnIntegratedPartWithOnlySharedMemory_ShowsNoCombinedFigure()
    {
        // The integrated part exposes only "D3D Shared Memory" sensors.
        // Shared system memory is not VRAM, so it is never selected as a
        // memory metric, and the widget shows nothing rather than a
        // shared-memory figure dressed up as the card's VRAM.
        var projection = LhmSnapshotMapper.Project(new[] { LhmFixtures.IntelIntegratedGpu() });
        var snapshot = projection.ToSnapshot(SampleTime);

        var payload = WidgetPayloadPresenter.Present(
            snapshot,
            @"PCI\VEN_8086&DEV_9BC4&SUBSYS_1A2117AA\4&2E1B0C4&0&0008");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.GpuVramUsedKey));
    }

    [Fact]
    public void TwoCardsWithTheSameName_AreNotCombinedWithEachOther()
    {
        // Two identical cards have identical display names. Compatibility
        // is decided on device ids, never on the name, so one card's usage
        // is never paired with the other's capacity.
        var snapshot = MetricsSnapshot.Create(
            SampleTime,
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-a"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-b"),
            },
            readings: new[]
            {
                new DeviceReading
                {
                    DeviceId = "gpu0",
                    Metric = "VramUsedBytes",
                    Measurement = Measurement.AvailableValue(
                        4_000_000_000.0, "B", BackendSensor("GPU Memory Used"), SampleTime),
                },
            },
            gpuVramTotalBytes: Measurement.AvailableValue(
                8_000_000_000.0, "B", BackendSensor("GPU Memory Total"), SampleTime),
            gpuVramTotalDeviceId: "gpu1");

        var payload = WidgetPayloadPresenter.Present(snapshot, "pci-a");

        Assert.Equal("3.7 GB", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
        Assert.DoesNotContain("%", payload.GetText(WidgetPayloadPresenter.GpuVramKey));
    }


    // =====================================================================
    // Helpers
    // =====================================================================

    private static MetricsSnapshot HybridSnapshot() =>
        Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H", "Intel") },
            gpus: new[]
            {
                Gpu("gpu0", "Intel(R) UHD Graphics 630", "Intel", GpuIntegration.Integrated, "pci-intel-0"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-nv-0"),
            },
            readings: new[]
            {
                Read("cpu0", "LoadPercent", 19.44),
                Read("cpu0", "ClockMHz", 2600.0, "MHz"),
                Read("cpu0", "TemperatureC", 84.0, "°C"),
                Read("gpu0", "LoadPercent", 7.0),
                Read("gpu1", "LoadPercent", 30.0),
                Read("gpu1", "TemperatureC", 65.0, "°C"),
                Read("gpu1", "VramUsedBytes", 4_000_000_000.0, "B"),
                Read("gpu1", "VramTotalBytes", 8_000_000_000.0, "B"),
            },
            gpuTrackedExtraInstanceIds: new[] { "pci-intel-0" });

    private static MetricsSnapshot IdenticalNameSnapshot() =>
        Snapshot(
            gpus: new[]
            {
                Gpu("gpu0", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-a"),
                Gpu("gpu1", "NVIDIA GeForce RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-b"),
            },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 10.0),
                Read("gpu1", "LoadPercent", 90.0),
            });

    private static void AssertNoRawFailureText(WidgetPayload payload)
    {
        foreach (var pair in payload.Text)
        {
            Assert.DoesNotContain("Exception", pair.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" at ", pair.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("test", pair.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    // =====================================================================
    // CPU temperature availability explanation (passive, not setup flow)
    // =====================================================================

    [Fact]
    public void CpuTemp_FreshAvailable_WinsOverAbsentInstallMetadata()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.AvailableValue(72.0, "°C", "test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.NotInstalled });

        Assert.Equal("72.0°C", payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal(string.Empty, payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupDependencyInstalledSensorUnavailableKey));
    }

    [Fact]
    public void CpuTemp_InstalledButUnreadable_FailedNeverAvailable()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
            sensorAvailabilityReason: "not exposed by the driver");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature could not be read", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupDependencyInstalledSensorUnavailableKey));
    }

    [Fact]
    public void CpuTemp_ConfirmedDependencyAbsent_NotInstalled()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.NotInstalled });

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("PawnIO is not installed; CPU temperature is unavailable", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_CheckFailed_NotRepresentedAsAbsent()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.CheckFailed, FailureReason = "WMI error" });

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature unavailable; dependency status could not be checked", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_Unsupported_NoRecognizedSensor()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Unsupported("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" });

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("No supported CPU temperature sensor detected", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_FailedRefresh_RetainedReading()
    {
        // Simulate a previously successful reading that is now failing:
        // Failed measurement WITH a LastSuccessfulUpdate timestamp.
        var retained = Measurement.Failed("test") with { LastSuccessfulUpdate = SampleTime.AddMinutes(-10) };
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: retained);

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" });

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("Unable to refresh CPU temperature", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_Stale_PreservesExistingStalePresentation()
    {
        var stale = Measurement.Stale(SampleTime.AddMinutes(-5), "test");

        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: stale);

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" });

        Assert.Equal(WidgetPayloadPresenter.StaleMarker, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal(string.Empty, payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_SetupPolicyDisabled_NoEffectOnPassiveExplanation()
    {
        // Setup execution disabled is an execution-policy state, not a sensor-failure cause.
        // The passive explanation should still reflect the sensor/install state.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
            sensorAvailabilityReason: "not exposed by the driver");

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature could not be read", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        // Setup flags should be false when setup not invoked (tested via presenter not setting them)
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupInProgressKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupRequiredKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupCompleteKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupFailedKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupNotEnabledKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupDependencyInstalledSensorUnavailableKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupRestartRequiredKey));
    }

    [Fact]
    public void CpuTemp_VisibilityOff_SuppressesExplanation()
    {
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
            sensorAvailabilityReason: "not exposed by the driver",
            showCpuTemperature: false);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        // Reason text is still computed but template hides it via cpuTempShow flag
        Assert.Equal("CPU temperature could not be read", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempShowKey));
    }

    [Fact]
    public void CpuTemp_GpuPayloadUnchanged()
    {
        // GPU load and temperature should be unaffected by CPU temperature state.
        // VRAM ratio requires proper sensor provenance which this test doesn't provide,
        // so we only verify the GPU load and temperature are presented.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            gpus: new[] { Gpu("gpu0", "NVIDIA RTX 3080", "NVIDIA", GpuIntegration.Discrete, "pci-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 30.0),
                Read("gpu0", "TemperatureC", 65.0, "°C"),
            },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
            sensorAvailabilityReason: "not exposed by the driver");

        // GPU load and temperature should be unaffected
        Assert.Equal("30.0%", payload.GetText(WidgetPayloadPresenter.GpuKey));
        Assert.Equal("65.0°C", payload.GetText(WidgetPayloadPresenter.GpuTempKey));
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void Template_MediumAndLarge_OfferInlineEnableWhenCpuTemperatureUnavailable(WidgetLayoutSize size)
    {
        // Both layouts offer the inline Enable action when the CPU
        // temperature is unavailable (and the user has not hidden the
        // temperature). The verb is handled by
        // SystemMonitorWidgetProvider (enableCpuTemperature).
        var template = WidgetTemplates.BuildTemplate(size);

        Assert.Contains("cpuTempAvailable == false", template);
        Assert.Contains("\"title\": \"Enable\"", template);
        Assert.Contains("\"action\": \"enableCpuTemperature\"", template);
        Assert.Contains("cpuTempShow", template);
    }

    [Fact]
    public void Template_Medium_EnableActionIsInlineInCpuRowAndGatedOnSetupAvailability()
    {
        // The Enable action sits in the CPU title row (no extra row) and is
        // shown only when temperatures are shown but unavailable. When the
        // temperature is available the $when hides it and the detail line
        // shows the value; when unavailable and hidden, neither shows.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        Assert.Contains("\"$when\": \"${cpuTempShow && cpuTempAvailable == false}\"", template);
        Assert.Contains("\"action\": \"enableCpuTemperature\"", template);

        // Exactly one Enable action on Medium (the CPU row only).
        var enableCount = template.Split("\"action\": \"enableCpuTemperature\"").Length - 1;
        Assert.Equal(1, enableCount);
    }

    [Fact]
    public void Template_Small_DoesNotBindAvailabilityReason()
    {
        var template = WidgetTemplates.GetTemplateForSize(WidgetLayoutSize.Small);

        Assert.DoesNotContain("cpuTempAvailabilityReason", template);
    }

    // =====================================================================
    // Regression: corrected state handoff (review findings)
    // =====================================================================

    [Fact]
    public void CpuTemp_NoInstallationState_FallsBackToGenericUnavailable()
    {
        // Null installation state should produce the generic "unavailable" message
        // (no check was attempted, so we don't claim one was).
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: null);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature is unavailable", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_NotInstalledThenSetupComplete_ShowsAvailable()
    {
        // Simulate previously NotInstalled, then setup completed successfully,
        // and now the sensor is available. The fresh available reading should
        // win over any historical absent metadata.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.AvailableValue(68.0, "°C", "test"));

        // Even if installation state says NotInstalled (stale cached result),
        // a fresh available reading should be presented.
        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.NotInstalled });

        Assert.Equal("68.0°C", payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal(string.Empty, payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_SetupCompletedButSensorStillUnavailable_ShowsUnavailable()
    {
        // Setup completed (InstallationState == Installed) but sensor is still
        // unavailable. Should show the sensor-specific reason, not a setup flow flag.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
            sensorAvailabilityReason: SensorAvailability.Reasons.NotExposed);

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature could not be read", payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        // Setup flags should remain false (passive explanation, not setup flow)
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupCompleteKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempSetupDependencyInstalledSensorUnavailableKey));
    }

    [Fact]
    public void CpuTemp_CheckFailed_DistinctFromUnknown()
    {
        // CheckFailed must produce a different message than Unknown/Checking/Unsupported.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.Failed("test"));

        var payloadCheckFailed = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.CheckFailed, FailureReason = "WMI error" });

        Assert.Equal(WidgetPayloadPresenter.NotAvailable, payloadCheckFailed.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal("CPU temperature unavailable; dependency status could not be checked", payloadCheckFailed.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));

        // Unknown should produce the generic "unavailable" message (no check attempted)
        var payloadUnknown = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Unknown });

        Assert.Equal("CPU temperature is unavailable", payloadUnknown.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));

        // CheckFailed and Unknown must be different
        Assert.NotEqual(payloadCheckFailed.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey), payloadUnknown.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));

        // NotInstalled must be different from both
        var payloadNotInstalled = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.NotInstalled });

        Assert.NotEqual(payloadCheckFailed.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey), payloadNotInstalled.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        Assert.NotEqual(payloadUnknown.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey), payloadNotInstalled.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_FreshAvailable_OverridesStaleInstalledMetadata()
    {
        // Fresh available reading should override stale "Installed" installation state
        // that might be cached from a previous run.
        var snapshot = Snapshot(
            cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
            cpuTemperatureC: Measurement.AvailableValue(72.0, "°C", "test"));

        var payload = WidgetPayloadPresenter.Present(snapshot,
            pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" });

        Assert.Equal("72.0°C", payload.GetText(WidgetPayloadPresenter.CpuTempKey));
        Assert.Equal(string.Empty, payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
    }

    [Fact]
    public void CpuTemp_AllSensorReasons_MappedCorrectly()
    {
        // Verify all SensorAvailability.Reasons constants map to correct messages.
        var reasons = new (string Reason, string ExpectedMessage)[]
        {
            (SensorAvailability.Reasons.NotExposed, "CPU temperature could not be read"),
            (SensorAvailability.Reasons.ReadFailed, "CPU temperature could not be read"),
            (SensorAvailability.Reasons.NoValue, "CPU temperature could not be read"),
            (SensorAvailability.Reasons.NotPresent, "No supported CPU temperature sensor detected"),
        };

        foreach (var (reason, expected) in reasons)
        {
            var snapshot = Snapshot(
                cpus: new[] { Cpu("cpu0", "Intel Core i7", "Intel") },
                cpuTemperatureC: Measurement.Failed("test"));

            var payload = WidgetPayloadPresenter.Present(snapshot,
                pawnIoInstallationState: new PawnIoInstallationState { Status = PawnIoInstallationStatus.Installed, Version = "2.2.0" },
                sensorAvailabilityReason: reason);

            Assert.Equal(expected, payload.GetText(WidgetPayloadPresenter.CpuTempAvailabilityReasonKey));
        }
    }
}
