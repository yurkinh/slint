// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using MicrochartsGallery;

internal static class Program
{
    // Windows needs a single-threaded apartment for the window.
    [STAThread]
    private static void Main()
    {
        using var gallery = Gallery.Create();
        using var charts = ChartGallery.Connect(gallery);
        gallery.Run();
    }
}
