using System;
using System.Collections.Generic;

namespace System_Monitor.Services
{
    /// <summary>
    /// The Adaptive Card templates the widget renders.
    ///
    /// <para><b>Template rules</b></para>
    ///
    /// <list type="bullet">
    /// <item><description>
    /// Every template binds only to names the payload actually produces. A
    /// name that is not in the payload would render as an empty string,
    /// which is indistinguishable from a real value; the payload therefore
    /// always carries every name a template may reference.
    /// </description></item>
    /// <item><description>
    /// Each size has its own template, so the layout can differ by size
    /// rather than being one card scaled down. The provider maps the
    /// host's size onto <see cref="WidgetLayoutSize"/> and publishes the
    /// matching template.
    /// </description></item>
    /// <item><description>
    /// Medium and Large use supported stretch-height containers to share
    /// available vertical slack between leading, peer-section and trailing
    /// gaps. This avoids fixed-pixel assumptions and preset-only spacing.
    /// </description></item>
    /// <item><description>
    /// A block that only makes sense when there is a device to show is
    /// guarded by a <c>$when</c> condition on a payload boolean, so a
    /// machine with no GPU does not render an empty GPU section.
    /// </description></item>
    /// <item><description>
    /// No template carries a root-level <c>actions</c> array. The host
    /// renders it as a button row after the card body, and the board does
    /// not scroll, so the row competes with the figures for the card's
    /// height and the overflow is clipped.
    /// </description></item>
    /// </list>
    /// </summary>
    public static class WidgetTemplates
    {
        public static string GetTemplateForSize(WidgetLayoutSize size)
        {
            return size switch
            {
                WidgetLayoutSize.Small => SmallTemplate,
                WidgetLayoutSize.Large => LargeTemplate,
                _ => MediumTemplate
            };
        }

        /// <summary>
        /// Builds the template for a size.
        ///
        /// <para>
        /// The templates carry no root-level <c>actions</c> array. The host
        /// renders that array as a row of buttons <i>after</i> the card
        /// body, and the widget board does not scroll: a card whose body
        /// plus its action row is taller than the card has the overflow
        /// clipped, which is what pushed the action buttons off the bottom
        /// of every size. Removing the actions gives the body the whole
        /// card, which is what the figures need.
        /// </para>
        ///
        /// <para>
        /// The device picker went with them. It was an action per device,
        /// and it cost the same row. The presented device is still named on
        /// the card, and the other devices are still listed, so the card
        /// still says what it is showing.
        /// </para>
        /// </summary>
        public static string BuildTemplate(WidgetLayoutSize size) => GetTemplateForSize(size);

        /// <summary>
        /// Gets the customization template for CPU temperature setup and GPU selection.
        /// This template is used when the host requests the widget's customization view
        /// via <see cref="IWidgetProvider2.OnCustomizationRequested"/>.
        /// </summary>
        public static string GetCustomizationTemplate() => CustomizationTemplate;

        /// <summary>
        /// Escapes a string for inclusion in a JSON string literal.
        /// </summary>
        private static string EscapeJson(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            builder.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }

