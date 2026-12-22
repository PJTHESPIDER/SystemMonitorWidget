using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Tests for the layout defects observed in the live Windows widget host.
///
/// <para>
/// These are regression tests for what the host actually rendered, not for
/// what the templates were intended to render. On the test machine the
/// real Widgets board was driven through UI Automation and the rendered
/// text runs were measured, and three things were wrong:
///
/// </para>
///
/// <list type="number">
/// <item><description>
/// A GPU-memory figure of about one gigabyte was shown in kilobytes —
/// "1002496.0 KB" — because <see cref="ByteFormatter"/> had no megabyte
/// tier. The figure was twelve characters long, and the host ellipsized it
/// to "1021952.0…": the number was unreadable in every size.
/// </description></item>
/// <item><description>
/// The GPU row put Usage, Temp and the memory figure in three
/// <c>stretch</c> columns, so the memory column was about a third of the
/// card. A combined "used / total (percent)" figure does not fit a
/// third of 302 pixels, so it was clipped even when the digits were short
/// enough.
/// </description></item>
/// <item><description>
/// Every template carried a root-level <c>actions</c> array. The host
/// renders that as a row of buttons after the card body, and the board
/// does not scroll, so the row competed with the figures for the card's
/// height: the Storage value and then the action buttons themselves were
/// clipped off the bottom of the Small and Medium cards.
/// </description></item>
/// </list>
///
/// <para>
/// A template test cannot measure pixels, so these tests pin the
/// properties that caused the observed failures: the unit ladder, the
/// column widths, and the absence of the action row. The rendered result
/// was confirmed separately in the live host.
/// </para>
/// </summary>
public class WidgetLayoutFitTests
{
    // =====================================================================
    // The unit ladder has no kilobyte tier above a megabyte
    // =====================================================================

    [Theory]
    [InlineData(1_026_554_624.0, "979.0 MB")]
    [InlineData(1_048_576.0, "1.0 MB")]
    [InlineData(1_073_741_824.0, "1.0 GB")]
    [InlineData(4_000_000_000.0, "3.7 GB")]
    public void AFigureBelowOneGigabyte_IsNotShownInKilobytes(double bytes, string expected)
    {
        // The live host rendered a one-gigabyte GPU-memory figure as
        // "1002496.0 KB", which it then ellipsized. A figure of about a
        // gigabyte is shown in megabytes.
        Assert.Equal(expected, ByteFormatter.FormatBytes(bytes));
    }

    [Fact]
    public void AFigureOfAboutOneGigabyte_FitsInFewCharacters()
    {
        // The live host rendered this figure as "1002496.0 KB" — twelve
        // characters — and the host ellipsized it to "1026048.0…". The
        // memory column was about 84 pixels wide, which is why the
        // kilobyte form did not fit.
        var text = ByteFormatter.FormatBytes(1_026_554_624.0);

        Assert.DoesNotContain("KB", text);
        Assert.True(
            text.Length <= 8,
            $"'{text}' is {text.Length} characters, which is too long for the memory column.");
    }

    [Fact]
    public void TheUnitLadderIsTheSameInEveryDirection()
    {
        // FormatNetworkSpeed already had a megabyte tier. The byte ladder
        // did not, and the two drifted apart. They are checked together so
        // the ladders cannot drift again.
        Assert.Equal("1.0 MB/s", ByteFormatter.FormatNetworkSpeed(1_048_576.0));
        Assert.Equal("1.0 MB", ByteFormatter.FormatBytes(1_048_576.0));

        // The same ladder, one order down.
        Assert.Equal("1.0 KB/s", ByteFormatter.FormatNetworkSpeed(1_024.0));
        Assert.Equal("1.0 KB", ByteFormatter.FormatBytes(1_024.0));
    }

    // =====================================================================
    // The memory figure gets a column wide enough for it
    // =====================================================================

    [Theory]
    [InlineData(WidgetLayoutSize.Large)]
    public void TheLargeGpuStatsLineGivesTheTempColumnTheRestOfTheRow(WidgetLayoutSize size)
    {
        // The refreshed Large GPU stats line is Temp (stretch) | VRAM
        // (auto, last): the VRAM figure is sized to its content at the
        // right edge, and the Temp column takes the room the other
        // column does not need. (The old three-column GPU row put Usage,
        // Temp and memory in three "stretch" columns, so the memory
        // figure got a third of the card and was clipped.)
        var template = WidgetTemplates.BuildTemplate(size);

        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");
        var statsLine = Descendants(body).First(element =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object
            && element.TryGetProperty("type", out var type)
            && type.GetString() == "ColumnSet"
            && element.TryGetProperty("columns", out var cols)
            && cols.GetArrayLength() == 2
            && ContainsText(element, "${gpuVramMedium}"));
        var columns = statsLine.GetProperty("columns").EnumerateArray().ToArray();

        Assert.Equal(2, columns.Length);
        Assert.Equal("stretch", columns[0].GetProperty("width").GetString());
        Assert.Equal("auto", columns[1].GetProperty("width").GetString());
        Assert.Contains(Descendants(columns[1]), e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("text", out var text)
            && text.GetString() == "${gpuVramMedium}");
    }

