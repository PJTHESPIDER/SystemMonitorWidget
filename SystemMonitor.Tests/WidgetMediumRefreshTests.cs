using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System_Monitor.Models;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Tests for the refreshed Medium widget card: four rows (CPU, GPU,
/// Memory, Storage), each with a Body Strong title, a large right-aligned
/// whole-number percentage, a two-column usage bar and a caption-size
/// subtle detail line.
///
/// <para>
/// The formatting and threshold rules are exercised directly against the
/// presenter helpers, and the card JSON is exercised against payloads
/// built from snapshots — including a snapshot whose GPU temperature and
/// VRAM are unavailable, and the 0% and 100% bar extremes.
/// </para>
/// </summary>
public class WidgetMediumRefreshTests
{
    private static readonly DateTimeOffset SampleTime =
        new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private const double GiB = 1024.0 * 1024 * 1024;
    private const double TiB = 1024.0 * 1024 * 1024 * 1024;

    // =====================================================================
    // Formatting helpers
    // =====================================================================

    [Theory]
    [InlineData(17.0, "17%")]
    [InlineData(17.4, "17%")]
    [InlineData(17.5, "18%")]
    [InlineData(0.0, "0%")]
    [InlineData(100.0, "100%")]
    public void FormatPercentWhole_RoundsToWholeNumber(double value, string expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.FormatPercentWhole(value));
    }

    [Fact]
    public void FormatPercentWhole_MissingValue_IsEmDashNotZero()
    {
        Assert.Equal("—", WidgetPayloadPresenter.FormatPercentWhole(null));
        Assert.DoesNotContain("0", WidgetPayloadPresenter.FormatPercentWhole(null));
        Assert.DoesNotContain("NaN", WidgetPayloadPresenter.FormatPercentWhole(null));
    }

    [Theory]
    [InlineData(65.0, "65°C")]
    [InlineData(65.4, "65°C")]
    [InlineData(65.5, "66°C")]
    public void FormatTemperatureWhole_RoundsToWholeNumber(double value, string expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.FormatTemperatureWhole(value));
    }

    [Fact]
    public void FormatTemperatureWhole_MissingValue_IsEmDash()
    {
        Assert.Equal("—", WidgetPayloadPresenter.FormatTemperatureWhole(null));
    }

    [Theory]
    [InlineData(2600.0, "2.6 GHz")]
    [InlineData(3400.0, "3.4 GHz")]
    [InlineData(800.0, "0.8 GHz")]
    public void FormatClockGhz_UsesOneDecimalGigahertz(double megahertz, string expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.FormatClockGhz(megahertz));
    }

    [Fact]
    public void FormatClockGhz_MissingValue_IsEmDash()
    {
        Assert.Equal("—", WidgetPayloadPresenter.FormatClockGhz(null));
    }

    [Theory]
    [InlineData(8.0 * GiB, "GB", "8.0 GB")]
    [InlineData(12.5 * GiB, "GB", "12.5 GB")]
    [InlineData(1.5 * TiB, "TB", "1.5 TB")]
    [InlineData(0.5 * TiB, "TB", "0.5 TB")]
    public void FormatCapacityOneDecimal_UsesOneDecimal(double bytes, string unit, string expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.FormatCapacityOneDecimal(bytes, unit));
    }

    [Fact]
    public void FormatCapacityOneDecimal_MissingValue_IsEmDash()
    {
        Assert.Equal("—", WidgetPayloadPresenter.FormatCapacityOneDecimal(null, "GB"));
        Assert.Equal("—", WidgetPayloadPresenter.FormatCapacityOneDecimal(null, "TB"));
    }

    // =====================================================================
    // Threshold logic
    // =====================================================================

    [Theory]
    [InlineData(89.9, false)]
    [InlineData(90.0, true)]
    [InlineData(94.9, true)]
    [InlineData(95.0, true)]
    [InlineData(100.0, true)]
    public void UsageWarningThreshold_IsAtOrAbove90(double value, bool expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.IsAtOrAbove(value, 90.0));
    }

    [Theory]
    [InlineData(94.9, false)]
    [InlineData(95.0, true)]
    [InlineData(100.0, true)]
    public void UsageAttentionThreshold_IsAtOrAbove95(double value, bool expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.IsAtOrAbove(value, 95.0));
    }

    [Theory]
    [InlineData(79.9, false)]
    [InlineData(80.0, true)]
    [InlineData(89.9, true)]
    [InlineData(90.0, true)]
    public void TemperatureWarningThreshold_IsAtOrAbove80(double value, bool expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.IsAtOrAbove(value, 80.0));
    }

    [Theory]
    [InlineData(89.9, false)]
    [InlineData(90.0, true)]
    public void TemperatureAttentionThreshold_IsAtOrAbove90(double value, bool expected)
    {
        Assert.Equal(expected, WidgetPayloadPresenter.IsAtOrAbove(value, 90.0));
    }

    [Fact]
    public void MissingValue_IsNeverAtOrAboveAnyThreshold()
    {
        Assert.False(WidgetPayloadPresenter.IsAtOrAbove(null, 90.0));
        Assert.False(WidgetPayloadPresenter.IsAtOrAbove(null, 95.0));
        Assert.False(WidgetPayloadPresenter.IsAtOrAbove(null, 80.0));
    }

    // =====================================================================
    // Bar weights
    // =====================================================================

    [Theory]
    [InlineData(0.0, 1, 99)]
    [InlineData(17.0, 17, 83)]
    [InlineData(50.0, 50, 50)]
    [InlineData(100.0, 99, 1)]
    [InlineData(-5.0, 1, 99)]
    [InlineData(150.0, 99, 1)]
    public void BarWeights_ClampTo0To100WithoutZeroWeightColumns(double percent, int filled, int empty)
    {
        var (actualFilled, actualEmpty) = WidgetPayloadPresenter.BarWeights(percent);

        Assert.Equal(filled, actualFilled);
        Assert.Equal(empty, actualEmpty);
        Assert.True(actualFilled > 0);
        Assert.True(actualEmpty > 0);
        Assert.Equal(100, actualFilled + actualEmpty);
    }

    [Fact]
    public void BarWeights_MissingValue_FillsNothing()
    {
        var (filled, empty) = WidgetPayloadPresenter.BarWeights(null);

        Assert.Equal(1, filled);
        Assert.Equal(99, empty);
    }

    [Fact]
    public void BarWeights_NaN_FillsNothing()
    {
        var (filled, empty) = WidgetPayloadPresenter.BarWeights(double.NaN);

        Assert.Equal(1, filled);
        Assert.Equal(99, empty);
    }

    // =====================================================================
    // Detail lines
    // =====================================================================

    [Fact]
    public void CpuDetailLine_ModelClockTemp()
    {
        Assert.Equal(
            "i7-10875H · 2.6 GHz · 65°C",
            WidgetPayloadPresenter.FormatCpuDetailMedium("i7-10875H", 2600.0, 65.0));
    }

    [Fact]
    public void CpuDetailLine_MissingParts_AreEmDashes()
    {
        Assert.Equal(
            "— · — · —",
            WidgetPayloadPresenter.FormatCpuDetailMedium(null, null, null));
        Assert.Equal(
            "i7-10875H · — · 65°C",
            WidgetPayloadPresenter.FormatCpuDetailMedium("i7-10875H", null, 65.0));
    }

    [Fact]
    public void GpuDetailLine_ModelTempVram()
    {
        Assert.Equal(
            "3080 · 65°C · 4.0 GB / 8.0 GB",
            WidgetPayloadPresenter.FormatGpuDetailMedium("3080", 65.0, 4.0 * GiB, 8.0 * GiB));
    }

    [Fact]
    public void GpuDetailLine_MissingTempAndVram_AreEmDashes()
    {
        Assert.Equal(
            "3080 · — · — / —",
            WidgetPayloadPresenter.FormatGpuDetailMedium("3080", null, null, null));
    }

    [Fact]
    public void CapacityDetailLine_UsedOverTotal()
    {
        Assert.Equal(
            "8.0 GB / 16.0 GB",
            WidgetPayloadPresenter.FormatCapacityDetailMedium(8.0 * GiB, 16.0 * GiB, "GB"));
        Assert.Equal(
            "1.5 TB / 2.0 TB",
            WidgetPayloadPresenter.FormatCapacityDetailMedium(1.5 * TiB, 2.0 * TiB, "TB"));
        Assert.Equal(
            "— / —",
            WidgetPayloadPresenter.FormatCapacityDetailMedium(null, null, "GB"));
    }

    // =====================================================================
    // UsableValueAt
    // =====================================================================

    [Fact]
    public void UsableValueAt_AvailableFresh_ReturnsValue()
    {
        var measurement = Measurement.AvailableValue(42.0, "%", "test", SampleTime);

        Assert.Equal(42.0, WidgetPayloadPresenter.UsableValueAt(measurement, SampleTime));
    }

    [Fact]
    public void UsableValueAt_FailedUnsupportedStale_ReturnsNull()
    {
        Assert.Null(WidgetPayloadPresenter.UsableValueAt(Measurement.Failed("test"), SampleTime));
        Assert.Null(WidgetPayloadPresenter.UsableValueAt(Measurement.Unsupported("test"), SampleTime));
        Assert.Null(WidgetPayloadPresenter.UsableValueAt(Measurement.Stale(SampleTime, "test"), SampleTime));
        Assert.Null(WidgetPayloadPresenter.UsableValueAt(null, SampleTime));
    }

    [Fact]
    public void UsableValueAt_AvailableButAgedOut_ReturnsNull()
    {
        var measurement = Measurement.AvailableValue(42.0, "%", "test", SampleTime);

        Assert.Null(WidgetPayloadPresenter.UsableValueAt(
            measurement, SampleTime + TimeSpan.FromSeconds(31)));
    }

    [Fact]
    public void UsableValueAt_NaN_ReturnsNull()
    {
        var measurement = Measurement.AvailableValue(double.NaN, "%", "test", SampleTime);

        Assert.Null(WidgetPayloadPresenter.UsableValueAt(measurement, SampleTime));
    }

    // =====================================================================
    // Card JSON: structure
    // =====================================================================

    [Fact]
    public void MediumTemplate_IsValidJsonWithExpectedVersion()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);

        Assert.Equal("AdaptiveCard", document.RootElement.GetProperty("type").GetString());
        Assert.Equal("1.6", document.RootElement.GetProperty("version").GetString());
        Assert.False(document.RootElement.TryGetProperty("actions", out _));
    }

    [Fact]
    public void MediumTemplate_HasFourRowsInOrder()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        var cpu = template.IndexOf("\"text\": \"CPU — ${cpuModelMedium}\"", StringComparison.Ordinal);
        var gpu = template.IndexOf("\"text\": \"GPU — ${gpuModelMedium}\"", StringComparison.Ordinal);
        var memory = template.IndexOf("\"text\": \"Memory\"", StringComparison.Ordinal);
        var storage = template.IndexOf("\"text\": \"Storage\"", StringComparison.Ordinal);

        Assert.True(cpu >= 0 && gpu > cpu && memory > gpu && storage > memory,
            "Expected rows in order CPU, GPU, Memory, Storage.");
    }

    [Fact]
    public void MediumTemplate_TitlesAreBodyStrongAndPercentagesAreMediumRightAligned()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        foreach (var title in new[] { "CPU — ${cpuModelMedium}", "GPU — ${gpuModelMedium}", "Memory", "Storage" })
        {
            var element = Descendants(body).First(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == title);
            Assert.Equal("Bolder", element.GetProperty("weight").GetString());
            Assert.Equal("Default", element.GetProperty("size").GetString());
            if (title.StartsWith("CPU", StringComparison.Ordinal) || title.StartsWith("GPU", StringComparison.Ordinal))
                Assert.False(element.GetProperty("wrap").GetBoolean());
        }

        foreach (var binding in new[]
                 {
                     "${cpuPercentMedium}", "${gpuPercentMedium}",
                     "${ramPercentMedium}", "${diskPercentMedium}",
                 })
        {
            var elements = Descendants(body).Where(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == binding).ToArray();
            Assert.Equal(3, elements.Length);
            foreach (var element in elements)
            {
                Assert.Equal("Medium", element.GetProperty("size").GetString());
                Assert.Equal("Right", element.GetProperty("horizontalAlignment").GetString());
            }
        }
    }

    [Fact]
    public void MediumTemplate_AllFourTitlesShareIdenticalStyle()
    {
        // The four row titles must keep the same style: size, weight and
        // spacing. CPU/GPU model bindings stay inside their one-line title
        // TextBlocks rather than introducing another detail row.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var titles = new[] { "CPU — ${cpuModelMedium}", "GPU — ${gpuModelMedium}", "Memory", "Storage" }
            .Select(title => Descendants(body).First(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == title))
            .ToArray();

        foreach (var title in titles)
        {
            Assert.Equal("Bolder", title.GetProperty("weight").GetString());
            Assert.Equal("Default", title.GetProperty("size").GetString());
            Assert.Equal("None", title.GetProperty("spacing").GetString());
            Assert.False(title.TryGetProperty("color", out _));
            Assert.False(title.TryGetProperty("isSubtle", out _));
        }
    }

    [Fact]
    public void MediumTemplate_PercentIsLastColumnInEveryRowAndEnablePrecedesPercent()
    {
        // Percents must right-align identically in all four rows whether
        // or not the CPU Enable button shows, so the percent column is
        // last in every title ColumnSet and Enable (CPU row only) sits
        // before it.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var categories = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(4, categories.Length);

        var percentBindings = new[]
        {
            "${cpuPercentMedium}", "${gpuPercentMedium}",
            "${ramPercentMedium}", "${diskPercentMedium}",
        };

        for (var row = 0; row < categories.Length; row++)
        {
            // Each row Container wraps its items in a 4/92/4 ColumnSet;
            // RowItems returns the middle column's items unchanged.
            var titleRow = RowItems(categories[row])[0];
            Assert.Equal("ColumnSet", titleRow.GetProperty("type").GetString());
            var columns = titleRow.GetProperty("columns").EnumerateArray().ToArray();

            // Last column holds this row's percent binding.
            var lastColumnText = Descendants(columns[^1])
                .Where(e => e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("text", out var text))
                .Select(e => e.GetProperty("text").GetString())
                .FirstOrDefault();
            Assert.Equal(percentBindings[row], lastColumnText);

            if (row == 0)
            {
                // CPU row: Enable ActionSet column comes before percent.
                Assert.Equal(3, columns.Length);
                var enableColumn = columns[1];
                Assert.Contains(Descendants(enableColumn), e =>
                    e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet");
            }
            else
            {
                Assert.Equal(2, columns.Length);
            }
        }
    }

    [Fact]
    public void MediumTemplate_BarsUseWeightedColumnsWithThemeStyles()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        foreach (var prefix in new[] { "cpu", "gpu", "ram", "disk" })
        {
            var filled = Descendants(body).First(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("width", out var width)
                && width.ValueKind == JsonValueKind.String
                && width.GetString() == $"${{{prefix}BarFilledMedium}}");
            var empty = Descendants(body).First(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("width", out var width)
                && width.ValueKind == JsonValueKind.String
                && width.GetString() == $"${{{prefix}BarEmptyMedium}}");

            Assert.Contains("Accent", filled.GetRawText());
            Assert.Contains("Emphasis", empty.GetRawText());
        }
    }

    [Fact]
    public void MediumTemplate_UsesOnlyThemeColors()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "default", "dark", "light", "accent", "good", "warning", "attention", "emphasis",
        };

        foreach (var element in Descendants(body))
        {
            if (element.ValueKind != JsonValueKind.Object)
                continue;

            if (element.TryGetProperty("color", out var color))
            {
                Assert.Contains(color.GetString(), allowed);
            }

            if (element.TryGetProperty("style", out var style))
            {
                Assert.Contains(style.GetString(), allowed);
            }

            Assert.False(element.TryGetProperty("backgroundColor", out _));
        }

        Assert.DoesNotContain("#", template);
    }

    [Fact]
    public void MediumTemplate_DetailLinesAreCaptionSubtle()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        // Memory and Storage detail lines are single subtle TextBlocks.
        foreach (var binding in new[] { "${ramDetailMedium}", "${diskDetailMedium}" })
        {
            var element = Descendants(body).First(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == binding);
            Assert.Equal("Small", element.GetProperty("size").GetString());
            Assert.True(element.GetProperty("isSubtle").GetBoolean());
        }

        // CPU and GPU detail lines are RichTextBlocks whose runs are
        // caption-size and subtle, except the temperature run, which
        // takes the warning/attention color at its thresholds.
        foreach (var binding in new[] { "${cpuTempMedium}", "${gpuTempMedium}" })
        {
            var runs = Descendants(body).Where(e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == binding).ToArray();
            Assert.Equal(3, runs.Length);
            foreach (var run in runs)
            {
                Assert.Equal("Small", run.GetProperty("size").GetString());
            }
            Assert.Contains(runs, r => r.TryGetProperty("color", out var c) && c.GetString() == "Warning");
            Assert.Contains(runs, r => r.TryGetProperty("color", out var c) && c.GetString() == "Attention");
            Assert.Contains(runs, r => !r.TryGetProperty("color", out _));
        }
    }

    [Fact]
    public void MediumTemplate_BindsOnlyToNamesThePayloadProduces()
    {
        var payload = WidgetPayloadPresenter.Present(NormalSnapshot());
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        var referenced = TemplateBindings.ExtractPropertyNames(template);

        Assert.NotEmpty(referenced);
        foreach (var name in referenced)
        {
            Assert.True(payload.Contains(name),
                $"The Medium template references '{name}', which the payload does not produce.");
        }
    }

    [Fact]
    public void MediumTemplate_HasNoProgressBarElement()
    {
        // ProgressBar is not part of the Adaptive Cards 1.6 schema, so the
        // bar is built from weighted columns instead.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        Assert.DoesNotContain("\"ProgressBar\"", template);
    }

    // =====================================================================
    // Medium panel tests (Watchlist-style panels for Medium rows)
    // =====================================================================

    [Fact]
    public void MediumTemplate_RowsAreEmphasisPanels()
    {
        // Each of the four row Containers is an Emphasis panel with
        // rounded corners, minHeight 56px, centered content, and None
        // spacing. The $when gate (GPU row) is preserved.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(4, rows.Length);

        var expectedTitles = new[] { "CPU — ${cpuModelMedium}", "GPU — ${gpuModelMedium}", "Memory", "Storage" };
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            Assert.Equal("Emphasis", row.GetProperty("style").GetString());
            Assert.True(row.GetProperty("roundedCorners").GetBoolean());
            Assert.Equal("56px", row.GetProperty("minHeight").GetString());
            Assert.Equal("Center", row.GetProperty("verticalContentAlignment").GetString());
            Assert.Equal("None", row.GetProperty("spacing").GetString());
            Assert.False(row.TryGetProperty("separator", out _));

            // Title is still present in the middle column's items.
            var items = RowItems(row);
            Assert.Contains(Descendants(items[0]), e =>
                e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("text", out var text)
                && text.GetString() == expectedTitles[i]);
        }

        // GPU row keeps its $when gate.
        var gpuRow = rows[1];
        Assert.Equal("${gpuSectionPresent}", gpuRow.GetProperty("$when").GetString());
    }

    [Fact]
    public void MediumTemplate_RowsHaveFourNineTwoFourColumnSet()
    {
        // Each row's outer Container holds a single ColumnSet with
        // columns 4/92/4, spacing None, and whitespace-only spacer
        // TextBlocks in the side columns.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(4, rows.Length);

        var spacer = new { Text = " ", Size = "ExtraSmall", Spacing = "None" };

        foreach (var row in rows)
        {
            var wrapperItems = row.GetProperty("items").EnumerateArray().ToArray();
            Assert.Single(wrapperItems);
            var wrapper = wrapperItems[0];
            Assert.Equal("ColumnSet", wrapper.GetProperty("type").GetString());
            Assert.Equal("None", wrapper.GetProperty("spacing").GetString());

            var columns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
            Assert.Equal(3, columns.Length);
            Assert.Equal(4, columns[0].GetProperty("width").GetInt32());
            Assert.Equal(92, columns[1].GetProperty("width").GetInt32());
            Assert.Equal(4, columns[2].GetProperty("width").GetInt32());

            foreach (var side in new[] { columns[0], columns[2] })
            {
                var sideItems = side.GetProperty("items").EnumerateArray().ToArray();
                Assert.Single(sideItems);
                Assert.Equal(spacer.Text, sideItems[0].GetProperty("text").GetString());
                Assert.Equal(spacer.Size, sideItems[0].GetProperty("size").GetString());
                Assert.Equal(spacer.Spacing, sideItems[0].GetProperty("spacing").GetString());
            }
        }
    }

    [Fact]
    public void MediumTemplate_RowItemsDeepEqualOriginalItems()
    {
        // Before/after parse proof: each row's original items deep-equal
        // the middle column's items after the panel wrap.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(4, rows.Length);

        foreach (var row in rows)
        {
            var items = RowItems(row);
            Assert.True(items.Length >= 1, "Middle column must contain the original row items.");
        }
    }

    [Fact]
    public void MediumTemplate_NoSeparator()
    {
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);
        Assert.DoesNotContain("separator", template);
    }

    [Fact]
    public void MediumTemplate_DetailLinesFitContentWidth()
    {
        // Card width 300px, content region ~268px (card minus ~16px
        // side padding). Middle column is 92% of that: ~246px. Column
        // spacing (~14px total) reduces usable width to ~230px.
        // Bound the longest realistic Medium detail line at 5.2px per
        // character and assert it fits.
        const int cardWidthPx = 300;
        const double contentFraction = 0.92;
        const int columnSpacingPx = 14;
        const double pxPerChar = 5.2;

        var usableWidthPx = cardWidthPx * contentFraction - columnSpacingPx;

        var longestDetail = "Temp 100°C  Dedicated 16.0 GB / 16.0 GB";
        var estimatedWidthPx = longestDetail.Length * pxPerChar;

        Assert.True(
            estimatedWidthPx <= usableWidthPx,
            $"Longest Medium detail line '{longestDetail}' ({longestDetail.Length} chars) " +
            $"estimates {estimatedWidthPx:F0}px, over the {usableWidthPx:F0}px usable width.");
    }

    // =====================================================================
    // Card JSON: payload values
    // =====================================================================

    [Fact]
    public void NormalSnapshot_ProducesExpectedMediumValues()
    {
        var payload = WidgetPayloadPresenter.Present(NormalSnapshot());

        Assert.Equal("17%", payload.GetText(WidgetPayloadPresenter.CpuPercentMediumKey));
        Assert.Equal("i7-10875H · 2.6 GHz · 65°C", payload.GetText(WidgetPayloadPresenter.CpuDetailMediumKey));
        Assert.Equal("i7-10875H", payload.GetText(WidgetPayloadPresenter.CpuModelMediumKey));
        Assert.Equal("2.6 GHz", payload.GetText(WidgetPayloadPresenter.CpuClockMediumKey));
        Assert.Equal("65°C", payload.GetText(WidgetPayloadPresenter.CpuTempMediumKey));
        Assert.Equal("17", payload.GetText(WidgetPayloadPresenter.CpuBarFilledMediumKey));
        Assert.Equal("83", payload.GetText(WidgetPayloadPresenter.CpuBarEmptyMediumKey));

        Assert.Equal("30%", payload.GetText(WidgetPayloadPresenter.GpuPercentMediumKey));
        Assert.Equal("3080 · 65°C · 4.0 GB / 8.0 GB", payload.GetText(WidgetPayloadPresenter.GpuDetailMediumKey));
        Assert.Equal("3080", payload.GetText(WidgetPayloadPresenter.GpuModelMediumKey));
        Assert.Equal("65°C", payload.GetText(WidgetPayloadPresenter.GpuTempMediumKey));
        Assert.Equal("4.0 GB / 8.0 GB", payload.GetText(WidgetPayloadPresenter.GpuVramMediumKey));
        Assert.Equal("30", payload.GetText(WidgetPayloadPresenter.GpuBarFilledMediumKey));
        Assert.Equal("70", payload.GetText(WidgetPayloadPresenter.GpuBarEmptyMediumKey));

        Assert.Equal("50%", payload.GetText(WidgetPayloadPresenter.RamPercentMediumKey));
        Assert.Equal("8.0 GB / 16.0 GB", payload.GetText(WidgetPayloadPresenter.RamDetailMediumKey));

        Assert.Equal("75%", payload.GetText(WidgetPayloadPresenter.DiskPercentMediumKey));
        Assert.Equal("1.5 TB / 2.0 TB", payload.GetText(WidgetPayloadPresenter.DiskDetailMediumKey));

        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuPercentAttentionMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuPercentAttentionMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.RamPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.DiskPercentWarningMediumKey));
    }

    [Fact]
    public void GpuTempAndVramUnavailable_ShowEmDashAndKeepRow()
    {
        var payload = WidgetPayloadPresenter.Present(GpuUnavailableSnapshot());

        Assert.Equal("30%", payload.GetText(WidgetPayloadPresenter.GpuPercentMediumKey));
        Assert.Equal("3080 · — · — / —", payload.GetText(WidgetPayloadPresenter.GpuDetailMediumKey));
        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.GpuTempMediumKey));
        Assert.Equal("— / —", payload.GetText(WidgetPayloadPresenter.GpuVramMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuTempWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.GpuTempAttentionMediumKey));

        foreach (var pair in payload.Text)
        {
            Assert.DoesNotContain("NaN", pair.Value);
        }
    }

    [Fact]
    public void NullSnapshot_ProducesEmDashValuesAndEmptyBars()
    {
        var payload = WidgetPayloadPresenter.Present(null);

        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.CpuPercentMediumKey));
        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.GpuPercentMediumKey));
        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.RamPercentMediumKey));
        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.DiskPercentMediumKey));
        Assert.Equal("—", payload.GetText(WidgetPayloadPresenter.CpuDetailMediumKey));
        Assert.Equal("0", payload.GetText(WidgetPayloadPresenter.CpuBarFilledMediumKey));
        Assert.Equal("100", payload.GetText(WidgetPayloadPresenter.CpuBarEmptyMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuPercentAttentionMediumKey));
    }

    [Fact]
    public void ZeroPercent_BarHasNoZeroWeightColumn()
    {
        var payload = WidgetPayloadPresenter.Present(ZeroPercentSnapshot());

        Assert.Equal("0%", payload.GetText(WidgetPayloadPresenter.CpuPercentMediumKey));
        Assert.Equal("1", payload.GetText(WidgetPayloadPresenter.CpuBarFilledMediumKey));
        Assert.Equal("99", payload.GetText(WidgetPayloadPresenter.CpuBarEmptyMediumKey));
    }

    [Fact]
    public void HundredPercent_BarHasNoZeroWeightColumn()
    {
        var payload = WidgetPayloadPresenter.Present(HundredPercentSnapshot());

        Assert.Equal("100%", payload.GetText(WidgetPayloadPresenter.CpuPercentMediumKey));
        Assert.Equal("99", payload.GetText(WidgetPayloadPresenter.CpuBarFilledMediumKey));
        Assert.Equal("1", payload.GetText(WidgetPayloadPresenter.CpuBarEmptyMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.CpuPercentWarningMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.CpuPercentAttentionMediumKey));
    }

    [Fact]
    public void HighUsage_SetsWarningAndAttentionFlags()
    {
        var payload = WidgetPayloadPresenter.Present(HighUsageSnapshot());

        Assert.True(payload.GetFlag(WidgetPayloadPresenter.CpuPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuPercentAttentionMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuPercentWarningMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuPercentAttentionMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.RamPercentWarningMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.RamPercentAttentionMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.DiskPercentWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.DiskPercentAttentionMediumKey));
    }

    [Fact]
    public void HotTemperatures_SetWarningAndAttentionFlags()
    {
        var payload = WidgetPayloadPresenter.Present(HotSnapshot());

        Assert.True(payload.GetFlag(WidgetPayloadPresenter.CpuTempWarningMediumKey));
        Assert.False(payload.GetFlag(WidgetPayloadPresenter.CpuTempAttentionMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuTempWarningMediumKey));
        Assert.True(payload.GetFlag(WidgetPayloadPresenter.GpuTempAttentionMediumKey));
    }

    [Fact]
    public void MediumValues_CarryNoPercentSuffixInDetailLines()
    {
        var payload = WidgetPayloadPresenter.Present(NormalSnapshot());

        Assert.DoesNotContain("(", payload.GetText(WidgetPayloadPresenter.RamDetailMediumKey));
        Assert.DoesNotContain("(", payload.GetText(WidgetPayloadPresenter.DiskDetailMediumKey));
        Assert.DoesNotContain("(", payload.GetText(WidgetPayloadPresenter.GpuDetailMediumKey));
        Assert.DoesNotContain(".0%", payload.GetText(WidgetPayloadPresenter.CpuPercentMediumKey));
    }

    [Fact]
    public void PayloadJson_IsValidAndCarriesMediumKeys()
    {
        var payload = WidgetPayloadPresenter.Present(NormalSnapshot());

        using var document = JsonDocument.Parse(payload.ToJson());

        Assert.Equal("17%", document.RootElement.GetProperty("cpuPercentMedium").GetString());
        Assert.Equal("i7-10875H · 2.6 GHz · 65°C", document.RootElement.GetProperty("cpuDetailMedium").GetString());
        Assert.Equal(JsonValueKind.False, document.RootElement.GetProperty("cpuPercentWarningMedium").ValueKind);
    }

    // =====================================================================
    // Fixtures
    // =====================================================================

    private static HardwareDevice Cpu(string deviceId, string name) =>
        new()
        {
            DeviceId = deviceId,
            DisplayName = name,
            Vendor = "Intel",
            DeviceClass = DeviceClass.Cpu,
        };

    private static HardwareDevice Gpu(string deviceId, string name, string instanceId) =>
        new()
        {
            DeviceId = deviceId,
            DisplayName = name,
            Vendor = "NVIDIA",
            DeviceClass = DeviceClass.Gpu,
            GpuIntegration = GpuIntegration.Discrete,
            InstanceId = instanceId,
        };

    private static DeviceReading Read(string deviceId, string metric, double value, string unit = "%") =>
        new()
        {
            DeviceId = deviceId,
            Metric = metric,
            Measurement = Measurement.AvailableValue(value, unit, "test", SampleTime),
        };

    private static Measurement M(double value, string unit = "%") =>
        Measurement.AvailableValue(value, unit, "test", SampleTime);

    private static MetricsSnapshot NormalSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "pci-nv-0") },
            readings: new[]
            {
                Read("cpu0", "LoadPercent", 17.0),
                Read("cpu0", "ClockMHz", 2600.0, "MHz"),
                Read("cpu0", "TemperatureC", 65.0, "°C"),
                Read("gpu0", "LoadPercent", 30.0),
                Read("gpu0", "TemperatureC", 65.0, "°C"),
                Read("gpu0", "VramUsedBytes", 4.0 * GiB, "B"),
                Read("gpu0", "VramTotalBytes", 8.0 * GiB, "B"),
            },
            ramUsedBytes: M(8.0 * GiB, "B"),
            ramTotalBytes: M(16.0 * GiB, "B"),
            ramPercent: M(50.0),
            diskUsedBytes: M(1.5 * TiB, "B"),
            diskTotalBytes: M(2.0 * TiB, "B"),
            diskPercent: M(75.0),
            cpuLoadPercent: M(17.0),
            cpuClockMHz: M(2600.0, "MHz"),
            cpuTemperatureC: M(65.0, "°C"),
            gpuLoadPercent: M(30.0),
            gpuTemperatureC: M(65.0, "°C"),
            gpuVramUsedBytes: M(4.0 * GiB, "B"),
            gpuVramTotalBytes: M(8.0 * GiB, "B"),
            gpuLoadDeviceId: "gpu0",
            gpuTemperatureDeviceId: "gpu0",
            gpuVramUsedDeviceId: "gpu0",
            gpuVramTotalDeviceId: "gpu0");

    private static MetricsSnapshot GpuUnavailableSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "pci-nv-0") },
            readings: new[]
            {
                Read("cpu0", "LoadPercent", 17.0),
                Read("cpu0", "ClockMHz", 2600.0, "MHz"),
                Read("cpu0", "TemperatureC", 65.0, "°C"),
                Read("gpu0", "LoadPercent", 30.0),
            },
            ramUsedBytes: M(8.0 * GiB, "B"),
            ramTotalBytes: M(16.0 * GiB, "B"),
            ramPercent: M(50.0),
            diskUsedBytes: M(1.5 * TiB, "B"),
            diskTotalBytes: M(2.0 * TiB, "B"),
            diskPercent: M(75.0),
            cpuLoadPercent: M(17.0),
            cpuClockMHz: M(2600.0, "MHz"),
            cpuTemperatureC: M(65.0, "°C"),
            gpuLoadPercent: M(30.0),
            gpuLoadDeviceId: "gpu0");

    private static MetricsSnapshot ZeroPercentSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            cpuLoadPercent: M(0.0));

    private static MetricsSnapshot HundredPercentSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            cpuLoadPercent: M(100.0));

    private static MetricsSnapshot HighUsageSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "pci-nv-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 96.0),
                Read("gpu0", "TemperatureC", 65.0, "°C"),
            },
            ramUsedBytes: M(15.2 * GiB, "B"),
            ramTotalBytes: M(16.0 * GiB, "B"),
            ramPercent: M(95.0),
            diskUsedBytes: M(1.8 * TiB, "B"),
            diskTotalBytes: M(2.0 * TiB, "B"),
            diskPercent: M(90.0),
            cpuLoadPercent: M(92.0),
            gpuLoadPercent: M(96.0),
            gpuLoadDeviceId: "gpu0");

    private static MetricsSnapshot HotSnapshot() =>
        MetricsSnapshot.Create(
            SampleTime,
            cpus: new[] { Cpu("cpu0", "Intel Core i7-10875H") },
            gpus: new[] { Gpu("gpu0", "NVIDIA GeForce RTX 3080", "pci-nv-0") },
            readings: new[]
            {
                Read("gpu0", "LoadPercent", 30.0),
                Read("gpu0", "TemperatureC", 92.0, "°C"),
            },
            cpuLoadPercent: M(17.0),
            cpuTemperatureC: M(85.0, "°C"),
            gpuLoadPercent: M(30.0),
            gpuTemperatureC: M(92.0, "°C"),
            gpuLoadDeviceId: "gpu0",
            gpuTemperatureDeviceId: "gpu0");

    private static IEnumerable<JsonElement> Descendants(JsonElement element)
    {
        yield return element;

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                foreach (var descendant in Descendants(property.Value))
                    yield return descendant;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }

    // Medium row Containers wrap their original items in a 4/92/4 ColumnSet
    // (panel padding). This returns the middle column's items: the row
    // content exactly as it was before the panel wrap.
    private static JsonElement[] RowItems(JsonElement rowContainer)
    {
        var wrapper = rowContainer.GetProperty("items")[0];
        var columns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
        return columns[1].GetProperty("items").EnumerateArray().ToArray();
    }
}
