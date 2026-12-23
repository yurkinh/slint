<!-- cSpell: ignore yurkinh devicectl mlaunch mtouch MVID workloadset -->
# Migrating the .NET Bindings to .NET 11

The plan for item 29 of [the roadmap](dotnet-bindings.md#roadmap).
Work on the branch `dotnet/feature-net11` of the fork `yurkinh/slint`, and merge it into `dotnet/main` with a pull request.
Record the results here, with the date.

## Decisions

- **.NET 11 only**, 2026-12-23: once the migration is finished, no project or package targets `net10.0`.
  .NET 10 is the long-term support release, so users who stay on it keep the last preview built for it.
- `dotnet/main` stays on .NET 10 until the migration is finished, so that fixes can still go out.
- `dotnet/core` stays on .NET 10, since #15019 is under review.
  Its merges into `dotnet/main` conflict on the files that both change, mainly the workflows and `Directory.Build.props`.

## What Changes

| Part | .NET 10 | .NET 11 | Consequence |
|---|---|---|---|
| SDK | 10.0.401 | 11.0.100 | `global.json` and every workflow |
| Android runtime | Mono | CoreCLR | Retest startup, memory, APK size, and the activity events |
| iOS runtime | Mono, or Native AOT | CoreCLR, or Native AOT | Retest the simulator and a device |
| .NET for iOS | 26.5, with Xcode 26.6 | 27.2, with Xcode 27.2 | CI moves from the runner `macos-26` to `xcode-27` |
| Emscripten | 3.1.56 | 6.0.2 | The workarounds for the old version may go |
| x64 processors | x86-64-v1 | x86-64-v2 | A new minimum to document |
| `dotnet watch` on mobile | Starts the app, applies nothing | Applies C# changes over a WebSocket | [Hot reload](#phase-4-hot-reload-on-android-and-ios) |

The projects use no API that .NET 11 removed or made obsolete.
They already require Android 8.0 (API 26) and iOS 15, which .NET 11 supports.

## Phase 1: Desktop

- [x] Set `net11.0` in every project, the test driver, and the smoke test, and pin SDK 11.0.100.
- [x] Run `Slint.Tests` on macOS: 140 passed and 1 skipped, which only runs on Windows, on 2026-12-23.
- [x] Run the test driver over `tests/cases`: all 1018 cases passed on 2026-12-23.
- [x] Build `examples/dotnet.slnx`, check its formatting, and run the smoke test: 37 of 37 projects kept running.
- [x] Run the tests of the Mapsui control, and build its samples: 10 of 10 tests passed.
- [ ] Publish `lols` with Native AOT, and an app as a single file, and start both.
- [ ] Compare the startup time and memory of `lols` with .NET 10.

## Phase 2: Browser

All on 2026-12-23, on macOS with SDK 11.0.100:

- [x] Build `slint_dotnet.a` without `scripts/strip_wasm_features.py`: Emscripten 6.0.2 accepts the objects, so the script is gone.
- [x] Try `WasmNativeStrip` without the override in `Slint.targets`: it works, and makes the download smaller.
- [x] Check that `slint_emscripten.js` works with Emscripten 6.0.2: it does, without changes.
- [x] Publish `BrowserTest`, and run all its steps in headless Chrome, with WebGL and with the software renderer: all pass.
  Chrome first rejected the module: Rust's standard library has the legacy exception instructions, and .NET 11's runtime the new ones.
  `Slint.targets` now has Emscripten translate them, with `-sBINARYEN_EXTRA_PASSES=--translate-to-exnref`.
- [x] Build the browser versions of `todo`, `gallery`, and Mapsui, and run Mapsui's steps in Chrome.
  SkiaSharp 3.119.4 doesn't link with Emscripten 6.0.2, so Mapsui moved to 5.4.0-beta.3, which uses SkiaSharp 4.158.1.
- [x] Compare the download size of `dotnet.native.wasm`: 18.5 MB, or 4.4 MB with Brotli, instead of 33 MB, or 7.2 MB.
- [x] Check that `dotnet watch` still applies C# changes in the browser: it does, but .NET 11 then reloads the page.
  Its script reloads any page without `window.Blazor`, which .NET 10 set for every WebAssembly app.
  The templates and examples set `globalThis.Blazor`, which keeps the page and its state.
- [ ] Report the reload to `dotnet/sdk`.
- [ ] Test in Firefox and Safari, which must support the new exception instructions too.

## Phase 3: Android and iOS

- [x] Android: build `todo`, `lols`, and Mapsui, and run the smoke test with `todo` on the `Pixel_9` emulator.
- [ ] Android: check that `SlintActivity` saves and restores its state on CoreCLR, and that callbacks arrive on the Slint thread.
- [ ] Android: compare the startup time and the APK size with .NET 10.
- [x] iOS: build `todo` and `lols` with Xcode 27.2, and run the smoke test with `todo` in a simulator.
  The simulator can't run Skia on wgpu 31, so the test uses the software renderer.
- [x] iOS: run `todo` and `lols` on the iPhone 13 in Release, with CoreCLR and with Native AOT, on 2026-12-23.
  `lols` didn't link with CoreCLR: the trimmer removes `Microsoft.iOS.dll` from an app whose C# code uses no iOS API,
  but the runtime loads it at startup. `Slint.iOS.xml` now keeps it.
  One run each of `lols`: 207,000 LOL/s in canvas mode and 879 in elements mode with CoreCLR, 191,000 and 794 with Native AOT.
  Publish with Native AOT from a clean output directory: after a CoreCLR build, the app bundle kept its assemblies.

## Phase 4: Hot Reload on Android and iOS

With .NET 10, `dotnet watch` started an Android app, but its agent never connected back, even for an app without Slint.
.NET 11 adds what was missing:

- A WebSocket transport between `dotnet watch` and the app, and a choice of device with `--device`.
- On Android, the build packages the agent and forwards the port with `adb reverse`.
- On iOS, the build copies the agent to a device and forwards the port with `mlaunch`,
  and [a deadlock at startup](https://github.com/dotnet/sdk/pull/54023) is fixed.

It works with Slint in the Android emulator, the iOS simulator, and on an iPhone 13, on 2026-12-23.

### Checks

Run each check first with a plain `dotnet new android` or `dotnet new ios` app, as the control.
If the control fails, the problem is in .NET: record the version and the upstream issue, and move on.

| Check | Android emulator | iOS simulator | iPhone 13 |
|---|---|---|---|
| H0. The control app applies a C# change | Passed | Passed | Passed |
| H1. `todo` starts under `dotnet watch`, and the agent connects | Passed | Passed | Passed |
| H2. A change in a callback's body applies without a restart | Passed | Passed | Passed |
| H3. The to-do list keeps its items after the change | Passed | Passed | Passed |
| H4. Five changes in a row apply | Passed | Passed | Passed |
| H5. A change that can't apply restarts the app, or says why | Passed, restarts | Passed, restarts | Passed, restarts |
| H6. Ctrl+R restarts the app, and the next change applies | Passed | Passed | Passed |
| H7. The app still applies changes after going to the background and back | Passed, after a fix | Passed | Passed |
| H8. A change to a page of `Slint.Markup` renders the window again | Passed, after a fix | Passed, after a fix | Passed |

The first change of `todo` took 0.5 s in the simulator, and later ones 0.02 to 0.1 s; later ones on Android took about 0.15 s.
On the iPhone, a change showed within about a second.

The checks found three bugs of ours, all fixed:

- On Android, opening the app from its icon after `dotnet run` or `dotnet watch` created a second activity, and Slint panicked.
  The activity now sets `LaunchMode = SlintActivity.LaunchMode`, as do the samples and templates.
- On Android, a new version of a `Slint.Markup` page closed the app:
  both instances share the activity's window, so hiding the old one ended the event loop.
- An app without `.slint` files, such as one with only `Slint.Markup` pages, didn't build when it embeds its files,
  which is the default on Android, iOS, and in the browser.

For H2, change what adding an item does in `examples/todo/dotnet/TodoLogic.cs`.
The process must stay the same, so compare its ID before and after.

Android, with the library from [Android](dotnet-bindings.md#android):

```sh
export SlintAndroid=true
dotnet watch --project examples/todo/dotnet-android --device emulator-5554
adb shell pidof dev.slint.dotnet.todo
```

iOS, with the framework from [iOS](dotnet-bindings.md#ios):

```sh
cd examples/todo/dotnet-ios
dotnet watch --device <simulator UDID> -e SLINT_BACKEND=winit-skia-software
dotnet watch -r ios-arm64 --device <iPhone UDID>
```

Run it in the project's directory: with `--project` from elsewhere, the launch fails with the error MT0069.
The simulator needs the software renderer.

Add `--verbose` if the agent doesn't connect.
In a script, stop the process `dotnet-watch.dll` too, which outlives its parent and keeps deploying.

### Risks With Slint

- **The entry point.** Slint owns the event loop: `Run` never returns on iOS, and `android_main` calls the C# code on its own thread.
  The agent starts before `Main`, and works with both.
- **The runtime identifier on an iPhone.** `TodoIOS.csproj` defaults to `iossimulator-arm64`.
  `dotnet watch` of SDK 11.0.100 then reads the WebSocket key of the simulator build, even with a device selected.
  The fix, [dotnet/sdk#56723](https://github.com/dotnet/sdk/pull/56723), is only in `main`;
  its backport to 11.0.2xx, [#57234](https://github.com/dotnet/sdk/pull/57234), was open on 2026-12-23.
  The command above passes `-r ios-arm64` to avoid it, which is enough on the iPhone.
  A project without a default needs it too: otherwise the build is for the simulator, and the launch fails with the error MT1207.
- **The registrar on an iPhone.** Hot Reload needs assemblies that the build doesn't modify.
  With the default registrar, `trimmable-static`, the launch stops with an error that asks for `Registrar=partial-static`.
  That one alone doesn't link, not even for a plain `dotnet new ios` app: it needs `MtouchLink=None` too.
  The samples and templates set both for Debug builds with `-r ios-arm64`.
- **A renewed profile on an iPhone.** The first launch after renewing the free provisioning profile failed with
  "its profile has not been explicitly trusted by the user"; a later launch worked.
- **`EmbedAssembliesIntoApk`.** The Android samples set it, so that `adb` can install the APK.
  Hot reload works with it; it's untested with Slint without it.
- **`SlintAndroid=true`.** `dotnet watch` must build and evaluate with it, so set it in the environment.

### `.slint` Files on a Device

`dotnet watch` applies only C# changes.
`.slint` files need their own design, since the app loads them from its package:
`Slint.targets` turns off `SlintLivePreview` on both platforms, with the warning `SLINT002`.

- [x] Check what a changed `.slint` file does under `dotnet watch`: nothing, without a message.
  As a `Watch` item, the file is noticed, but `dotnet watch` answers "No managed code changes to apply" and doesn't rebuild.
- [ ] Check that Ctrl+R rebuilds the app with the changed file.
- [ ] Choose between two designs: copying changed files to the device, where `LiveReloadingComponent` watches them,
  or sending them over a connection of our own.
- [ ] Prototype the chosen one in the Android emulator and the iOS simulator.
  A simulator app can read the Mac's files, so live reload may work there without any copying.

## Phase 5: CI, Packages, and Documentation

- [x] Set SDK 11.0.100 and the `net11.0` paths in the four workflows.
- [x] Move the iOS jobs of `ci.yaml` and `publish_nuget_package.yaml` to the runner `xcode-27`,
  and since 2026-12-23 the .NET jobs for macOS and the release binaries too.
  Select Xcode 27.2, since the runner defaults to 27.1, and install the workload set `11.0.100.1`.
  [An open issue](https://github.com/actions/runner-images/issues/15553) reports very high load with a booted simulator there.
- [x] Update the comments in the workflows about newer SDKs.
- [ ] Generate an app from every template, and build and start it from local packages.
- [x] Update `api/dotnet/README.md`, with the SDK, the x64 minimum, and what Phase 4 proves about hot reload.
- [x] Update [the plan](dotnet-bindings.md) and the Windows and Raspberry Pi checklists where they name .NET 10.
  Leave dated results as they are.
- [x] Add the change to `api/dotnet/WHATS_NEW.md`, as a breaking change.
- [ ] Run the publish workflow as a dry run.
- [ ] Publish the .NET 11 version of the website, and the approved articles, with the first preview for .NET 11.

## Phase 6: Hardware and Other Repositories

- [ ] Windows: run [the checklist](dotnet-windows-testing.md) again.
- [ ] Raspberry Pi 3: run checks 5 and 6 of [the checklist](dotnet-raspberry-pi-testing.md) again.
  .NET 11 compiles its ARM64 libraries for LSE, which the Cortex-A53 lacks, so apps without Native AOT may start more slowly.
- [ ] Once a preview for .NET 11 is published, move the fork of DrawnUI to it.

## Done When

- The fork's CI passes on `dotnet/feature-net11`, the iOS jobs included.
- The hot reload table is filled in, and every failure has a cause and an issue, ours or upstream.
- No project, template, workflow, or instruction targets `net10.0`.
- The dry run of the publish workflow passes.
