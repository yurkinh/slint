// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using Slint;
using SkiaSharp;

namespace Microcharts.Slint;

/// <summary>
/// Draws a chart into images for a Slint <c>Image</c> element, such as a <c>ChartView</c>, at the element's size in physical pixels.
/// </summary>
/// <remarks>
/// Pass the element's size to <see cref="Resize"/> whenever it changes,
/// and show each image that the renderer hands to <c>show</c> in the element.
/// The chart's sizes, such as <see cref="Chart.LabelTextSize"/>, are in logical pixels, like Slint's lengths.
/// Use it on the Slint thread, after <see cref="SlintTimer.Install"/>.
/// </remarks>
public sealed class ChartRenderer : IDisposable
{
    private readonly Window _window;
    private readonly Action<Image> _show;
    private InvalidatedWeakEventHandler<ChartRenderer>? _handler;
    private float _width;
    private float _height;
    private SKBitmap? _bitmap;
    private bool _renderScheduled;
    private bool _disposed;

    /// <summary>Creates a renderer for an element in <paramref name="window"/>.</summary>
    /// <param name="window">The window of the element, for its scale factor.</param>
    /// <param name="show">Shows an image in the element, such as by setting the property that its source binds to.</param>
    public ChartRenderer(Window window, Action<Image> show)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(show);
        _window = window;
        _show = show;
    }

    /// <summary>The chart to draw, or <c>null</c> for an empty image.</summary>
    public Chart? Chart
    {
        get;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _handler?.Dispose();
            field = value;
            _handler = value?.ObserveInvalidate(this, renderer => renderer.Render());
            Render();
        }
    }

    /// <summary>Draws the chart at the element's new size, in logical pixels.</summary>
    /// <remarks>
    /// It draws once the callback that reports the size returns, since the element may still be in creation, such as in a repeater.
    /// A change of both the width and the height draws once.
    /// </remarks>
    public void Resize(float width, float height)
    {
        _width = width;
        _height = height;
        if (!_renderScheduled)
        {
            _renderScheduled = true;
            global::Slint.Timer.SingleShot(TimeSpan.Zero, () =>
            {
                _renderScheduled = false;
                Render();
            });
        }
    }

    /// <summary>Draws the chart again, such as after the window's scale factor changed.</summary>
    public void Render()
    {
        var scale = _window.ScaleFactor;
        var pixelWidth = (int)Math.Round(_width * scale);
        var pixelHeight = (int)Math.Round(_height * scale);
        if (_disposed || pixelWidth <= 0 || pixelHeight <= 0)
        {
            return;
        }

        if (_bitmap == null || _bitmap.Width != pixelWidth || _bitmap.Height != pixelHeight)
        {
            _bitmap?.Dispose();
            _bitmap = new SKBitmap(new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        }

        using (var canvas = new SKCanvas(_bitmap))
        {
            if (Chart is { } chart)
            {
                canvas.Scale(scale);
                chart.Draw(canvas, (int)Math.Round(pixelWidth / scale), (int)Math.Round(pixelHeight / scale));
            }
            else
            {
                canvas.Clear(SKColors.Transparent);
            }
        }

        _show(Image.FromPremultipliedRgba8(pixelWidth, pixelHeight, _bitmap.GetPixelSpan()));
    }

    /// <summary>Stops following the chart's changes.</summary>
    public void Dispose()
    {
        _disposed = true;
        _handler?.Dispose();
        _handler = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
