// Copyright © SixtyFPS GmbH <info@slint.dev>
// SPDX-License-Identifier: MIT

using Slint.Android;

namespace MicrochartsGallery;

[Activity(Label = "Microcharts on Slint", MainLauncher = true, Exported = true, ConfigurationChanges = SlintActivity.ConfigurationChanges,
    LaunchMode = SlintActivity.LaunchMode)]
[MetaData(SlintActivity.LibraryNameKey, Value = SlintActivity.LibraryName)]
public class MainActivity : SlintActivity
{
    protected override void SlintMain()
    {
        using var gallery = Gallery.Create();
        using var charts = ChartGallery.Connect(gallery);
        gallery.Run();
    }
}
