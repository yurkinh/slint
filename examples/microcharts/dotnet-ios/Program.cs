// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using MicrochartsGallery;

internal static class Program
{
    private static void Main()
    {
        using var gallery = Gallery.Create();
        using var charts = ChartGallery.Connect(gallery);
        // Slint starts UIKit, and Run doesn't return.
        gallery.Run();
    }
}
