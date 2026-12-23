// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using SkiaSharp;
using Image = global::Slint.Image;

namespace Microcharts.Slint.Tests;

[TestClass]
public sealed class ChartRendererTests
{
    private static readonly SKColor s_red = new(0xFF, 0, 0);

    private static BarChart Bars(params float[] values) => new()
    {
        IsAnimated = false,
        BackgroundColor = SKColors.White,
        Entries = [.. values.Select(value => new ChartEntry(value) { Color = s_red })],
    };

    private static int RedPixels(Image image)
    {
        var pixels = image.ToRgba8();
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            count += pixels[i] == 0xFF && pixels[i + 1] == 0 && pixels[i + 2] == 0 ? 1 : 0;
        }
        return count;
    }

    [TestMethod]
    public void DrawsAtTheSizeOfTheViewInPhysicalPixels() => SlintThread.Run(() =>
    {
        using var window = TestWindow.Create();
        using var renderer = new ChartRenderer(window.Window, image => window.Chart = image) { Chart = Bars(10, 20) };
        window.OnChartResized(renderer.Resize);
        window.Show();
        SlintThread.Pump();

        var scale = window.Window.ScaleFactor;
        Assert.AreEqual((int)Math.Round(200 * scale), window.Chart.Width);
        Assert.AreEqual((int)Math.Round(150 * scale), window.Chart.Height);
        Assert.IsGreaterThan(100, RedPixels(window.Chart));

        window.ChartWidth = 300;
        SlintThread.Pump();
        Assert.AreEqual((int)Math.Round(300 * scale), window.Chart.Width);
        window.Hide();
    });

    // The first image must not change the share of the layout that the view gets.
    [TestMethod]
    public void SharesALayoutWithOtherElements() => SlintThread.Run(() =>
    {
        using var window = LayoutWindow.Create();
        using var renderer = new ChartRenderer(window.Window, image => window.Chart = image) { Chart = Bars(10) };
        window.OnChartResized(renderer.Resize);
        window.Show();
        SlintThread.Pump();
        SlintThread.Pump();

        var scale = window.Window.ScaleFactor;
        Assert.AreEqual((int)Math.Round(200 * scale), window.Chart.Width);
        Assert.AreEqual((int)Math.Round(150 * scale), window.Chart.Height);
        window.Hide();
    });

    // Setting the size in the callback of a repeated ChartView must not replace the row while Slint still creates it.
    [TestMethod]
    public void ResizeDrawsLaterAndOnce() => SlintThread.Run(() =>
    {
        using var window = TestWindow.Create();
        var frames = 0;
        using var renderer = new ChartRenderer(window.Window, _ => frames++) { Chart = Bars(10) };
        renderer.Resize(100, 50);
        renderer.Resize(100, 80);
        Assert.AreEqual(0, frames);
        SlintThread.Pump();
        Assert.AreEqual(1, frames);
    });

    [TestMethod]
    public void DrawsAgainWhenTheChartChanges() => SlintThread.Run(() =>
    {
        using var window = TestWindow.Create();
        Image? last = null;
        var chart = Bars(10);
        using var renderer = new ChartRenderer(window.Window, image => last = image) { Chart = chart };
        renderer.Resize(100, 100);
        SlintThread.Pump();
        Assert.IsGreaterThan(0, RedPixels(last!));

        chart.Entries = [new ChartEntry(10) { Color = SKColors.Blue }];
        SlintThread.Pump();
        Assert.AreEqual(0, RedPixels(last!));

        renderer.Chart = null;
        Assert.IsTrue(last!.ToRgba8().All(value => value == 0), "an empty view isn't transparent");
    });

    [TestMethod]
    public void AnimatesOnTheSlintThread() => SlintThread.Run(() =>
    {
        SlintTimer.Install();
        using var window = TestWindow.Create();
        var thread = Environment.CurrentManagedThreadId;
        var frames = 0;
        var chart = Bars(10);
        chart.IsAnimated = true;
        chart.AnimationDuration = TimeSpan.FromMilliseconds(200);
        using var renderer = new ChartRenderer(window.Window, _ =>
        {
            Assert.AreEqual(thread, Environment.CurrentManagedThreadId);
            frames++;
        })
        { Chart = chart };
        renderer.Resize(100, 100);
        SlintThread.Pump();
        frames = 0;

        _ = chart.AnimateAsync(entrance: true);
        SlintThread.Pump(600);
        Assert.IsGreaterThan(2, frames);
        Assert.AreEqual(1f, chart.AnimationProgress);

        frames = 0;
        SlintThread.Pump(100);
        Assert.AreEqual(0, frames, "the timer runs on after the animation");
    });

    [TestMethod]
    public void DisposeStopsDrawing() => SlintThread.Run(() =>
    {
        using var window = TestWindow.Create();
        var frames = 0;
        var chart = Bars(10);
        var renderer = new ChartRenderer(window.Window, _ => frames++) { Chart = chart };
        renderer.Resize(100, 100);
        renderer.Dispose();
        SlintThread.Pump();
        chart.Entries = [new ChartEntry(5)];
        SlintThread.Pump();
        Assert.AreEqual(0, frames);
    });
}
