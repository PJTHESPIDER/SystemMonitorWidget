using System.Linq;
using System.Text.Json;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

public sealed class WidgetHardwareStatsOrderTests
{
    [Fact]
    public void SmallTemplate_ShowsCpuAndGpuTemperatureBeforeSecondStat()
    {
        using var document = Parse(WidgetLayoutSize.Small);

        AssertInlineOrder(document.RootElement, "RichTextBlock", "${cpuTempMedium}", "${cpuClockMedium}");
        AssertInlineOrder(document.RootElement, "RichTextBlock", "${gpuTempMedium}", "${gpuVramSmall}");

        var unavailableCpuLine = FindDeepestNode(
            document.RootElement,
            "ColumnSet",
            "${cpuClockMedium}",
            "Enable");
        Assert.NotNull(unavailableCpuLine);
        var unavailableText = CollectTextValues(unavailableCpuLine!.Value).ToArray();
        Assert.Contains("${cpuClockMedium}", unavailableText);
        Assert.Contains("Enable", unavailableText);
        Assert.DoesNotContain(" · ", unavailableText);
    }

    [Fact]
    public void MediumTemplate_ShowsModelInTitleAndTemperatureFirstDetails()
    {
        using var document = Parse(WidgetLayoutSize.Medium);

        AssertMediumHardwareSection(document.RootElement, "${cpuModelMedium}", "Temp ", "${cpuTempMedium}", "Clock ", "${cpuClockMedium}");
        AssertMediumHardwareSection(document.RootElement, "${gpuModelMedium}", "Temp ", "${gpuTempMedium}", "${gpuVramLabel} ", "${gpuVramMedium}");
    }

    [Fact]
    public void LargeTemplate_ShowsTemperatureInLeftColumn()
    {
        using var document = Parse(WidgetLayoutSize.Large);

        AssertColumnOrder(document.RootElement, "${cpuTempMedium}", "${cpuClockMedium}");
        AssertColumnOrder(document.RootElement, "${gpuTempMedium}", "${gpuVramMedium}");
    }

    private static JsonDocument Parse(WidgetLayoutSize size) =>
        JsonDocument.Parse(WidgetTemplates.BuildTemplate(size));

    private static void AssertTitle(JsonElement root, string expectedText, string modelBinding)
    {
        var title = FindDeepestNode(root, "TextBlock", modelBinding);
        Assert.NotNull(title);
        Assert.Equal(expectedText, title!.Value.GetProperty("text").GetString());
        Assert.False(title.Value.GetProperty("wrap").GetBoolean());
    }

    private static void AssertInlineOrder(JsonElement root, string nodeType, params string[] bindings)
    {
        var richText = FindDeepestNode(root, nodeType, bindings);
        Assert.NotNull(richText);
        var inlineTexts = richText!.Value.GetProperty("inlines")
            .EnumerateArray()
            .Select(inline => inline.GetProperty("text").GetString())
            .ToArray();

        AssertBindingOrder(inlineTexts, bindings);
    }

    private static void AssertColumnOrder(JsonElement root, params string[] bindings)
    {
        var columnSet = FindDeepestNode(root, "ColumnSet", bindings);
        Assert.NotNull(columnSet);
        var columns = columnSet!.Value.GetProperty("columns").EnumerateArray()
            .Select(column => CollectTextValues(column).ToArray())
            .ToArray();
        var positions = bindings.Select(binding =>
            System.Array.FindIndex(columns, texts => texts.Contains(binding))).ToArray();

        Assert.All(positions, position => Assert.True(position >= 0, $"Binding not found in a column: {string.Join(", ", bindings)}"));
        Assert.Equal(positions.OrderBy(position => position), positions);
    }

    private static void AssertMediumHardwareSection(
        JsonElement root,
        string modelBinding,
        string firstLabel,
        string firstBinding,
        string secondLabel,
        string secondBinding)
    {
        var panel = FindDeepestNode(root, "Container", modelBinding);
        Assert.NotNull(panel);
        var wrapper = panel!.Value.GetProperty("items")[0];
        var middleColumn = wrapper.GetProperty("columns")[1];
        var items = middleColumn.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, items.Length);

        var title = FindDeepestNode(items[0], "TextBlock", modelBinding);
        Assert.NotNull(title);
        Assert.False(title!.Value.GetProperty("wrap").GetBoolean());
        Assert.Equal("ColumnSet", items[1].GetProperty("type").GetString());

        var statRow = items[2];
        Assert.Equal("ColumnSet", statRow.GetProperty("type").GetString());
        var columns = statRow.GetProperty("columns").EnumerateArray().ToArray();
        Assert.Equal(2, columns.Length);
        var firstTexts = CollectTextValues(columns[0]).ToArray();
        var secondTexts = CollectTextValues(columns[1]).ToArray();
        Assert.Contains(firstLabel, firstTexts);
        Assert.Contains(firstBinding, firstTexts);
        Assert.Contains(secondLabel, secondTexts);
        Assert.Contains(secondBinding, secondTexts);
        AssertBindingOrder(firstTexts, firstLabel, firstBinding);
        AssertBindingOrder(secondTexts, secondLabel, secondBinding);
    }

    private static void AssertBindingOrder(string?[] texts, params string[] bindings)
    {
        var positions = bindings.Select(binding => System.Array.FindIndex(texts, text => text == binding)).ToArray();

        Assert.All(positions, position => Assert.True(position >= 0, $"Binding not found in inline text: {string.Join(", ", bindings)}"));
        Assert.Equal(positions.OrderBy(position => position), positions);
    }

    private static JsonElement? FindDeepestNode(JsonElement element, string nodeType, params string[] bindings)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var found = FindDeepestNode(item, nodeType, bindings);
                if (found.HasValue)
                    return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var found = FindDeepestNode(property.Value, nodeType, bindings);
                if (found.HasValue)
                    return found;
            }

            if (element.TryGetProperty("type", out var type)
                && type.GetString() == nodeType)
            {
                var texts = CollectTextValues(element).ToArray();
                if (bindings.All(binding => texts.Any(text => text?.Contains(binding, System.StringComparison.Ordinal) == true)))
                    return element;
            }
        }

        return null;
    }

    private static System.Collections.Generic.IEnumerable<string?> CollectTextValues(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var text in CollectTextValues(item))
                    yield return text;
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if ((property.NameEquals("text") || property.NameEquals("title"))
                    && property.Value.ValueKind == JsonValueKind.String)
                    yield return property.Value.GetString();

                foreach (var text in CollectTextValues(property.Value))
                    yield return text;
            }
        }
    }
}
