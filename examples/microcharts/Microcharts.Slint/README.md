# Microcharts for Slint

Show charts of [Microcharts](https://github.com/microcharts-dotnet/Microcharts) in a [Slint](https://slint.dev) UI for .NET:
bar, line, point, donut, pie, radar, radial gauge, and half radial gauge charts, with their animations.
It runs on Windows, macOS, Linux, Android, and iOS.

## Get Started

Add the package, which brings Slint's package of the same version:

```sh
dotnet add package Slint.Microcharts
```

Put a `ChartView` in a `.slint` file, with a property for its image and a callback for its size:

```slint
import { ChartView } from "@microcharts";

export component MainWindow inherits Window {
    in property <image> sales-chart;
    callback sales-chart-resized(length, length);

    preferred-width: 600px;
    preferred-height: 400px;

    ChartView {
        source: root.sales-chart;
        resized(width, height) => {
            root.sales-chart-resized(width, height);
        }
    }
}
```

Draw a chart into it with a `ChartRenderer`:

```csharp
using Microcharts;
using Microcharts.Slint;
using SkiaSharp;

SlintTimer.Install(); // Before you create charts, so that they animate on the Slint thread.
using var window = MainWindow.Create();
using var renderer = new ChartRenderer(window.Window, image => window.SalesChart = image)
{
    Chart = new BarChart
    {
        Entries =
        [
            new ChartEntry(212) { Label = "Mon", ValueLabel = "212", Color = SKColor.Parse("#266489") },
            new ChartEntry(248) { Label = "Tue", ValueLabel = "248", Color = SKColor.Parse("#68B9C0") },
        ],
    },
};
window.OnSalesChartResized(renderer.Resize);
window.Run();
```

The renderer draws again when the chart or the size of the view changes.
The chart's sizes, such as `LabelTextSize`, are in logical pixels, like Slint's lengths.
To pick the font of the labels, set the chart's `Typeface`; otherwise, SkiaSharp picks one of the system's fonts.

For several charts, use a model of images and a `for` loop,
as [the gallery](https://github.com/yurkinh/slint/tree/dotnet/main/examples/microcharts/dotnet) does.

## License

MIT, like Microcharts, whose package `Microcharts.Core` draws the charts.
This package isn't published by the Microcharts project.
