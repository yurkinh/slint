// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using Microcharts;
using Microcharts.Slint;
using SkiaSharp;
using Slint;

namespace MicrochartsGallery;

/// <summary>The chart types of Microcharts, each in a <c>ChartView</c> of the gallery.</summary>
internal static class ChartGallery
{
    private static readonly (string Label, float Value, string Color)[] s_visitors =
    [
        ("Mon", 212, "#266489"),
        ("Tue", 248, "#68B9C0"),
        ("Wed", 128, "#90D585"),
        ("Thu", 514, "#F3C151"),
        ("Fri", 380, "#F37F64"),
    ];

    /// <summary>Shows the charts in <paramref name="gallery"/>. Dispose of the result once the gallery is closed.</summary>
    public static IDisposable Connect(Gallery gallery)
    {
        SlintTimer.Install();
        Chart[] charts =
        [
            new BarChart { Entries = Entries() },
            new LineChart { Entries = Entries() },
            new PointChart { Entries = Entries() },
            new DonutChart { Entries = Entries() },
            new PieChart { Entries = Entries() },
            new RadarChart { Entries = Entries() },
            new RadialGaugeChart { Entries = Entries() },
            new HalfRadialGaugeChart { Entries = Entries() },
        ];
        foreach (var chart in charts)
        {
            chart.LabelTextSize = 14;
            if (chart is AxisBasedChart axis)
            {
                axis.LabelOrientation = Microcharts.Orientation.Horizontal;
                axis.ValueLabelOrientation = Microcharts.Orientation.Horizontal;
            }
        }

        var items = new ListModel<ChartItem>(charts.Select(chart => new ChartItem { Title = chart.GetType().Name }));
        gallery.Charts = items;
        var renderers = charts.Select((chart, index) =>
            new ChartRenderer(gallery.Window, image => items[index] = items[index] with { Chart = image }) { Chart = chart }).ToArray();
        gallery.OnChartResized((index, width, height) => renderers[index].Resize(width, height));
        gallery.OnReplay(() =>
        {
            foreach (var chart in charts)
            {
                _ = chart.AnimateAsync(entrance: true);
            }
        });
        return new Renderers(renderers);
    }

    private static ChartEntry[] Entries() =>
        [.. s_visitors.Select(day => new ChartEntry(day.Value)
        {
            Label = day.Label,
            ValueLabel = $"{day.Value}",
            Color = SKColor.Parse(day.Color),
        })];

    private sealed class Renderers(ChartRenderer[] renderers) : IDisposable
    {
        public void Dispose()
        {
            foreach (var renderer in renderers)
            {
                renderer.Dispose();
            }
        }
    }
}
