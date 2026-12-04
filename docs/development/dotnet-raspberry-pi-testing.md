<!-- cSpell: ignore yurkinh vcgencmd kmsprint eglinfo dtoverlay labwc getty debootstrap -->
# Testing the .NET Bindings on a Raspberry Pi 3

A checklist for an agent, or a person, who tests the .NET bindings on real embedded Linux hardware,
after the `linuxkms` work in a virtual machine and in CI that item 17 of [the plan](dotnet-bindings.md) describes.
It's the step that item 17 names as next: real hardware, a real display, and a touchscreen.
Work on the branch `dotnet/main` of the fork `yurkinh/slint`, and record the results in the plan.

## What the Pi 3 Is

- A quad-core Cortex-A53, at 1.2 GHz on the 3 B and 1.4 GHz on the 3 B+, with 1 GB of RAM.
- A VideoCore IV GPU, driven by Mesa's `vc4` driver, which offers OpenGL ES 2.0 and no ES 3.
  The VM and the CI runners had virgl and `vkms`, so this is the first test on a GLES 2.0 GPU.
- Storage on a microSD card, which makes the first start of an app slow.
- The packages ship the native library for `linux-arm64` only, so the Pi needs the 64-bit Raspberry Pi OS.
  The 32-bit OS, `linux-arm`, isn't supported.

## Prerequisites

- Raspberry Pi OS Lite (64-bit), written with Raspberry Pi Imager, with SSH enabled and a user other than root.
  Lite has no desktop, so `linuxkms` gets the display without stopping one.
  For check 7, a second card with the desktop version, or the desktop installed later.
- A power supply of 5.1 V and 2.5 A.
  A weaker one makes the Pi throttle, which skews every measurement; check 0 shows it.
- A display: HDMI, or the official 7" touchscreen on the DSI connector.
  A USB keyboard and mouse for the input checks.