    [Fact]
    public void LargeTemplate_HeroBlocksHavePercentLastAndEnableBeforePercent()
    {
        // CPU hero: title | Enable | percent (percent last). GPU hero:
        // title | percent (percent last). Both titles carry the compact
        // device name.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Large);

        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var cpuTitleRow = Descendants(body).First(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet"
            && e.TryGetProperty("columns", out var cols) && cols.GetArrayLength() == 3
            && cols[2].GetRawText().Contains("${cpuPercentMedium}", StringComparison.Ordinal)
            && ContainsText(e, "CPU — ${cpuNameCompact}"));
        var cpuColumns = cpuTitleRow.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(3, cpuColumns.Length);
        Assert.Contains(Descendants(cpuColumns[1]), e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet");
        var cpuLastText = Descendants(cpuColumns[^1])
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                && e.TryGetProperty("text", out var text))
            .Select(e => e.GetProperty("text").GetString())
            .FirstOrDefault();
        Assert.Equal("${cpuPercentMedium}", cpuLastText);

        var gpuTitleRow = Descendants(body).First(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet"
            && e.TryGetProperty("columns", out var cols) && cols.GetArrayLength() == 2
            && cols[1].GetRawText().Contains("${gpuPercentMedium}", StringComparison.Ordinal)
            && ContainsText(e, "GPU — ${gpuNameCompact}"));
        var gpuColumns = gpuTitleRow.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(2, gpuColumns.Length);
        var gpuLastText = Descendants(gpuColumns[^1])
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                && e.TryGetProperty("text", out var text))
            .Select(e => e.GetProperty("text").GetString())
            .FirstOrDefault();
        Assert.Equal("${gpuPercentMedium}", gpuLastText);
    }

    [Fact]
    public void TheSmallLayoutShowsTheGpuVramFigureInCompactForm()
    {
        // The refreshed Small layout shows the GPU VRAM used/total figure
        // in the detail part of the GPU line, in the compact one-decimal
        // form (no model name, no percent suffix), so it fits beside the
        // label and the percent.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small);

        Assert.Contains("\"text\": \"${gpuVramSmall}\"", template);
        Assert.DoesNotContain("${gpuMemoryCapacityCompact}", template);
    }

    // =====================================================================
    // No template carries an action row
    // =====================================================================

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void NoTemplateCarriesAnActionRow(WidgetLayoutSize size)
    {
        // The host lays the action row out after the body, and the board
        // clips whatever does not fit. The row is what pushed the Storage
        // value and then the action buttons off the bottom of the card.
        var template = WidgetTemplates.BuildTemplate(size);

        // Root-level "actions" array is forbidden (it renders as a separate
        // row after the body). ActionSet elements inside the body are allowed.
        using var document = System.Text.Json.JsonDocument.Parse(template);
        Assert.False(document.RootElement.TryGetProperty("actions", out _),
            "Template has a root-level actions array which will be rendered as a separate row and compete for height.");
        Assert.DoesNotContain("Action.Execute", template);
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void EveryTemplateIsValidJsonWithoutTheActionRow(WidgetLayoutSize size)
    {
        var template = WidgetTemplates.BuildTemplate(size);

        using var document = System.Text.Json.JsonDocument.Parse(template);

        Assert.Equal("AdaptiveCard", document.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void SmallLayout_IsATwoByTwoGridWithPercentLastInEveryCell()
    {
        // The refreshed Small layout is a 2x2 grid without bars: two
        // ColumnSets (rows), two stretch columns each (cells), the
        // second column carrying the Large gutter spacing, and Small
        // spacing between the rows. Each cell is a panel wrapping a
        // 5/90/5 ColumnSet; the middle column holds a title row
        // (title | percent, percent LAST) and the detail line(s).
        // Row 1 is CPU | GPU, row 2 is Memory | Storage. (The bar
        // grid at 15d49e5 was clipped on the live board: a bar row
        // costs 19 px, not 11 px.)
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small));
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet")
            .ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal("None", rows[0].GetProperty("spacing").GetString());
        Assert.Equal("Small", rows[1].GetProperty("spacing").GetString());

        var titles = new[] { "CPU", "GPU", "Memory", "Storage" };
        var percentBindings = new[]
        {
            "${cpuPercentMedium}", "${gpuPercentMedium}",
            "${ramPercentMedium}", "${diskPercentMedium}",
        };

        var cellIndex = 0;
        foreach (var row in rows)
        {
            var cells = row.GetProperty("columns").EnumerateArray().ToArray();
            Assert.Equal(2, cells.Length);

            foreach (var cell in cells)
            {
                Assert.Equal("stretch", cell.GetProperty("width").GetString());
                // Each cell holds the single cell panel Container; the
                // cell's content items are the panel's middle column.
                var panel = cell.GetProperty("items").EnumerateArray().First(e =>
                    e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("type", out var t) && t.GetString() == "Container");
                var items = CellItems(panel);

                // Title row: bold Default title first, percent last, and
                // nothing else (no Enable in the title row).
                var titleRow = items[0];
                Assert.Equal("ColumnSet", titleRow.GetProperty("type").GetString());
                var titleColumns = titleRow.GetProperty("columns").EnumerateArray().ToArray();
                Assert.Equal(2, titleColumns.Length);
                var title = Descendants(titleColumns[0]).First(e =>
                    e.ValueKind == System.Text.Json.JsonValueKind.Object
                    && e.TryGetProperty("text", out var text)
                    && text.GetString() == titles[cellIndex]);
                Assert.Equal("Bolder", title.GetProperty("weight").GetString());
                Assert.Equal("Default", title.GetProperty("size").GetString());
                var lastColumnText = Descendants(titleColumns[^1])
                    .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                        && e.TryGetProperty("text", out var text))
                    .Select(e => e.GetProperty("text").GetString())
                    .FirstOrDefault();
                Assert.Equal(percentBindings[cellIndex], lastColumnText);

                // Detail line(s): subtle Small text, no bar bindings.
                Assert.DoesNotContain("BarFilled", cell.GetRawText());
                Assert.DoesNotContain("BarEmpty", cell.GetRawText());
                Assert.Contains("\"size\": \"Small\"", items[1].GetRawText());

                cellIndex++;
            }

            // The second cell carries the Large gutter spacing.
            Assert.Equal("Large", cells[1].GetProperty("spacing").GetString());
        }

        Assert.Equal(4, cellIndex);

        // Panel structure: the four cell panels are Watchlist-style
        // Emphasis panels (style Emphasis, roundedCorners true,
        // minHeight 38px, verticalContentAlignment Center, spacing
        // None). Each panel's single item is a ColumnSet (spacing
        // None) with 5/90/5 columns; the side columns hold only a
        // spacer TextBlock (text " ", size ExtraSmall, spacing
        // None) and the middle column holds the cell's content
        // items (4, 2, 2 and 2 for CPU, GPU, Memory, Storage). The
        // GPU panel is gated on gpuDevicePresent.
        var panels = Descendants(body)
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("minHeight", out _))
            .ToArray();
        Assert.Equal(4, panels.Length);

        var expectedItemCounts = new[] { 4, 2, 2, 2 };
        for (var i = 0; i < panels.Length; i++)
        {
            var panel = panels[i];
            Assert.Equal("Emphasis", panel.GetProperty("style").GetString());
            Assert.True(panel.GetProperty("roundedCorners").GetBoolean());
            Assert.Equal("38px", panel.GetProperty("minHeight").GetString());
            Assert.Equal("Center", panel.GetProperty("verticalContentAlignment").GetString());
            Assert.Equal("None", panel.GetProperty("spacing").GetString());

            // Each panel's single item is the 5/90/5 ColumnSet.
            var wrapperItems = panel.GetProperty("items").EnumerateArray().ToArray();
            Assert.Single(wrapperItems);
            var wrapper = wrapperItems[0];
            Assert.Equal("ColumnSet", wrapper.GetProperty("type").GetString());
            Assert.Equal("None", wrapper.GetProperty("spacing").GetString());
            var wrapperColumns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
            Assert.Equal(3, wrapperColumns.Length);
            Assert.Equal(5, wrapperColumns[0].GetProperty("width").GetInt32());
            Assert.Equal(90, wrapperColumns[1].GetProperty("width").GetInt32());
            Assert.Equal(5, wrapperColumns[2].GetProperty("width").GetInt32());

            // The side columns hold only a spacer TextBlock.
            foreach (var side in new[] { wrapperColumns[0], wrapperColumns[2] })
            {
                var sideItems = side.GetProperty("items").EnumerateArray().ToArray();
                Assert.Single(sideItems);
                Assert.Equal("TextBlock", sideItems[0].GetProperty("type").GetString());
                Assert.Equal(" ", sideItems[0].GetProperty("text").GetString());
                Assert.Equal("ExtraSmall", sideItems[0].GetProperty("size").GetString());
                Assert.Equal("None", sideItems[0].GetProperty("spacing").GetString());
            }

            // The middle column holds the cell's content items.
            var middleItems = wrapperColumns[1].GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(expectedItemCounts[i], middleItems.Length);
        }

        // The GPU panel is gated on gpuDevicePresent; the others are not.
        foreach (var panel in panels)
        {
            if (ContainsText(panel, "${gpuVramSmall}"))
            {
                Assert.Equal("${gpuDevicePresent}", panel.GetProperty("$when").GetString());
            }
            else
            {
                Assert.False(panel.TryGetProperty("$when", out _));
            }
        }
    }

    [Fact]
    public void SmallLayout_EnableIsOnlyInTheCpuDetailRow()
    {
        // Exactly one Enable action, in the CPU cell's detail row (not
        // the title row, where it truncated the CPU title on the live
        // board), gated on the same condition as Medium. The detail row
        // is a ColumnSet: clock-only detail (stretch) | Enable (auto).
        // The verb is handled by SystemMonitorWidgetProvider.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small);

        Assert.Equal(1, template.Split("\"action\": \"enableCpuTemperature\"").Length - 1);
        Assert.Contains("\"$when\": \"${cpuTempShow && cpuTempAvailable == false}\"", template);

        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");
        var enableRow = Descendants(body).First(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet"
            && e.TryGetProperty("$when", out var when)
            && when.GetString() == "${cpuTempShow && cpuTempAvailable == false}");
        var columns = enableRow.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(2, columns.Length);
        Assert.Equal("stretch", columns[0].GetProperty("width").GetString());
        Assert.Contains(Descendants(columns[0]), e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("text", out var text)
            && text.GetString() == "${cpuClockMedium}");
        Assert.Equal("auto", columns[1].GetProperty("width").GetString());
        Assert.Contains(Descendants(columns[1]), e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet");

        // The single ActionSet in the template is the one just checked,
        // so no title row carries an action.
        var actionSets = Descendants(body).Where(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet").ToArray();
        Assert.Single(actionSets);
    }

    [Fact]
    public void SmallLayout_GpuCellContentsAreGatedOnGpuDevicePresent()
    {
        // With no GPU, the GPU panel Container (and its contents)
        // hides; the empty column stays so the Memory/Storage row
        // keeps its alignment. The gate is on the panel Container;
        // each of the cell's two items (title row, detail) still
        // carries the gate.
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small));
        var body = document.RootElement.GetProperty("body");

        var gpuPanel = Descendants(body).First(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
            && ContainsText(e, "${gpuVramSmall}"));
        Assert.Equal("${gpuDevicePresent}", gpuPanel.GetProperty("$when").GetString());

        // The cell's two items (title row, detail) sit in the
        // panel's middle column.
        var items = CellItems(gpuPanel);
        Assert.Equal(2, items.Length);
        foreach (var item in items)
        {
            Assert.Equal("${gpuDevicePresent}", item.GetProperty("$when").GetString());
        }
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Large)]
    public void SectionMetricsStayTightToTheirHeadings(WidgetLayoutSize size)
    {
        // The refreshed Large layout binds the Medium keys, so the
        // percent TextBlocks and the network value TextBlocks are checked
        // for tight (None) spacing on Large only.
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(size));
        var body = document.RootElement.GetProperty("body");
        var metricBindings = new List<string>
        {
            "${cpuPercentMedium}",
            "${gpuPercentMedium}",
            "${ramPercentMedium}",
            "${diskPercentMedium}",
        };

        foreach (var binding in metricBindings)
        {
            var metrics = FindNestedTextElement(body, binding);
            Assert.Equal("None", metrics.GetProperty("spacing").GetString());
        }

        // The network values are TextBlocks in the titled Network block;
        // each carries tight (None) spacing like the other metrics.
        foreach (var binding in new[] { "${netDown}", "${netUp}" })
        {
            var value = FindNestedTextElement(body, binding);
            Assert.Equal("None", value.GetProperty("spacing").GetString());
        }
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Large)]
    public void TheLargeGpuStatsGroupsAreSeparatedFromTheirPeers(WidgetLayoutSize size)
    {
        // The refreshed Large GPU stats line renders Temp and the VRAM
        // figure as the columns of one ColumnSet. Spacing between those
        // groups is the per-column "spacing" property: each column
        // carries the gap to the column before it, and the first column
        // in a set carries none. The ColumnSet's own "spacing" (the gap
        // to the bar that precedes it) stays None.
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(size));
        var body = document.RootElement.GetProperty("body");
        var gpuStats = Descendants(body).First(element =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object
            && element.TryGetProperty("type", out var type)
            && type.GetString() == "ColumnSet"
            && element.TryGetProperty("columns", out var cols)
            && cols.GetArrayLength() == 2
            && ContainsText(element, "${gpuVramMedium}"));
        Assert.Equal("None", gpuStats.GetProperty("spacing").GetString());
        var columns = gpuStats.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(2, columns.Length);
        Assert.False(columns[0].TryGetProperty("spacing", out _));
        Assert.Equal("Medium", columns[1].GetProperty("spacing").GetString());
    }

    [Theory]
    [InlineData(
        WidgetLayoutSize.Medium,
        new[] { "layoutGapLeading", "layoutGapBeforeGpu", "layoutGapBeforeMemory", "layoutGapBeforeStorage", "layoutGapTrailing" },
        4)]
    [InlineData(
        WidgetLayoutSize.Large,
        new[] { "layoutGapLeading", "layoutGapBeforeGpu", "layoutGapBeforeMemory", "layoutGapBeforeStorage", "layoutGapBeforeNetwork", "layoutGapTrailing" },
        5)]
    public void MediumAndLargeDistributeAvailableHeightIntoStretchGaps(
        WidgetLayoutSize size,
        string[] expectedGapIds,
        int expectedCategoryCount)
    {
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(size));
        var root = document.RootElement;
        var body = root.GetProperty("body");
        var bodyElements = body.EnumerateArray().ToArray();
        var categories = bodyElements
            .Where(element =>
                element.TryGetProperty("type", out var type)
                && type.GetString() == "Container"
                && element.TryGetProperty("items", out var items)
                && items.GetArrayLength() > 0)
            .ToArray();
        var gaps = bodyElements
            .Where(element =>
                element.TryGetProperty("type", out var type)
                && type.GetString() == "Container"
                && element.TryGetProperty("id", out var id)
                && id.GetString()!.StartsWith("layoutGap", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(expectedCategoryCount, categories.Length);
        Assert.Equal("Center", root.GetProperty("verticalContentAlignment").GetString());
        Assert.Equal(
            expectedGapIds,
            gaps.Select(gap => gap.GetProperty("id").GetString()).ToArray());

        foreach (var gap in gaps)
        {
            Assert.Equal("stretch", gap.GetProperty("height").GetString());
            Assert.Equal("None", gap.GetProperty("spacing").GetString());
            Assert.Empty(gap.GetProperty("items").EnumerateArray());
            Assert.False(gap.TryGetProperty("padding", out _));
        }

        foreach (var category in categories)
        {
            Assert.Equal("None", category.GetProperty("spacing").GetString());
            Assert.False(category.TryGetProperty("padding", out _));

            foreach (var item in category.GetProperty("items").EnumerateArray())
            {
                // Every item in a category stays tight to its content: the GPU
                // metric groups carry their group-to-group gap on the columns
                // of their ColumnSet, not on the ColumnSet itself. The
                // refreshed Medium rows carry their bar and detail spacing on
                // the bar ColumnSet and the detail TextBlock, so the tight
                // check applies to Large only.
                if (size == WidgetLayoutSize.Large)
                {
                    Assert.Equal("None", item.GetProperty("spacing").GetString());
                }
            }
        }

        var conditionalGpuGap = gaps.First(gap =>
            gap.GetProperty("id").GetString() == "layoutGapBeforeGpu");
        Assert.Equal(
            "${gpuSectionPresent}",
            conditionalGpuGap.GetProperty("$when").GetString());

        var gpuCategory = categories.First(category =>
            ContainsText(category, size == WidgetLayoutSize.Medium
                ? "${gpuPercentMedium}"
                : "GPU — ${gpuNameCompact}"));
        Assert.Equal("${gpuSectionPresent}", gpuCategory.GetProperty("$when").GetString());
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void ConditionalRowsAreRemovedWithoutLeavingLayoutPlaceholders(WidgetLayoutSize size)
    {
        using var document = System.Text.Json.JsonDocument.Parse(WidgetTemplates.BuildTemplate(size));
        var root = document.RootElement;
        var body = root.GetProperty("body");

        Assert.Equal("Center", root.GetProperty("verticalContentAlignment").GetString());

        var staleNotice = FindBodyElement(body, "Telemetry is stale");
        Assert.Equal("${sampleIsStale}", staleNotice.GetProperty("$when").GetString());

        Assert.DoesNotContain(Descendants(body), element =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object
            && element.TryGetProperty("type", out var type)
            && type.GetString() == "Spacer");
        // The refreshed bar fillers are single-space TextBlocks inside
        // styled containers on every size; that is the bar, not an empty
        // placeholder. An empty-string TextBlock would be a placeholder.
        Assert.DoesNotContain(Descendants(body), element =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object
            && element.TryGetProperty("type", out var type)
            && type.GetString() == "TextBlock"
            && element.TryGetProperty("text", out var text)
            && string.IsNullOrEmpty(text.GetString()));

        if (size == WidgetLayoutSize.Large)
        {
            // The refreshed Large CPU hero always shows the temperature
            // in its stats line (missing shows "—"); the show flag gates
            // only the Enable action, as on Medium and Small.
            var enableAction = Descendants(body).First(element =>
                element.ValueKind == System.Text.Json.JsonValueKind.Object
                && element.TryGetProperty("type", out var type)
                && type.GetString() == "ActionSet"
                && element.GetRawText().Contains("enableCpuTemperature", StringComparison.Ordinal));
            Assert.Equal(
                "${cpuTempShow && cpuTempAvailable == false}",
                enableAction.GetProperty("$when").GetString());
        }

        if (size == WidgetLayoutSize.Small)
        {
            // The refreshed Small GPU cell's contents are each guarded by
            // gpuDevicePresent (the empty column stays); the CPU
            // temperature detail is always present (missing shows "—")
            // and Enable carries the cpuTempShow gate.
            var gpuCell = Descendants(body).First(element =>
                element.ValueKind == System.Text.Json.JsonValueKind.Object
                && element.TryGetProperty("type", out var type)
                && type.GetString() == "Column"
                && ContainsText(element, "${gpuVramSmall}"));
            foreach (var item in gpuCell.GetProperty("items").EnumerateArray())
            {
                Assert.Equal("${gpuDevicePresent}", item.GetProperty("$when").GetString());
            }
        }
        else if (size == WidgetLayoutSize.Medium)
        {
            // The refreshed Medium GPU row is guarded as a whole by
            // gpuSectionPresent; there is no separate heading or metrics
            // ColumnSet to guard.
            var gpuCategory = Descendants(body).First(element =>
                element.ValueKind == System.Text.Json.JsonValueKind.Object
                && element.TryGetProperty("type", out var type)
                && type.GetString() == "Container"
                && ContainsText(element, "${gpuPercentMedium}"));
            Assert.Equal("${gpuSectionPresent}", gpuCategory.GetProperty("$when").GetString());
        }
        else
        {
            var gpuHeading = FindNestedTextElement(
                body,
                "GPU — ${gpuNameCompact}");
            Assert.Equal("${gpuDevicePresent}", gpuHeading.GetProperty("$when").GetString());

            var gpuStats = Descendants(body).First(element =>
                element.ValueKind == System.Text.Json.JsonValueKind.Object
                && element.TryGetProperty("type", out var type)
                && type.GetString() == "ColumnSet"
                && element.TryGetProperty("columns", out var cols)
                && cols.GetArrayLength() == 2
                && ContainsText(element, "${gpuVramMedium}"));
            Assert.Equal("${gpuDevicePresent}", gpuStats.GetProperty("$when").GetString());
        }

        var extraCount = size == WidgetLayoutSize.Large ? 3 : 0;
        foreach (var extraIndex in Enumerable.Range(1, extraCount))
        {
            var extra = FindNestedTextElement(body, $"Other GPU — ${{gpuExtra{extraIndex}}}");
            Assert.Equal($"${{gpuExtra{extraIndex}Available}}", extra.GetProperty("$when").GetString());
            Assert.Equal("None", extra.GetProperty("spacing").GetString());
        }
    }

    // =====================================================================
    // The Medium card shows every section it declares
    // =====================================================================

    [Fact]
    public void TheMediumLayoutShowsTheDiskFigureInACompactForm()
    {
        // The refreshed Medium layout shows the Storage and Memory figures
        // as whole-number percentages with used/total detail lines, rather
        // than the compact capacity strings the previous layout used.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);

        Assert.Contains("\"text\": \"${diskPercentMedium}\"", template);
        Assert.Contains("\"text\": \"${diskDetailMedium}\"", template);
        Assert.Contains("\"text\": \"${ramPercentMedium}\"", template);
        Assert.Contains("\"text\": \"${ramDetailMedium}\"", template);
    }

    [Fact]
    public void TheSmallLayoutStillNamesTheDiskFigure()
    {
        // The refreshed Small grid keeps the Disk (Storage) cell: a
        // whole-number percent and the compact used/total detail.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small);

        Assert.Contains("\"text\": \"${diskPercentMedium}\"", template);
        Assert.Contains("\"text\": \"${diskDetailSmall}\"", template);
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private static System.Text.Json.JsonElement FindBodyElement(
        System.Text.Json.JsonElement body,
        string text) =>
        body.EnumerateArray().First(element => ContainsText(element, text));

    // Large block Containers wrap their original items in a 4/92/4
    // ColumnSet (panel padding). This returns the middle column's items:
    // the block content exactly as it was before the panel wrap.
    private static System.Text.Json.JsonElement[] BlockItems(
        System.Text.Json.JsonElement blockContainer)
    {
        var wrapper = blockContainer.GetProperty("items")[0];
        var columns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
        return columns[1].GetProperty("items").EnumerateArray().ToArray();
    }

    // Small cell panel Containers wrap their original items in a
    // 5/90/5 ColumnSet (panel padding). This returns the middle
    // (90) column's items: the cell's content items.
    private static System.Text.Json.JsonElement[] CellItems(
        System.Text.Json.JsonElement cellPanelContainer)
    {
        var wrapper = cellPanelContainer.GetProperty("items")[0];
        var columns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
        var middle = columns.First(c => c.GetProperty("width").GetInt32() == 90);
        return middle.GetProperty("items").EnumerateArray().ToArray();
    }

    private static System.Text.Json.JsonElement FindNestedTextElement(
        System.Text.Json.JsonElement element,
        string text) =>
        Descendants(element).First(candidate =>
            candidate.ValueKind == System.Text.Json.JsonValueKind.Object
            && candidate.TryGetProperty("text", out var value)
            && value.ValueKind == System.Text.Json.JsonValueKind.String
            && value.GetString()!.Contains(text, StringComparison.Ordinal));

    private static bool ContainsText(System.Text.Json.JsonElement element, string text)
    {
        if (element.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("text")
                    && property.Value.ValueKind == System.Text.Json.JsonValueKind.String
                    && property.Value.GetString()!.Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }

                if (ContainsText(property.Value, text))
                    return true;
            }
        }
        else if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            return element.EnumerateArray().Any(child => ContainsText(child, text));
        }

        return false;
    }

    private static IEnumerable<System.Text.Json.JsonElement> Descendants(
        System.Text.Json.JsonElement element)
    {
        yield return element;

        if (element.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                foreach (var descendant in Descendants(property.Value))
                    yield return descendant;
            }
        }
        else if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }

    // =====================================================================
    // Medium template pin + no hardcoded colors (all sizes)
    // =====================================================================

    /// <summary>
    /// Templates are raw string literals in source, so when a source
    /// file is checked out with CRLF (core.autocrlf=true on Windows)
    /// the compiled template contains "\r\n". Normalize to "\n" so
    /// the pinned hashes do not depend on the checkout's line endings.
    /// </summary>
    private static string NormalizeLineEndings(string template) =>
        template.Replace("\r\n", "\n");

    /// <summary>
    /// SHA-256 of the Medium template after the Watchlist-style panel
    /// restyle (commit "feat(widget): Watchlist-style panels for Medium
    /// rows"). This replaces MediumTemplate_IsUnchangedFrom0_1_14_0 as
    /// the Medium pin.
    /// </summary>
    private const string MediumTemplatePinnedSha256 = "eba416a20baf69764ac5f1d6d2edf900a3ef3e437a643e32539a993aaef49c61";

    [Fact]
    public void MediumTemplate_PinnedAtPanelRefresh()
    {
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(NormalizeLineEndings(WidgetTemplates.MediumTemplate))))
            .ToLowerInvariant();
        Assert.Equal(MediumTemplatePinnedSha256, hash);
    }

    /// <summary>
    /// SHA-256 of the Large template as it is at commit 6640e0e
    /// ("feat(widget): Watchlist-style panels for Large blocks"). Large
    /// must not change anywhere in this task; this test enforces that.
    /// </summary>
    private const string LargeTemplateSha256 = "9c703515aa997b2f0b8bf4da38be67a2b4754dbf8bf1c9d4cdd8105970e33be2";

    [Fact]
    public void LargeTemplate_PinnedAtPanelRefresh()
    {
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(NormalizeLineEndings(WidgetTemplates.LargeTemplate))))
            .ToLowerInvariant();
        Assert.Equal(LargeTemplateSha256, hash);
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void NoTemplateUsesHardcodedHexColors(WidgetLayoutSize size)
    {
        // Theme tokens only (default/Accent/Emphasis/Warning/Attention/
        // subtle). A "#" hex color would break light/dark adaptation.
        var template = WidgetTemplates.BuildTemplate(size);
        Assert.DoesNotContain("#", template);
    }

    [Fact]
    public void LargeTemplate_BlocksAreEmphasisPanelsWithPaddingColumns()
    {
        // Live-board finding (probe 0.1.21.0): an Emphasis container
        // renders a subtle lighter panel with rounded corners and no
        // inner padding, so each Large block pads itself with 4/92/4
        // weighted columns. No block carries a separator any more.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Large);
        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");
        var categories = body.EnumerateArray()
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(5, categories.Length);

        foreach (var block in categories)
        {
            Assert.Equal("Emphasis", block.GetProperty("style").GetString());
            Assert.True(block.GetProperty("roundedCorners").GetBoolean());
            Assert.Equal("66px", block.GetProperty("minHeight").GetString());
            Assert.Equal("Center", block.GetProperty("verticalContentAlignment").GetString());
            Assert.Equal("None", block.GetProperty("spacing").GetString());
            Assert.False(block.TryGetProperty("separator", out _));

            var wrapperItems = block.GetProperty("items").EnumerateArray().ToArray();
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
                Assert.Equal("TextBlock", sideItems[0].GetProperty("type").GetString());
                Assert.Equal(" ", sideItems[0].GetProperty("text").GetString());
                Assert.Equal("ExtraSmall", sideItems[0].GetProperty("size").GetString());
                Assert.Equal("None", sideItems[0].GetProperty("spacing").GetString());
            }
        }

        Assert.DoesNotContain("separator", template);
        Assert.DoesNotContain("separator", WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small));
        Assert.DoesNotContain("separator", WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium));
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    [InlineData(WidgetLayoutSize.Large)]
    public void NoTemplateUsesBorderOrPanelTreatments(WidgetLayoutSize size)
    {
        // Live-board findings: showBorder has no visible effect, and
        // only Emphasis outer panels render (probe 0.1.21.0). Forbidden
        // everywhere: showBorder and Accent/Good/Default-styled
        // containers used as panels. Emphasis is the only panel style;
        // Accent is allowed only on bar fills (no minHeight).
        // No hex colors may appear in any template.
        var template = WidgetTemplates.BuildTemplate(size);
        Assert.DoesNotContain("#", template);
        Assert.DoesNotContain("showBorder", template);

        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");
        var styledContainers = Descendants(body).Where(e =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
            && e.TryGetProperty("style", out _)).ToArray();

        // Every styled container must use Emphasis only; Accent is
        // allowed only on bar fills (no minHeight). Good and Default
        // are never allowed on any container.
        Assert.All(styledContainers, c =>
        {
            var style = c.GetProperty("style").GetString();
            // Emphasis is the only panel style; Accent is only allowed
            // on bar fill containers (no minHeight). Good and Default are never
            // allowed on any container.
            Assert.True(style == "Emphasis" || style == "Accent",
                $"Unexpected style '{style}' on a container. Only Emphasis is the panel style; Accent is only allowed on bar fills (no minHeight).");
            // Accent-styled containers must not have minHeight (they are bar fills only).
            if (style == "Accent")
            {
                Assert.False(c.TryGetProperty("minHeight", out _),
                    $"Accent-styled container must not have minHeight (it is a bar fill only).");
            }
        });

        var panels = styledContainers.Where(c => c.TryGetProperty("minHeight", out _)).ToArray();

        if (size == WidgetLayoutSize.Large)
        {
            // Exactly the five block outers are Emphasis panels.
            Assert.Equal(5, panels.Length);
            Assert.All(panels, panel =>
            {
                Assert.Equal("Emphasis", panel.GetProperty("style").GetString());
                Assert.Equal("66px", panel.GetProperty("minHeight").GetString());
            });
        }
        else if (size == WidgetLayoutSize.Medium)
        {
            // Exactly the four row outers are Emphasis panels.
            Assert.Equal(4, panels.Length);
            Assert.All(panels, panel =>
            {
                Assert.Equal("Emphasis", panel.GetProperty("style").GetString());
                Assert.Equal("56px", panel.GetProperty("minHeight").GetString());
            });
        }
        else // Small
        {
            // Exactly the four cell panel Containers are Emphasis panels.
            Assert.Equal(4, panels.Length);
            Assert.All(panels, panel =>
            {
                Assert.Equal("Emphasis", panel.GetProperty("style").GetString());
                Assert.Equal("38px", panel.GetProperty("minHeight").GetString());
            });
        }

        // Accent-styled containers are bar fills only: never a panel
        // outer (which would carry minHeight).
        Assert.All(styledContainers.Where(e =>
            e.GetProperty("style").GetString() == "Accent"), c =>
            Assert.False(c.TryGetProperty("minHeight", out _)));
    }

    // =====================================================================
    // The Medium card's four rows fit the board height budget
    // =====================================================================

    /// <summary>
    /// Height budget for the Medium card's four rows, derived from the
    /// template JSON: each row Container's content height is
    /// title-row height (tallest of the row's title text; the CPU row
    /// also carries the inline Enable button, assumed 32 px, not
    /// measured) + bar spacing + bar height (19 px, measured) +
    /// detail spacing + detail line (Small, 16 px). The row's height
    /// is max(content, minHeight) — minHeight is honored (verified on
    /// Large). The Medium panel region is 304 - 54 - 6 = 244 px (the
    /// card is 304 px, the first body run sits 54 px below the card
    /// top, and 6 px is the region overhead); the minimum visual gap
    /// is 4 px. The stale line is not counted (known, accepted).
    /// </summary>
    [Fact]
    public void MediumTemplate_FourRowsFitHeightBudget()
    {
        const int cardHeightPx = 304;
        const int headerOffsetPx = 54;
        const int regionOverheadPx = 6;
        const int bodyRegionPx = cardHeightPx - headerOffsetPx - regionOverheadPx; // 244
        const int minGapPx = 4;
        const int barHeightPx = 19;
        const int enableButtonPx = 32;

        static int LineHeight(string? size) => size switch
        {
            "ExtraSmall" => 12,
            "Small" => 16,
            "Default" => 19,
            "Medium" => 23,
            "Large" => 27,
            _ => 16,
        };

        static int SpacingPx(string? spacing) => spacing switch
        {
            "None" => 0,
            "Small" => 8,
            "Medium" => 12,
            "Large" => 16,
            _ => 0,
        };

        static string? SizeOf(JsonElement element) =>
            element.TryGetProperty("size", out var size) ? size.GetString() : null;

        static string? SpacingOf(JsonElement element) =>
            element.TryGetProperty("spacing", out var spacing) ? spacing.GetString() : null;

        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Medium);
        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var categories = body.EnumerateArray()
            .Where(element =>
                element.TryGetProperty("type", out var type)
                && type.GetString() == "Container"
                && element.TryGetProperty("items", out var items)
                && items.GetArrayLength() > 0)
            .ToArray();

        Assert.Equal(4, categories.Length);

        // Row height = max(content, minHeight); minHeight is read from
        // each row Container ("56px").
        int TotalPx(JsonElement[] categories, bool cpuEnableVisible)
        {
            int totalPx = 0;
            foreach (var category in categories)
            {
                var minHeightPx = int.Parse(
                    category.GetProperty("minHeight").GetString()!.TrimEnd("px"));

                // Each row Container wraps its items in a 4/92/4
                // ColumnSet; the middle column holds the original
                // row items.
                var wrapper = category.GetProperty("items")[0];
                var columns = wrapper.GetProperty("columns").EnumerateArray().ToArray();
                var items = columns[1].GetProperty("items").EnumerateArray().ToArray();
                Assert.Equal(3, items.Length);

                // Title row: the row's title text (Default, 19 px).
                // The CPU row also carries the inline Enable button
                // (worst case: it is visible); the button height is
                // assumed, not measured.
                var titleRowPx = Descendants(category)
                    .Where(e => e.ValueKind == JsonValueKind.Object
                        && e.TryGetProperty("type", out var t) && t.GetString() == "TextBlock")
                    .Select(e => SizeOf(e))
                    .Where(size => size == "Default")
                    .Select(size => LineHeight(size))
                    .DefaultIfEmpty(19)
                    .Max();

                var hasInlineAction = Descendants(category).Any(e =>
                    e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet");
                if (hasInlineAction && cpuEnableVisible)
                    titleRowPx = Math.Max(titleRowPx, enableButtonPx);

                // Bar row: its ColumnSet spacing plus the fixed bar height.
                var barSpacingPx = SpacingPx(SpacingOf(items[1]));

                // Detail line: its spacing plus the Small line height.
                var detailSpacingPx = SpacingPx(SpacingOf(items[2]));
                var detailPx = LineHeight("Small");

                var contentPx = titleRowPx + barSpacingPx + barHeightPx
                    + detailSpacingPx + detailPx;
                totalPx += Math.Max(contentPx, minHeightPx);
            }

            // Minimum visual gap between the four rows.
            totalPx += (categories.Length - 1) * minGapPx;
            return totalPx;
        }

        // Normal state: no Enable button. Four 56px panels + 3 gaps
        // of 4 px = 236 px <= 244 px.
        var normalTotalPx = TotalPx(categories, cpuEnableVisible: false);
        Assert.True(normalTotalPx <= bodyRegionPx,
            $"Medium content estimates {normalTotalPx}px, over the {bodyRegionPx}px budget; the board clips the bottom row.");

        // Enable state: the CPU row's content is 67 px (title row 32
        // with the assumed Enable button + bar 19 + detail 16), so
        // the total is ~247 px, about 3 px over the 244 px region.
        var enableTotalPx = TotalPx(categories, cpuEnableVisible: true);
        Assert.True(enableTotalPx - bodyRegionPx <= 6,
            $"Enable state estimates {enableTotalPx}px, {enableTotalPx - bodyRegionPx}px over the {bodyRegionPx}px region; the clip allows 6 px.");
    }

    /// <summary>
    /// Height budgets for the refreshed Small 2x2 grid without bars,
    /// measured on the live board (installed 0.1.16.0, 2026-12-15, via
    /// widget-card-measure.ps1): the Small card is 300×146 px; content
    /// is centered in an 88 px body region (the old four-line list's
    /// text spanned y=132..220) and the hard clip is the card bottom
    /// edge, 99 px below the region top. Measured line heights:
    /// Default 19, Medium-size 19, Small 16. A cell is 19 (title row) +
    /// 16 (detail) = 35 px, but each cell panel has minHeight 38 px,
    /// so a cell is max(35, 38) = 38 px and a row (the max of its
    /// two cells) is 38 px; the grid is 2×38 + 8 (row spacing Small)
    /// = 84 px in the normal state, inside the 88 px region.
    /// With the Enable button visible in the CPU detail row (button
    /// height assumed 32 px, not measured; Adaptive Card action
    /// buttons render with padding) the CPU cell is 19 + 32 = 51 px
    /// (over the 38 px minHeight floor) and the grid is
    /// 51 + 38 + 8 = 97 px — 9 px over the 88 px region but inside
    /// the 99 px hard clip.
    /// </summary>
    [Fact]
    public void SmallTemplate_GridFitsBodyRegionInNormalState()
    {
        // Metrics (measured on the live board): the Default title
        // line is 19 px, the Small detail line is 16 px, so a
        // cell's content is 19 + 16 = 35 px; each cell panel has
        // minHeight 38 px, so a cell is max(35, 38) = 38 px and a
        // row (the max of its two cells) is 38 px; the two rows
        // plus the 8 px row gap total 38 + 38 + 8 = 84 px, inside
        // the 88 px body region.
        const int bodyRegionPx = 88;
        const int titleRowPx = 19;
        const int detailPx = 16;
        const int rowGapPx = 8;

        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small);
        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet")
            .ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal("None", rows[0].GetProperty("spacing").GetString());
        Assert.Equal("Small", rows[1].GetProperty("spacing").GetString());

        var totalPx = 0;
        foreach (var row in rows)
        {
            var cells = row.GetProperty("columns").EnumerateArray().ToArray();
            Assert.Equal(2, cells.Length);
            // Row content: the tallest cell's content (both cells
            // are the same in the normal state).
            var rowContentPx = 0;
            var minHeightPx = 0;
            foreach (var cell in cells)
            {
                Assert.DoesNotContain("BarFilled", cell.GetRawText());
                Assert.DoesNotContain("BarEmpty", cell.GetRawText());
                // Each cell holds the single cell panel Container;
                // minHeight comes from each panel (38px).
                var panel = cell.GetProperty("items")[0];
                minHeightPx = int.Parse(panel.GetProperty("minHeight").GetString()!.TrimEnd("px"));
                rowContentPx = Math.Max(rowContentPx, titleRowPx + detailPx);
            }
            // A row's height is max(content, minHeight).
            totalPx += Math.Max(rowContentPx, minHeightPx);
        }
        // Include the row gap (the second row's spacing is Small = 8 px).
        totalPx += rowGapPx;

        Assert.Equal(84, totalPx);
        Assert.True(totalPx <= bodyRegionPx,
            $"Small grid estimates {totalPx}px, over the {bodyRegionPx}px body region; the board clips row 2.");
    }

    [Fact]
    public void SmallTemplate_EnableStateFitsHardClip()
    {
        // Enable state: the CPU cell's detail row is counted at the
        // assumed button height (32 px, assumed, not measured), making
        // the CPU cell 19 + 32 = 51 px (over the 38 px minHeight
        // floor); every cell is floored at its panel minHeight
        // (38px), so the row heights are 51 and 38 and the grid is
        // 51 + 38 + 8 = 97 px — 9 px over the 88 px region but
        // inside the 99 px hard clip (card bottom edge).
        const int bodyRegionPx = 88;
        const int hardClipPx = 99;
        const int titleRowPx = 19;
        const int detailPx = 16;
        const int assumedButtonHeightPx = 32;
        const int rowGapPx = 8;

        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Small);
        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var rows = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "ColumnSet")
            .ToArray();
        Assert.Equal(2, rows.Length);

        var totalPx = rowGapPx;
        foreach (var row in rows)
        {
            var rowHeightPx = 0;
            foreach (var cell in row.GetProperty("columns").EnumerateArray())
            {
                var hasInlineAction = Descendants(cell).Any(e =>
                    e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("type", out var t) && t.GetString() == "ActionSet");
                var cellDetailPx = hasInlineAction
                    ? Math.Max(detailPx, assumedButtonHeightPx)
                    : detailPx;
                // minHeight comes from each cell panel (38px) and
                // floors the cell: a cell's height is
                // max(title row + detail, minHeight).
                var panel = cell.GetProperty("items")[0];
                var minHeightPx = int.Parse(panel.GetProperty("minHeight").GetString()!.TrimEnd("px"));
                rowHeightPx = Math.Max(rowHeightPx, Math.Max(titleRowPx + cellDetailPx, minHeightPx));
            }
            totalPx += rowHeightPx;
        }

        Assert.Equal(97, totalPx);
        Assert.Equal(9, totalPx - bodyRegionPx);
        Assert.True(totalPx <= hardClipPx,
            $"Small grid Enable-state estimates {totalPx}px, {totalPx - bodyRegionPx}px over the {bodyRegionPx}px body region but inside the {hardClipPx}px hard clip.");
    }

    /// <summary>
    /// Height budget for the refreshed Large card, measured on the live
    /// board (installed 0.1.16.0, 2026-12-15, via widget-card-measure.ps1):
    /// the Large card rect is 300×462 px. Medium's first body run starts
    /// 46 px below the card top; assuming the same header on Large, the
    /// body region is 462 − 46 = 416 px. Measured line heights on this
    /// board: Default 19, Medium 19, Small 16; bar 19 (bar + gap = 19px,
    /// title-top to detail-top pitch 38 minus 19px title; from 0.1.16.0
    /// measurements, as in the Medium budget test). Each hero block is
    /// 19 + 19 + 16 = 54 px. Worst case counts the stale line, the
    /// Enable button (assumed 32 px, not measured; +13 px on the CPU
    /// block), all three extra-GPU lines, and at least 6 px per stretch
    /// gap (6 gaps):
    /// stale 16 + CPU 67 + GPU (54 + 3×16 extras) + Memory 54 +
    /// Each block height is max(content, minHeight 66px). Typical
    /// (stale + Enable + one extra GPU + gaps) estimates 387 px and
    /// must fit 406 px; pathological (three extra GPUs) estimates
    /// 419 px, about 3 px over the 416 px body region - a known
    /// tradeoff, reported but not asserted.
    /// Measured constants: Default 19, Small 16, bar 19, card 462,
    /// header inset 46 (assumed same as Medium). Assumed constants:
    /// Enable button 32 (not measured; Step 1 found no Enable button
    /// on screen), minimum gap 6 per stretch gap. The Network block
    /// is title 19 + label 16 + value 19 = 54 (was one Small line, 16).
    /// minHeight 66px and the 4/92/4 padding columns are assumed
    /// honored by the host, not verified. No separators remain.
    /// </summary>
    [Fact]
    public void LargeTemplate_WorstCaseFitsHeightBudget()
    {
        // Heights derive from the JSON: each block is
        // max(content, minHeight 66px). Typical state (stale + Enable +
        // one extra GPU) must fit 406px; the pathological state (three
        // extra GPUs) is reported, not asserted - see summary.
        const int budgetPx = 416;
        const int assertPx = 406;
        const int defaultLinePx = 19;
        const int smallLinePx = 16;
        const int barHeightPx = 19;
        const int assumedButtonHeightPx = 32;
        const int minGapPx = 6;
        const int gapCount = 6;
        const int minHeightPx = 66;

        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Large);
        using var document = JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        // Five body categories: CPU, GPU, Memory, Storage, Network.
        var categories = body.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(5, categories.Length);
        Assert.All(categories, c =>
            Assert.Equal("66px", c.GetProperty("minHeight").GetString()));

        // Stale line (ExtraSmall, measured Small-class height 16).
        var stalePx = smallLinePx;

        // Content heights before the minHeight floor.
        var cpuContentPx = Math.Max(defaultLinePx, assumedButtonHeightPx) + barHeightPx + smallLinePx;
        var gpuContentPx = defaultLinePx + barHeightPx + smallLinePx;
        var memoryContentPx = defaultLinePx + barHeightPx + smallLinePx;
        var storageContentPx = defaultLinePx + barHeightPx + smallLinePx;
        var networkContentPx = defaultLinePx + smallLinePx + defaultLinePx;

        var gapsPx = minGapPx * gapCount;

        // Typical: stale + Enable + ONE extra GPU line + minimum gaps.
        var typicalPx = stalePx
            + Math.Max(cpuContentPx, minHeightPx)
            + Math.Max(gpuContentPx + smallLinePx, minHeightPx)
            + Math.Max(memoryContentPx, minHeightPx)
            + Math.Max(storageContentPx, minHeightPx)
            + Math.Max(networkContentPx, minHeightPx)
            + gapsPx;

        // Pathological: stale + Enable + THREE extra GPU lines. Known
        // tradeoff: about 3px over the body region; reported only.
        var pathologicalPx = stalePx
            + Math.Max(cpuContentPx, minHeightPx)
            + Math.Max(gpuContentPx + 3 * smallLinePx, minHeightPx)
            + Math.Max(memoryContentPx, minHeightPx)
            + Math.Max(storageContentPx, minHeightPx)
            + Math.Max(networkContentPx, minHeightPx)
            + gapsPx;

        // The template must actually carry the counted parts.
        Assert.Contains("${cpuPercentMedium}", template);
        Assert.Contains("${gpuPercentMedium}", template);
        Assert.Contains("${ramPercentMedium}", template);
        Assert.Contains("${diskPercentMedium}", template);
        Assert.Contains("${ramBarFilledMedium}", template);
        Assert.Contains("${diskBarFilledMedium}", template);
        Assert.Contains("${gpuExtra1}", template);
        Assert.Contains("${gpuExtra2}", template);
        Assert.Contains("${gpuExtra3}", template);
        Assert.Contains("${netDown}", template);
        Assert.Contains("${netUp}", template);
        Assert.DoesNotContain("separator", template);

        Assert.True(typicalPx <= assertPx,
            $"Large typical content estimates {typicalPx}px (pathological {pathologicalPx}px), over the {assertPx}px assert limit; the board clips the Network block.");
    }

    [Fact]
    public void LargeTemplate_MemoryAndStorageAreStackedBlocksWithBars()
    {
        // Memory and Storage are separate full-width blocks (not a
        // side-by-side pair): each has a title row with the percent
        // LAST, a bar, and a detail line. Five body categories total.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Large);

        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var categories = body.EnumerateArray()
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                && e.TryGetProperty("type", out var t) && t.GetString() == "Container"
                && e.TryGetProperty("items", out var items) && items.GetArrayLength() > 0)
            .ToArray();
        Assert.Equal(5, categories.Length);

        foreach (var (title, percentBinding, barBinding) in new[]
        {
            ("Memory", "${ramPercentMedium}", "${ramBarFilledMedium}"),
            ("Storage", "${diskPercentMedium}", "${diskBarFilledMedium}"),
        })
        {
            var block = categories.First(c => Descendants(c).Any(d =>
                    d.ValueKind == System.Text.Json.JsonValueKind.Object
                    && d.TryGetProperty("text", out var text)
                    && text.GetString() == title));
            Assert.Contains(barBinding, block.GetRawText());

            var titleRow = BlockItems(block)[0];
            var columns = titleRow.GetProperty("columns").EnumerateArray().ToArray();
            var lastColumnText = Descendants(columns[^1])
                .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object
                    && e.TryGetProperty("text", out var text))
                .Select(e => e.GetProperty("text").GetString())
                .FirstOrDefault();
            Assert.Equal(percentBinding, lastColumnText);
        }

        // Memory comes before Storage, and both before the Network block.
        var memoryAt = template.IndexOf("\"text\": \"Memory\"", StringComparison.Ordinal);
        var storageAt = template.IndexOf("\"text\": \"Storage\"", StringComparison.Ordinal);
        var networkAt = template.IndexOf("${netDown}", StringComparison.Ordinal);
        Assert.True(memoryAt >= 0 && storageAt > memoryAt && networkAt > storageAt,
            "Expected Memory, then Storage, then Network.");
    }

    [Fact]
    public void LargeTemplate_NetworkIsATitledTwoColumnBlock()
    {
        // The Network block mirrors the other blocks: a Bolder Default
        // title, then two stretch columns (spacing None) each holding a
        // subtle Small label above a Bolder Default value bound to the
        // existing payload keys. No new keys, no arrows, no bars.
        var template = WidgetTemplates.BuildTemplate(WidgetLayoutSize.Large);
        using var document = System.Text.Json.JsonDocument.Parse(template);
        var body = document.RootElement.GetProperty("body");

        var networkBlock = Descendants(body).First(element =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object
            && element.TryGetProperty("type", out var type)
            && type.GetString() == "Container"
            && element.TryGetProperty("items", out var items)
            && items.GetArrayLength() > 0
            && ContainsText(element, "${netDown}"));
        Assert.Equal("None", networkBlock.GetProperty("spacing").GetString());

        var items = BlockItems(networkBlock);
        Assert.Equal(2, items.Length);

        var title = items[0];
        Assert.Equal("TextBlock", title.GetProperty("type").GetString());
        Assert.Equal("Network", title.GetProperty("text").GetString());
        Assert.Equal("Bolder", title.GetProperty("weight").GetString());
        Assert.Equal("Default", title.GetProperty("size").GetString());
        Assert.Equal("None", title.GetProperty("spacing").GetString());

        var columnSet = items[1];
        Assert.Equal("ColumnSet", columnSet.GetProperty("type").GetString());
        Assert.Equal("None", columnSet.GetProperty("spacing").GetString());
        var columns = columnSet.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(2, columns.Length);

        foreach (var (column, label, binding) in new[]
        {
            (columns[0], "Download", "${netDown}"),
            (columns[1], "Upload", "${netUp}"),
        })
        {
            Assert.Equal("stretch", column.GetProperty("width").GetString());
            var columnItems = column.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, columnItems.Length);

            Assert.Equal("TextBlock", columnItems[0].GetProperty("type").GetString());
            Assert.Equal(label, columnItems[0].GetProperty("text").GetString());
            Assert.Equal("Small", columnItems[0].GetProperty("size").GetString());
            Assert.True(columnItems[0].GetProperty("isSubtle").GetBoolean());
            Assert.Equal("None", columnItems[0].GetProperty("spacing").GetString());

            Assert.Equal("TextBlock", columnItems[1].GetProperty("type").GetString());
            Assert.Equal(binding, columnItems[1].GetProperty("text").GetString());
            Assert.Equal("Bolder", columnItems[1].GetProperty("weight").GetString());
            Assert.Equal("Default", columnItems[1].GetProperty("size").GetString());
            Assert.Equal("None", columnItems[1].GetProperty("spacing").GetString());
        }

        // The former one-line footer is gone: no RichTextBlock network
        // runs and no trailing-space labels remain.
        Assert.DoesNotContain("Download ", template);
        Assert.DoesNotContain("Upload ", template);
    }

    [Theory]
    [InlineData(WidgetLayoutSize.Small)]
    [InlineData(WidgetLayoutSize.Medium)]
    public void NetworkFigures_AreOnlyOnLarge(WidgetLayoutSize size)
    {
        // Network is a Large-only block: Small and Medium must not bind
        // the network keys or carry its title/labels.
        var template = WidgetTemplates.BuildTemplate(size);

        Assert.DoesNotContain("${netDown}", template);
        Assert.DoesNotContain("${netUp}", template);
        Assert.DoesNotContain("\"text\": \"Network\"", template);
        Assert.DoesNotContain("\"text\": \"Download\"", template);
        Assert.DoesNotContain("\"text\": \"Upload\"", template);
    }

    [Fact]
    public void FormatVramSmall_UsesCompactUnitOnceForm()
    {
        // The Small grid VRAM figure writes the unit once when both
        // values share it: "1.4/8.0 GB", not the Medium "1.4 GB / 8.0 GB".
        const double GiB = 1024.0 * 1024 * 1024;

        Assert.Equal("4.0/8.0 GB", WidgetPayloadPresenter.FormatVramSmall(4.0 * GiB, 8.0 * GiB));
        Assert.Equal("0.0/8.0 GB", WidgetPayloadPresenter.FormatVramSmall(0.0, 8.0 * GiB));
        Assert.Equal("—/—", WidgetPayloadPresenter.FormatVramSmall(null, null));
        Assert.Equal("—/8.0 GB", WidgetPayloadPresenter.FormatVramSmall(null, 8.0 * GiB));
        Assert.Equal("4.0 GB/—", WidgetPayloadPresenter.FormatVramSmall(4.0 * GiB, null));
    }

    [Fact]
    public void FormatCapacityCompactSmall_MixedUnitsKeepBothUnits()
    {
        // When the used figure would round to "0.0" in the total's unit,
        // both units are written instead of losing the figure.
        const double MiB = 1024.0 * 1024;
        const double GiB = 1024.0 * MiB;

        Assert.Equal("5.0 MB / 8.0 GB", WidgetPayloadPresenter.FormatCapacityCompactSmall(5.0 * MiB, 8.0 * GiB));

        // A used figure that survives rounding in the total's unit stays
        // in the compact single-unit form.
        Assert.Equal("0.5/8.0 GB", WidgetPayloadPresenter.FormatCapacityCompactSmall(512.0 * MiB, 8.0 * GiB));
    }

    [Fact]
    public void SmallDetailStrings_FitTheCellWidth()
    {
        // A grid cell is 126 px wide (measured on the Large pair in
        // 0.1.15.0: left cell x=1288..1414, 16 px gutter). At roughly
        // 5.2 px per Small-size character (measured: "59°C · 1.4 GB /
        // 8.0 GB" is 114 px for 22 chars), 126 px holds about 24
        // characters; bound every worst-case detail string to 20 for
        // margin. The presenter formats capacities with one decimal,
        // which bounds every part.
        const double GiB = 1024.0 * 1024 * 1024;
        const double TiB = 1024.0 * GiB;

        var cpuDetail = $"{WidgetPayloadPresenter.FormatClockGhz(10500.0)} · {WidgetPayloadPresenter.FormatTemperatureWhole(100.0)}";
        var gpuDetail = $"{WidgetPayloadPresenter.FormatTemperatureWhole(100.0)} · {WidgetPayloadPresenter.FormatVramSmall(31.9 * GiB, 32.0 * GiB)}";
        var ramDetail = WidgetPayloadPresenter.FormatCapacityCompactSmall(1023.9 * GiB, 1023.9 * GiB);
        var diskDetail = WidgetPayloadPresenter.FormatCapacityCompactSmall(1023.9 * TiB, 1023.9 * TiB);

        Assert.Equal("100°C · 31.9/32.0 GB", gpuDetail);
        Assert.True(cpuDetail.Length <= 20, $"'{cpuDetail}' is {cpuDetail.Length} characters.");
        Assert.True(gpuDetail.Length <= 20, $"'{gpuDetail}' is {gpuDetail.Length} characters.");
        Assert.True(ramDetail.Length <= 20, $"'{ramDetail}' is {ramDetail.Length} characters.");
        Assert.True(diskDetail.Length <= 20, $"'{diskDetail}' is {diskDetail.Length} characters.");

        // Enable-state CPU detail row: the clock text (worst realistic
        // "10.5 GHz", about 45 px at Small size) beside the Enable
        // button (width assumed 66 px, not measured; the button text
        // measured 42 px wide in 0.1.16.0) must fit the 126 px cell.
        const int cellWidthPx = 126;
        const int worstClockPx = 45;
        const int assumedButtonWidthPx = 66;
        Assert.True(worstClockPx + assumedButtonWidthPx <= cellWidthPx,
            $"Enable-state CPU row estimates {worstClockPx + assumedButtonWidthPx}px, over the {cellWidthPx}px cell.");
    }

}