        /// <summary>
        /// The small layout: a 2x2 grid of compact cells in the refreshed
        /// Medium style — CPU | GPU on the first row, Memory | Storage on
        /// the second. Each cell is a title row (bold title, whole-number
        /// percent last) and one subtle detail line. There are no bars:
        /// on the live board (installed 0.1.16.0) a bar row costs 19 px
        /// (the ExtraSmall filler text's line box), not the 11 px our
        /// earlier budget assumed, and the bar grid's second row was
        /// clipped off the card.
        ///
        /// <para>
        /// The card measures 300×146 px; content is centered in an 88 px
        /// body region and the hard clip is the card bottom edge, 99 px
        /// below the region top. A cell is 19 (title row) + 16 (detail)
        /// = 35 px; the grid is 2×35 + 8 (row spacing Small) = 78 px in
        /// the normal state. With the Enable button visible (assumed
        /// 32 px, not measured) the CPU cell is 51 px and the grid is
        /// 94 px — 6 px over the 88 px region, inside the hard clip.
        /// See the budget tests in WidgetLayoutFitTests.
        /// </para>
        ///
        /// <para>
        /// The Enable button sits in the CPU cell's detail row, not its
        /// title row: in the title row it truncated the CPU title to
        /// "C..." on the live board. When the temperature is available
        /// the detail is "clock · temp"; when it is unavailable and
        /// shown, the detail row is clock-only beside the Enable button;
        /// when temperatures are hidden and unavailable, the detail is
        /// clock-only. When no GPU is present only the GPU cell's
        /// contents hide (each item gated on gpuDevicePresent); the
        /// empty column stays so Memory/Storage keep their alignment.
        /// </para>
        /// </summary>
        public const string SmallTemplate = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.6",
          "verticalContentAlignment": "Center",
          "body": [
            {
              "type": "TextBlock",
              "text": "Telemetry is stale",
              "size": "ExtraSmall",
              "isSubtle": true,
              "spacing": "None",
              "$when": "${sampleIsStale}"
            },
            {
              "type": "ColumnSet",
              "spacing": "None",
              "columns": [
                {
                  "type": "Column",
                  "width": "stretch",
                  "items": [
                    {
                      "type": "Container",
                      "style": "Emphasis",
                      "roundedCorners": true,
                      "minHeight": "38px",
                      "verticalContentAlignment": "Center",
                      "spacing": "None",
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 90,
                              "items": [
                                {
                                  "type": "ColumnSet",
                                  "spacing": "None",
                                  "columns": [
                                    {
                                      "type": "Column",
                                      "width": "stretch",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "CPU",
                                          "weight": "Bolder",
                                          "size": "Default",
                                          "spacing": "None"
                                        }
                                      ]
                                    },
                                    {
                                      "type": "Column",
                                      "width": "auto",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "${cpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${cpuPercentAttentionMedium == false && cpuPercentWarningMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${cpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Warning",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${cpuPercentWarningMedium && cpuPercentAttentionMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${cpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Attention",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${cpuPercentAttentionMedium}"
                                        }
                                      ]
                                    }
                                  ]
                                },
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "$when": "${cpuTempAvailable}",
                                  "inlines": [
                                    {
                                      "type": "TextRun",
                                      "text": "${cpuClockMedium}",
                                      "size": "Small",
                                      "isSubtle": true
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": " · ",
                                      "size": "Small",
                                      "isSubtle": true
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${cpuTempMedium}",
                                      "size": "Small",
                                      "isSubtle": true,
                                      "$when": "${cpuTempAttentionMedium == false && cpuTempWarningMedium == false}"
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${cpuTempMedium}",
                                      "size": "Small",
                                      "color": "Warning",
                                      "$when": "${cpuTempWarningMedium && cpuTempAttentionMedium == false}"
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${cpuTempMedium}",
                                      "size": "Small",
                                      "color": "Attention",
                                      "$when": "${cpuTempAttentionMedium}"
                                    }
                                  ]
                                },
                                {
                                  "type": "ColumnSet",
                                  "spacing": "None",
                                  "$when": "${cpuTempShow && cpuTempAvailable == false}",
                                  "columns": [
                                    {
                                      "type": "Column",
                                      "width": "stretch",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "${cpuClockMedium}",
                                          "size": "Small",
                                          "isSubtle": true,
                                          "spacing": "None"
                                        }
                                      ]
                                    },
                                    {
                                      "type": "Column",
                                      "width": "auto",
                                      "spacing": "Medium",
                                      "items": [
                                        {
                                          "type": "ActionSet",
                                          "spacing": "None",
                                          "actions": [
                                            {
                                              "type": "Action.Submit",
                                              "title": "Enable",
                                              "data": {
                                                "action": "enableCpuTemperature"
                                              }
                                            }
                                          ]
                                        }
                                      ]
                                    }
                                  ]
                                },
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "$when": "${cpuTempShow == false && cpuTempAvailable == false}",
                                  "inlines": [
                                    {
                                      "type": "TextRun",
                                      "text": "${cpuClockMedium}",
                                      "size": "Small",
                                      "isSubtle": true
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                },
                {
                  "type": "Column",
                  "width": "stretch",
                  "spacing": "Large",
                  "items": [
                    {
                      "type": "Container",
                      "style": "Emphasis",
                      "roundedCorners": true,
                      "minHeight": "38px",
                      "verticalContentAlignment": "Center",
                      "spacing": "None",
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 90,
                              "items": [
                                {
                                  "type": "ColumnSet",
                                  "spacing": "None",
                                  "$when": "${gpuDevicePresent}",
                                  "columns": [
                                    {
                                      "type": "Column",
                                      "width": "stretch",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "GPU",
                                          "weight": "Bolder",
                                          "size": "Default",
                                          "spacing": "None"
                                        }
                                      ]
                                    },
                                    {
                                      "type": "Column",
                                      "width": "auto",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "${gpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${gpuPercentAttentionMedium == false && gpuPercentWarningMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${gpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Warning",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${gpuPercentWarningMedium && gpuPercentAttentionMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${gpuPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Attention",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${gpuPercentAttentionMedium}"
                                        }
                                      ]
                                    }
                                  ]
                                },
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "$when": "${gpuDevicePresent}",
                                  "inlines": [
                                    {
                                      "type": "TextRun",
                                      "text": "${gpuTempMedium}",
                                      "size": "Small",
                                      "isSubtle": true,
                                      "$when": "${gpuTempAttentionMedium == false && gpuTempWarningMedium == false}"
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${gpuTempMedium}",
                                      "size": "Small",
                                      "color": "Warning",
                                      "$when": "${gpuTempWarningMedium && gpuTempAttentionMedium == false}"
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${gpuTempMedium}",
                                      "size": "Small",
                                      "color": "Attention",
                                      "$when": "${gpuTempAttentionMedium}"
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": " · ",
                                      "size": "Small",
                                      "isSubtle": true
                                    },
                                    {
                                      "type": "TextRun",
                                      "text": "${gpuVramSmall}",
                                      "size": "Small",
                                      "isSubtle": true
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            }
                          ]
                        }
                      ],
                      "$when": "${gpuDevicePresent}"
                    }
                  ]
                }
              ]
            },
            {
              "type": "ColumnSet",
              "spacing": "Small",
              "columns": [
                {
                  "type": "Column",
                  "width": "stretch",
                  "items": [
                    {
                      "type": "Container",
                      "style": "Emphasis",
                      "roundedCorners": true,
                      "minHeight": "38px",
                      "verticalContentAlignment": "Center",
                      "spacing": "None",
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 90,
                              "items": [
                                {
                                  "type": "ColumnSet",
                                  "spacing": "None",
                                  "columns": [
                                    {
                                      "type": "Column",
                                      "width": "stretch",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "Memory",
                                          "weight": "Bolder",
                                          "size": "Default",
                                          "spacing": "None"
                                        }
                                      ]
                                    },
                                    {
                                      "type": "Column",
                                      "width": "auto",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "${ramPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${ramPercentAttentionMedium == false && ramPercentWarningMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${ramPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Warning",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${ramPercentWarningMedium && ramPercentAttentionMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${ramPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Attention",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${ramPercentAttentionMedium}"
                                        }
                                      ]
                                    }
                                  ]
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${ramDetailSmall}",
                                  "size": "Small",
                                  "isSubtle": true,
                                  "spacing": "None",
                                  "wrap": false
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                },
                {
                  "type": "Column",
                  "width": "stretch",
                  "spacing": "Large",
                  "items": [
                    {
                      "type": "Container",
                      "style": "Emphasis",
                      "roundedCorners": true,
                      "minHeight": "38px",
                      "verticalContentAlignment": "Center",
                      "spacing": "None",
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 90,
                              "items": [
                                {
                                  "type": "ColumnSet",
                                  "spacing": "None",
                                  "columns": [
                                    {
                                      "type": "Column",
                                      "width": "stretch",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "Storage",
                                          "weight": "Bolder",
                                          "size": "Default",
                                          "spacing": "None"
                                        }
                                      ]
                                    },
                                    {
                                      "type": "Column",
                                      "width": "auto",
                                      "items": [
                                        {
                                          "type": "TextBlock",
                                          "text": "${diskPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${diskPercentAttentionMedium == false && diskPercentWarningMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${diskPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Warning",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${diskPercentWarningMedium && diskPercentAttentionMedium == false}"
                                        },
                                        {
                                          "type": "TextBlock",
                                          "text": "${diskPercentMedium}",
                                          "size": "Medium",
                                          "weight": "Bolder",
                                          "color": "Attention",
                                          "horizontalAlignment": "Right",
                                          "spacing": "None",
                                          "$when": "${diskPercentAttentionMedium}"
                                        }
                                      ]
                                    }
                                  ]
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${diskDetailSmall}",
                                  "size": "Small",
                                  "isSubtle": true,
                                  "spacing": "None",
                                  "wrap": false
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": 5,
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": " ",
                                  "size": "ExtraSmall",
                                  "spacing": "None"
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;


        /// <summary>
        /// The medium layout: four usage rows in Windows 11 widget style —
        /// CPU, GPU, Memory, Storage. Each row has the title in Body Strong
        /// style on the left, the main percentage right-aligned in a medium
        /// style, a thin usage bar below, and one caption-size subtle
        /// detail line below the bar. Sizes and spacings are kept tight
        /// (medium percents, no spacing above bars or detail lines) so all
        /// four rows fit the Medium board height; see the height-budget
        /// test in WidgetLayoutFitTests.
        ///
        /// <para>
        /// The bar is built from two weighted columns (filled and empty)
        /// because the Adaptive Cards ProgressBar element is not part of
        /// the 1.6 schema the Widgets Board renders. The filled column
        /// uses the accent container style and the empty column the
        /// emphasis style, so the bar follows the theme in light and dark
        /// mode with no hardcoded colors. The weights come from the
        /// payload and are clamped so neither column is ever zero-weight.
        /// </para>
        ///
        /// <para>
        /// Percentages and temperatures are whole numbers; capacities and
        /// clock rates carry one decimal. A missing value is shown as an
        /// em dash and the row is kept. Warning color is used at or above
        /// 90% usage and attention at or above 95%; temperatures use
        /// warning at or above 80°C and attention at or above 90°C. The
        /// threshold colors are applied with $when-guarded TextBlocks,
        /// because a TextBlock color is a static template property.
        /// </para>
        /// </summary>
        public const string MediumTemplate = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.6",
          "verticalContentAlignment": "Center",
          "body": [
            {
              "type": "TextBlock",
              "text": "Telemetry is stale",
              "size": "ExtraSmall",
              "isSubtle": true,
              "spacing": "None",
              "$when": "${sampleIsStale}"
            },
            {
              "type": "Container",
              "id": "layoutGapLeading",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "56px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "CPU",
                                  "weight": "Bolder",
                                  "size": "Default",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "spacing": "Medium",
                              "items": [
                                {
                                  "type": "ActionSet",
                                  "spacing": "None",
                                  "$when": "${cpuTempShow && cpuTempAvailable == false}",
                                  "actions": [
                                    {
                                      "type": "Action.Submit",
                                      "title": "Enable",
                                      "data": {
                                        "action": "enableCpuTemperature"
                                      }
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "${cpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${cpuPercentAttentionMedium == false && cpuPercentWarningMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${cpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Warning",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${cpuPercentWarningMedium && cpuPercentAttentionMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${cpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Attention",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${cpuPercentAttentionMedium}"
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${cpuBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${cpuBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "RichTextBlock",
                          "spacing": "None",
                          "inlines": [
                            {
                              "type": "TextRun",
                              "text": "${cpuModelMedium}",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": " · ",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": "${cpuClockMedium}",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": " · ",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": "${cpuTempMedium}",
                              "size": "Small",
                              "isSubtle": true,
                              "$when": "${cpuTempAttentionMedium == false && cpuTempWarningMedium == false}"
                            },
                            {
                              "type": "TextRun",
                              "text": "${cpuTempMedium}",
                              "size": "Small",
                              "color": "Warning",
                              "$when": "${cpuTempWarningMedium && cpuTempAttentionMedium == false}"
                            },
                            {
                              "type": "TextRun",
                              "text": "${cpuTempMedium}",
                              "size": "Small",
                              "color": "Attention",
                              "$when": "${cpuTempAttentionMedium}"
                            }
                          ]
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeGpu",
              "height": "stretch",
              "spacing": "None",
              "items": [],
              "$when": "${gpuSectionPresent}"
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "56px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "GPU",
                                  "weight": "Bolder",
                                  "size": "Default",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "${gpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${gpuPercentAttentionMedium == false && gpuPercentWarningMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${gpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Warning",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${gpuPercentWarningMedium && gpuPercentAttentionMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${gpuPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Attention",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${gpuPercentAttentionMedium}"
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${gpuBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${gpuBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "RichTextBlock",
                          "spacing": "None",
                          "inlines": [
                            {
                              "type": "TextRun",
                              "text": "${gpuModelMedium}",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": " · ",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": "${gpuTempMedium}",
                              "size": "Small",
                              "isSubtle": true,
                              "$when": "${gpuTempAttentionMedium == false && gpuTempWarningMedium == false}"
                            },
                            {
                              "type": "TextRun",
                              "text": "${gpuTempMedium}",
                              "size": "Small",
                              "color": "Warning",
                              "$when": "${gpuTempWarningMedium && gpuTempAttentionMedium == false}"
                            },
                            {
                              "type": "TextRun",
                              "text": "${gpuTempMedium}",
                              "size": "Small",
                              "color": "Attention",
                              "$when": "${gpuTempAttentionMedium}"
                            },
                            {
                              "type": "TextRun",
                              "text": " · ",
                              "size": "Small",
                              "isSubtle": true
                            },
                            {
                              "type": "TextRun",
                              "text": "${gpuVramMedium}",
                              "size": "Small",
                              "isSubtle": true
                            }
                          ]
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    }
                  ]
                }
              ],
              "$when": "${gpuSectionPresent}"
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeMemory",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "56px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "Memory",
                                  "weight": "Bolder",
                                  "size": "Default",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "${ramPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${ramPercentAttentionMedium == false && ramPercentWarningMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${ramPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Warning",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${ramPercentWarningMedium && ramPercentAttentionMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${ramPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Attention",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${ramPercentAttentionMedium}"
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${ramBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${ramBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "TextBlock",
                          "text": "${ramDetailMedium}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeStorage",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "56px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "Storage",
                                  "weight": "Bolder",
                                  "size": "Default",
                                  "spacing": "None"
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                {
                                  "type": "TextBlock",
                                  "text": "${diskPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${diskPercentAttentionMedium == false && diskPercentWarningMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${diskPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Warning",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${diskPercentWarningMedium && diskPercentAttentionMedium == false}"
                                },
                                {
                                  "type": "TextBlock",
                                  "text": "${diskPercentMedium}",
                                  "size": "Medium",
                                  "weight": "Bolder",
                                  "color": "Attention",
                                  "horizontalAlignment": "Right",
                                  "spacing": "None",
                                  "$when": "${diskPercentAttentionMedium}"
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${diskBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${diskBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    {
                                      "type": "TextBlock",
                                      "text": " ",
                                      "size": "ExtraSmall",
                                      "spacing": "None"
                                    }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "TextBlock",
                          "text": "${diskDetailMedium}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        {
                          "type": "TextBlock",
                          "text": " ",
                          "size": "ExtraSmall",
                          "spacing": "None"
                        }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapTrailing",
              "height": "stretch",
              "spacing": "None",
              "items": []
            }
          ]
        }
        """;

        /// <summary>
        /// The large layout: hero CPU and GPU blocks, full-width
        /// Memory and Storage blocks, and a titled Network block, in the
        /// refreshed Medium style.
        ///
        /// <para>
        /// Each hero block is a title row ("CPU — &lt;compact name&gt;",
        /// Enable before the percent on the CPU block), a full-width
        /// usage bar, and a labeled stats line. The GPU block keeps the
        /// selection notice and the gpuDevicePresent / gpuSectionPresent
        /// gating, and lists up to three additional devices. The VRAM
        /// stats label binds the payload-resolved gpuVramLabel rather
        /// than a static "VRAM" heading, so the card never claims a
        /// memory pool the payload did not resolve.
        /// </para>
        ///
        /// <para>
        /// The card measures 300×462 px on the live board (installed
        /// 0.1.16.0, via widget-card-measure.ps1). Assuming the same
        /// 46 px header inset measured on Medium, the body region is
        /// 416 px. The worst case (stale line + Enable + three extra
        /// GPUs + minimum gaps) estimates about 383 px; see the budget
        /// test in WidgetLayoutFitTests. Memory and Storage are stacked
        /// full-width blocks (title, bar, detail) rather than a
        /// side-by-side pair, mirroring the hero blocks. The Network
        /// block is title (19) + label/value columns (16 + 19) = 54 px,
        /// replacing the former one-line footer (16 px).
        /// </para>
        /// </summary>
        public const string LargeTemplate = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.6",
          "verticalContentAlignment": "Center",
          "body": [
            { "type": "TextBlock", "text": "Telemetry is stale", "size": "ExtraSmall", "isSubtle": true, "spacing": "None", "$when": "${sampleIsStale}" },
            {
              "type": "Container",
              "id": "layoutGapLeading",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "66px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "CPU — ${cpuNameCompact}", "weight": "Bolder", "size": "Default", "spacing": "None", "wrap": true }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "spacing": "Medium",
                              "items": [
                                {
                                  "type": "ActionSet",
                                  "spacing": "None",
                                  "$when": "${cpuTempShow && cpuTempAvailable == false}",
                                  "actions": [{ "type": "Action.Submit", "title": "Enable", "data": { "action": "enableCpuTemperature" } }]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                { "type": "TextBlock", "text": "${cpuPercentMedium}", "size": "Medium", "weight": "Bolder", "horizontalAlignment": "Right", "spacing": "None", "$when": "${cpuPercentAttentionMedium == false && cpuPercentWarningMedium == false}" },
                                { "type": "TextBlock", "text": "${cpuPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Warning", "horizontalAlignment": "Right", "spacing": "None", "$when": "${cpuPercentWarningMedium && cpuPercentAttentionMedium == false}" },
                                { "type": "TextBlock", "text": "${cpuPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Attention", "horizontalAlignment": "Right", "spacing": "None", "$when": "${cpuPercentAttentionMedium}" }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${cpuBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${cpuBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "inlines": [
                                    { "type": "TextRun", "text": "Clock ", "size": "Small", "isSubtle": true },
                                    { "type": "TextRun", "text": "${cpuClockMedium}", "size": "Small", "isSubtle": true }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "spacing": "Medium",
                              "items": [
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "inlines": [
                                    { "type": "TextRun", "text": "Temp ", "size": "Small", "isSubtle": true },
                                    { "type": "TextRun", "text": "${cpuTempMedium}", "size": "Small", "isSubtle": true, "$when": "${cpuTempAttentionMedium == false && cpuTempWarningMedium == false}" },
                                    { "type": "TextRun", "text": "${cpuTempMedium}", "size": "Small", "color": "Warning", "$when": "${cpuTempWarningMedium && cpuTempAttentionMedium == false}" },
                                    { "type": "TextRun", "text": "${cpuTempMedium}", "size": "Small", "color": "Attention", "$when": "${cpuTempAttentionMedium}" }
                                  ]
                                }
                              ]
                            }
                          ]
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeGpu",
              "height": "stretch",
              "spacing": "None",
              "items": [],
              "$when": "${gpuSectionPresent}"
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "66px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "$when": "${gpuSectionPresent}",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "GPU — ${gpuNameCompact}", "weight": "Bolder", "size": "Default", "spacing": "None", "wrap": true, "$when": "${gpuDevicePresent}" }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                { "type": "TextBlock", "text": "${gpuPercentMedium}", "size": "Medium", "weight": "Bolder", "horizontalAlignment": "Right", "spacing": "None", "$when": "${gpuPercentAttentionMedium == false && gpuPercentWarningMedium == false}" },
                                { "type": "TextBlock", "text": "${gpuPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Warning", "horizontalAlignment": "Right", "spacing": "None", "$when": "${gpuPercentWarningMedium && gpuPercentAttentionMedium == false}" },
                                { "type": "TextBlock", "text": "${gpuPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Attention", "horizontalAlignment": "Right", "spacing": "None", "$when": "${gpuPercentAttentionMedium}" }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "TextBlock",
                          "text": "${gpuSelectionNotice}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true,
                          "$when": "${gpuSelectionMissing}"
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "$when": "${gpuDevicePresent}",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${gpuBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${gpuBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "$when": "${gpuDevicePresent}",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "inlines": [
                                    { "type": "TextRun", "text": "Temp ", "size": "Small", "isSubtle": true },
                                    { "type": "TextRun", "text": "${gpuTempMedium}", "size": "Small", "isSubtle": true, "$when": "${gpuTempAttentionMedium == false && gpuTempWarningMedium == false}" },
                                    { "type": "TextRun", "text": "${gpuTempMedium}", "size": "Small", "color": "Warning", "$when": "${gpuTempWarningMedium && gpuTempAttentionMedium == false}" },
                                    { "type": "TextRun", "text": "${gpuTempMedium}", "size": "Small", "color": "Attention", "$when": "${gpuTempAttentionMedium}" }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "spacing": "Medium",
                              "items": [
                                {
                                  "type": "RichTextBlock",
                                  "spacing": "None",
                                  "inlines": [
                                    { "type": "TextRun", "text": "${gpuVramLabel} ", "size": "Small", "isSubtle": true },
                                    { "type": "TextRun", "text": "${gpuVramMedium}", "size": "Small", "isSubtle": true }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "TextBlock",
                          "text": "Other GPU — ${gpuExtra1}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true,
                          "$when": "${gpuExtra1Available}"
                        },
                        {
                          "type": "TextBlock",
                          "text": "Other GPU — ${gpuExtra2}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true,
                          "$when": "${gpuExtra2Available}"
                        },
                        {
                          "type": "TextBlock",
                          "text": "Other GPU — ${gpuExtra3}",
                          "size": "Small",
                          "isSubtle": true,
                          "spacing": "None",
                          "wrap": true,
                          "$when": "${gpuExtra3Available}"
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeMemory",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "66px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "Memory", "weight": "Bolder", "size": "Default", "spacing": "None" }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                { "type": "TextBlock", "text": "${ramPercentMedium}", "size": "Medium", "weight": "Bolder", "horizontalAlignment": "Right", "spacing": "None", "$when": "${ramPercentAttentionMedium == false && ramPercentWarningMedium == false}" },
                                { "type": "TextBlock", "text": "${ramPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Warning", "horizontalAlignment": "Right", "spacing": "None", "$when": "${ramPercentWarningMedium && ramPercentAttentionMedium == false}" },
                                { "type": "TextBlock", "text": "${ramPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Attention", "horizontalAlignment": "Right", "spacing": "None", "$when": "${ramPercentAttentionMedium}" }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${ramBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${ramBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        { "type": "TextBlock", "text": "${ramDetailMedium}", "size": "Small", "isSubtle": true, "spacing": "None", "wrap": true }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeStorage",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "66px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "Storage", "weight": "Bolder", "size": "Default", "spacing": "None" }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "auto",
                              "items": [
                                { "type": "TextBlock", "text": "${diskPercentMedium}", "size": "Medium", "weight": "Bolder", "horizontalAlignment": "Right", "spacing": "None", "$when": "${diskPercentAttentionMedium == false && diskPercentWarningMedium == false}" },
                                { "type": "TextBlock", "text": "${diskPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Warning", "horizontalAlignment": "Right", "spacing": "None", "$when": "${diskPercentWarningMedium && diskPercentAttentionMedium == false}" },
                                { "type": "TextBlock", "text": "${diskPercentMedium}", "size": "Medium", "weight": "Bolder", "color": "Attention", "horizontalAlignment": "Right", "spacing": "None", "$when": "${diskPercentAttentionMedium}" }
                              ]
                            }
                          ]
                        },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "${diskBarFilledMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Accent",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "${diskBarEmptyMedium}",
                              "items": [
                                {
                                  "type": "Container",
                                  "style": "Emphasis",
                                  "items": [
                                    { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                                  ]
                                }
                              ]
                            }
                          ]
                        },
                        { "type": "TextBlock", "text": "${diskDetailMedium}", "size": "Small", "isSubtle": true, "spacing": "None", "wrap": true }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapBeforeNetwork",
              "height": "stretch",
              "spacing": "None",
              "items": []
            },
            {
              "type": "Container",
              "style": "Emphasis",
              "roundedCorners": true,
              "minHeight": "66px",
              "verticalContentAlignment": "Center",
              "spacing": "None",
              "items": [
                {
                  "type": "ColumnSet",
                  "spacing": "None",
                  "columns": [
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 92,
                      "items": [
                        { "type": "TextBlock", "text": "Network", "weight": "Bolder", "size": "Default", "spacing": "None" },
                        {
                          "type": "ColumnSet",
                          "spacing": "None",
                          "columns": [
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "Download", "size": "Small", "isSubtle": true, "spacing": "None" },
                                { "type": "TextBlock", "text": "${netDown}", "weight": "Bolder", "size": "Default", "spacing": "None" }
                              ]
                            },
                            {
                              "type": "Column",
                              "width": "stretch",
                              "items": [
                                { "type": "TextBlock", "text": "Upload", "size": "Small", "isSubtle": true, "spacing": "None" },
                                { "type": "TextBlock", "text": "${netUp}", "weight": "Bolder", "size": "Default", "spacing": "None" }
                              ]
                            }
                          ]
                        }
                      ]
                    },
                    {
                      "type": "Column",
                      "width": 4,
                      "items": [
                        { "type": "TextBlock", "text": " ", "size": "ExtraSmall", "spacing": "None" }
                      ]
                    }
                  ]
                }
              ]
            },
            {
              "type": "Container",
              "id": "layoutGapTrailing",
              "height": "stretch",
              "spacing": "None",
              "items": []
            }
          ]
        }
        """;


        /// <summary>
        /// The customization template for CPU temperature setup and GPU selection.
        /// This template is used when the host requests the widget's customization view
        /// via <see cref="IWidgetProvider2.OnCustomizationRequested"/>.
        /// </summary>
        public const string CustomizationTemplate = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.6",
          "body": [
            {
              "type": "TextBlock",
              "text": "CPU Temperature",
              "size": "Small",
              "isSubtle": true,
              "spacing": "Medium",
              "wrap": true
            },
            {
              "type": "ActionSet",
              "spacing": "Small",
              "$when": "${cpuTempShow}",
              "actions": [
                {
                  "type": "Action.Submit",
                  "title": "Hide CPU temperature",
                  "data": { "action": "toggleCpuTemp" }
                }
              ]
            },
            {
              "type": "ActionSet",
              "spacing": "Small",
              "$when": "${cpuTempShow == false}",
              "actions": [
                {
                  "type": "Action.Submit",
                  "title": "Show CPU temperature",
                  "data": { "action": "toggleCpuTemp" }
                }
              ]
            }
          ]
        }
        """;
    }
}