- On the Mac: the .NET 10 SDK, and the repository on `dotnet/main`.
- For the fork's own native library, and for Native AOT, an arm64 Linux VM with the Pi's Debian release, see [Builds](#builds).

On the Pi, add the user to the groups that own the display and the input devices, and log in again:

```sh
sudo usermod -aG video,input,render "$USER"
sudo apt install kms++-utils mesa-utils-bin libinput10 libudev1 libgbm1 libegl1 fontconfig
```

## Builds

Don't build Rust on the Pi: 1 GB of RAM can't compile `slint-dotnet`.
The app itself builds on the Mac, since `slint-compiler` runs there and the generated C# doesn't depend on the target.

- **With the packages from nuget.org:** publish on the Mac, and copy the output to the Pi.
  The package's `linux-arm64` library comes from Ubuntu 22.04, so it needs glibc 2.35 or later, which every current Raspberry Pi OS has.

  ```sh
  dotnet publish -c Release -r linux-arm64 --self-contained -o out/todo examples/todo/dotnet
  rsync -a out/todo/ pi@raspberrypi.local:todo/
  ```

- **With the fork's code, before it's published:** build the native library in the arm64 VM,
  and point the app at it with `SLINT_DOTNET_NATIVE_LIBRARY`:

  ```sh
  cargo build --release -p slint-dotnet --features testing
  # On the Pi:
  SLINT_DOTNET_NATIVE_LIBRARY=$HOME/libslint_dotnet.so ./todo/Todo
  ```

  The VM's glibc must not be newer than the Pi's, or the library fails to load with `GLIBC_2.xx not found`.
  A VM of the Pi's Debian release avoids that, such as Lima's: `limactl create --name=slint-arm64 template://debian-13`.

- **Native AOT:** it doesn't compile across operating systems, so publish it in the VM, see check 6.

## Checks

Run them in this order, each from the Pi's console or over SSH with the display attached.
Stop an app with Ctrl+C on the Pi's keyboard, or with `kill` over SSH.

0. **The device.** Record the model, the OS, and the display, and that nothing throttles:

   ```sh
   cat /proc/device-tree/model; uname -m; ldd --version | head -1
   ls -l /dev/dri /dev/input
   kmsprint                    # the connectors, which are connected, and their modes
   eglinfo -B -p gbm           # the GLES version of vc4
   vcgencmd get_throttled      # 0x0, or the Pi throttles or lacks power
   vcgencmd measure_temp
   ```

1. **The software renderer.** The todo example from [Builds](#builds), with frames counted on the console:

   ```sh
   SLINT_BACKEND=linuxkms-software SLINT_DEBUG_PERFORMANCE=refresh_lazy,console ./todo/Todo
   ```

   The window fills the display, the keyboard types into the field, Enter adds a todo, and the mouse checks one.
   Without a mouse plugged in, Slint draws no cursor; plug one in before starting.

2. **The OpenGL renderers.** The same app with `linuxkms-femtovg` and `linuxkms-skia-opengl`,
   then with `linuxkms`, which picks one itself.
   The VM had GLES 3, so this is new: record which renderers start, which fail and their error,
   and what `linuxkms` picks.
   On a failure, check that the software renderer still works, so the device stays usable.
   `examples/opengl_underlay/dotnet` and `examples/opengl_texture/dotnet` draw with GL from C#;
   record whether their shaders compile on GLES 2.0.

3. **Displays and input.**
   - With HDMI and DSI both attached, `SLINT_DRM_OUTPUT=list` prints the outputs; run once on each.
   - `SLINT_DRM_MODE=list` prints the modes; pick a smaller one, such as 1280x720 on a 4K display, which the Pi can fill faster.
   - On the touchscreen: taps, drags, and scrolling in the gallery's list;
     two fingers zoom and rotate the map of `examples/mapsui/dotnet`.
   - `SLINT_KMS_ROTATION=90`, `180`, and `270` turn the UI, and touches must land where the finger is.
   - `examples/virtual_keyboard/dotnet` types on the touchscreen without a keyboard.
   - `SLINT_SCALE_FACTOR=1.5` on a small display.

4. **The samples.** Publish each one as in [Builds](#builds), and run it on each renderer that works.
   Record the frames per second of `SLINT_DEBUG_PERFORMANCE=refresh_full_speed,console`,
   and any text with missing glyphs:
   - `examples/gallery/dotnet`, `examples/7guis/dotnet`, `examples/imagefilter/dotnet`, `examples/slide_puzzle/dotnet`.
   - `demos/printerdemo/dotnet`, `demos/home-automation/dotnet`, `demos/energy-monitor/dotnet`, `demos/usecases/dotnet`.
   - `examples/lols/dotnet`, the benchmark, with its numbers next to those of the VM.
   - `examples/mapsui/dotnet`, which needs the network, and draws with SkiaSharp's own `linux-arm64` library.

   Raspberry Pi OS Lite has few fonts.
   If text shows boxes, install `fonts-noto-core`, and note it in the README's section on embedded Linux.

5. **The library's tests on arm64.** The tests run without a display on the testing backend,
   and catch what differs on arm64, such as the sizes of structs in `InteropTests`.
   `Slint.Tests` is an executable on Microsoft.Testing.Platform, so it runs on the Pi without the SDK.

   The tests find their images and translations relative to `bin/Debug/net10.0/` in the repository,
   and the generated code holds absolute paths of the checkout.
   So publish in the VM from a checkout at the path it has on the Pi, and copy that layout over.
   The code-coverage extension of MSTest fails to load in a self-contained publish,
   so leave it out with a targets file that holds
   `<ItemGroup><TestingPlatformBuilderHook Remove="83B7B6C3-DC9C-4F30-8323-A3E1EBA7F65B" /></ItemGroup>` in a `<Project>`.
   One test loads the native library from the app's directory, so copy it there:

   ```sh
   # In the VM, from a checkout at /home/<user>/slint-test/repo, with slint-compiler on PATH:
   T=api/dotnet/Slint.Tests
   dotnet publish $T -c Debug -r linux-arm64 --self-contained -o $T/bin/Debug/net10.0 \
       -p:CustomAfterMicrosoftCommonTargets=$HOME/no-coverage.targets
   cp target/release/libslint_dotnet.so $T/bin/Debug/net10.0/
   tar czf tests.tgz --exclude=obj $T examples/memory/icons
   # On the Pi, after unpacking into ~/slint-test/repo:
   cd ~/slint-test/repo/api/dotnet/Slint.Tests/bin/Debug/net10.0
   SLINT_BACKEND=testing ./Slint.Tests
   ```

   All pass, except the one for Windows, which skips.
   Debug matters: `Slint.Markup` warns about a page that compiles again only in a Debug build of the app, and a test checks that warning.
   The `csharp` cases of `tests/cases` stay on CI's runners, since they compile Rust.

6. **Start time and memory.** The SD card and the A53 make this the slowest device yet.
   For the todo example, measure the time to the first frame, a second start, and the resident memory, `ps -o rss= -p <pid>`:
   - JIT, as published in [Builds](#builds).
   - ReadyToRun: add `-p:PublishReadyToRun=true` on the Mac.
   - Native AOT, published in the VM, with `<PublishAot>true</PublishAot>` in the project file,
     not on the command line, which would also apply it to the Slint libraries:

     ```sh
     dotnet publish -c Release -r linux-arm64 -o out/todo-aot examples/todo/dotnet-markup
     ```

   Also publish with `-p:SlintPrecompile=false`, which compiles the `.slint` files at startup, to show what precompiled units save.

7. **A desktop.** On Raspberry Pi OS with the desktop, which runs Wayland with labwc,
   the same apps without `SLINT_BACKEND`, on winit, with FemtoVG and with the software renderer.
   The window opens, resizes, and takes touch input like a mouse.
   Then from the console, after stopping the desktop with `sudo systemctl stop lightdm`, `linuxkms` works again.

8. **A kiosk.** The app starts at boot as a systemd service, as the user, without root:

   ```ini
   # /etc/systemd/system/todo.service
   [Unit]
   After=systemd-user-sessions.service

   [Service]
   User=pi
   SupplementaryGroups=video input render
   Environment=SLINT_BACKEND=linuxkms
   ExecStart=/home/pi/todo/Todo
   Restart=on-failure

   [Install]
   WantedBy=multi-user.target
   ```

   Disable the console's login on the display first, `sudo systemctl disable getty@tty1`, or it draws over the app.
   After a reboot, the app shows within a time you record, and comes back after `kill -9`.

## What's Different on a Raspberry Pi

- vc4 offers GLES 2.0 only, so a renderer that needs ES 3 fails to start; the software renderer always works.
- Without the `vc4-kms-v3d` overlay in `/boot/firmware/config.txt`, there's no `/dev/dri` at all.
  Current Raspberry Pi OS has it by default.
- Under-voltage throttles the CPU to 600 MHz; `vcgencmd get_throttled` shows a value other than `0x0` then.
- 1 GB of RAM: watch the resident memory of the larger samples, and of Mapsui with its tiles.
- The console blanks after 10 minutes, which `consoleblank=0` in `/boot/firmware/cmdline.txt` prevents, for long runs.

## Report

Add a dated line to item 17 of [the plan](dotnet-bindings.md), with the model, the OS, and the display,
what passed, the renderers that work on vc4, the frame rates, the start times, and what failed with its error.
Fix a failure on `dotnet/main`, unless it's in the binding that [#15019](https://github.com/slint-ui/slint/pull/15019) contains;
that fix goes on `dotnet/core`, and merges into `dotnet/main`.
A failure in Slint itself, such as in `linuxkms` on vc4, gets its own pull request from `master`, as #14565 did.
