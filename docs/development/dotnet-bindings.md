<!-- cSpell: ignore ADDFB Blazor companyname Dmabuf drawnui getspecific jonathanpeppers kmsgrab MauiReactor Microcharts MVVM nint pthread simpleperf Skias uinput virgl wwwroot xplat yurkinh -->
# .NET Bindings

> Note for AI coding assistants (agents):
> **When to load this document:** Working on `api/dotnet/`, the C# code generator,
> or `tests/driver/dotnet`.
> For the other language bindings, see `ffi-language-bindings.md`.
> [Splitting the .NET bindings for upstream](dotnet-upstream-split.md) has the plan for replacing #14498.

## Overview

The .NET bindings follow the same shape as the Python and Node.js bindings:

| Part | Python | Node.js | .NET |
|---|---|---|---|
| Native crate wrapping `slint-interpreter` | `api/python/slint` | `api/node` | `api/dotnet/native` |
| Idiomatic host-language layer | `api/python/slint/slint/` | `api/node/typescript/` | `api/dotnet/Slint/` |
| Typed code generator | `generator/python.rs` | `generator/typescript.rs` | `generator/csharp.rs` |
| `tests/cases` driver | `tests/driver/python` | `tests/driver/nodejs` | `tests/driver/dotnet` |

The managed library targets `net11.0` and is AOT-compatible.

The bindings don't reuse `internal/interpreter/ffi.rs`.
That module exposes C++ layouts such as `SharedString` and `StructOpaque`,
which C# would have to mirror byte for byte.
`api/dotnet/native` instead exports a handle-based C ABI designed for P/Invoke.

## Layout

```
api/dotnet/
├── native/          # Rust crate `slint-dotnet`, builds libslint_dotnet.{dylib,so,dll}
├── Slint/           # C# library `Slint.csproj`, and build/Slint.targets
├── Slint.Compiler/  # packs slint-compiler for the Slint.Compiler package
├── Slint.Tests/     # MSTest tests on Microsoft.Testing.Platform
├── README.md        # the user documentation, also the README of the packages
└── Slint.slnx
```

## Native ABI

Every export in `api/dotnet/native` follows these rules:

- An object crosses the boundary as an opaque pointer from `Box::into_raw`,
  and each type has a matching `slint_dotnet_<type>_free`.
  C# wraps each one in a `SafeHandle`.
- Strings passed in are UTF-8 pointer and length pairs.
- Strings passed out are `OwnedString` structs, returned by value and released with `slint_dotnet_string_free`.
  Neither side frees memory the other allocated.
- A fallible function returns `bool`, or null for a pointer.
  `slint_dotnet_last_error` then returns the message for the current thread,
  and C# throws `SlintException`.
- Each export runs inside `catch_unwind`, since unwinding into managed code aborts the process.
  Release builds use `panic = "abort"`, so there a panic still aborts.
- A managed callback is a function pointer plus a `GCHandle` as user data.
  Rust calls the drop function pointer when it drops the closure, which frees the `GCHandle`.
- Slint objects are `!Send`.
  The first call claims the Slint thread and creates the platform there,
  except `slint_dotnet_backend_select`, which claims it so that `BackendSelector` can create another platform.
  Calls from any other thread fail with an error.
- Objects released on another thread, such as by the .NET finalizer, are dropped on the Slint thread through `invoke_from_event_loop`.
- An exception thrown by a .NET callback is kept until the native call returns, then rethrown.
  Inside the event loop, it also stops the loop, and `EventLoop.Run` rethrows it.

C# declares the exports with `[LibraryImport]` in `Slint/Interop/NativeMethods.cs`.

## Value Mapping

| Slint | C# |
|---|---|
| `string` | `string` |
| `int`, `float`, `length`, `duration`, … | `double` |
| `bool` | `bool` |
| `color`, solid `brush` | `Slint.Color` |
| gradient | `Slint.Brush` |
| `Point` | `Slint.Struct`, `Slint.LogicalPosition` in generated code |
| `keys`, `styled-text`, `data-transfer` | `Slint.Keys`, `Slint.StyledText`, `Slint.DataTransfer` |
| struct | `Slint.Struct` |
| array, model | `Slint.Model<T>`; any `IEnumerable` converts to a copy |
| enum | `Slint.EnumValue` |
| `image` | `Slint.Image` |
| anything else | `Slint.OpaqueValue`, passed back unchanged; no public property type gives one today |

Generated code narrows the numeric types and maps structs and enums to C# records and enums.
Numbers convert to integers with saturation and truncation, like Rust's `as`, which Slint uses.

## Models

A `Slint.Model<T>` that Slint uses is wrapped in a `ManagedModel` in `api/dotnet/native/models.rs`.
The `ManagedModel` holds a strong `GCHandle`, so Slint keeps the .NET model alive.
The .NET model holds only a `Weak` to the `ManagedModel`, to notify Slint of changes.
There's no strong reference back, so nothing forms a cycle across the two heaps.
Once Slint drops the model, a later conversion creates a new `ManagedModel`.

Reading a model property returns the original .NET object.
A model that Slint created, such as an array literal, comes back as a `Model<object?>` over the native value.

## Generated Code

`slint-compiler -f csharp` generates a class per exported component and global,
a `record` per struct, and an `enum` per enum.
Properties become C# properties, functions become methods,
and each callback becomes an `On…` method that sets the handler and an `Invoke…` method.
Names are PascalCase; one that collides with another member gets a `_` suffix.
A record initializes its fields with the struct's field defaults, which the compiler has already folded to constants.
A field that a struct from the application lacks takes the same default.
`--csharp-namespace` sets the namespace,
and `--csharp-runtime-path` sets where the code loads the `.slint` file from, relative to the application directory.

Like the Python module, the generated code runs the `.slint` file with the interpreter.
With `--csharp-unit`, `slint-compiler` also writes the compiled file, with `i_slint_compiler::generator::csharp::bundle`:
the unit of `llr::serialize`, the font files that it imports, and its images as `data:` URLs.
`Slint.targets` embeds it as `slint-unit:` and the runtime path, and the generated code reads it with `GeneratedApi.LoadUnit`.
That returns null for a unit of another Slint version, or with `SLINT_STYLE` set to another style,
and then, or with live preview, the generated code compiles the `.slint` file at run time.
Before creating a component, it checks that the file still has every member with the type the code was generated for,
and throws `SlintException` listing the differences otherwise.
The check is in C#, in `GeneratedApi`, because the generated code already lists each member.
Python instead embeds the API as JSON and compares it in Rust.

Struct and enum conversions are registered with `Slint.Generated.Conversion` when the first component is created.

### MSBuild

`Slint/build/Slint.targets` turns `<SlintFile>` items into generated code under `obj/`,
and copies them to the output directory, where the generated code loads them from:

```xml
<SlintFile Include="ui/app.slint" />
<SlintFile Include="ui/widgets.slint" Generate="false" />
```

Mark the files that `app.slint` imports with `Generate="false"`, so that they're copied but generate nothing.
`SlintNamespace` defaults to `RootNamespace`, and `SlintStyle` selects the widget style.
`SlintIncludePaths` and `<SlintLibraryPath Include="name" Path="..." />` items become `-I` and `-L`.
The generator passes them to `GeneratedApi.Load` and `CreateLive` as absolute paths.
`SlintCompilerPath` defaults to `target/debug/slint-compiler` in the repository, then to `slint-compiler` on `PATH`.
A package reference imports the targets automatically; with a project reference, import `Slint/build/Slint.targets`.

`<SlintProject Include="ui" />` compiles a project directory, the way `slint_build::compile(".")` does in Rust.
The generator gets the directory, and the generated code loads it at run time,
so the interpreter reads `slint-project.json` there too, with its edition, main file, and paths.
A target copies the project file and the `.slint` files under the directory, since wildcards can't expand per item outside a target.
A project gets no `-I` and `-L` from `SlintIncludePaths` and `<SlintLibraryPath>`,
because paths from the command line replace the ones of the project file.
The generation touches its outputs, since `slint-compiler` leaves an unchanged output as it is,
which would keep the target out of date.

### Test Driver

`tests/driver/dotnet` builds the generated code of all cases into one runner,
since a `dotnet build` per case takes seconds.
A case whose generated code doesn't compile is dropped from the runner and fails on its own.
The driver builds `slint-dotnet` with the `testing` feature,
which uses the test fonts and reports Windows as the operating system, like the interpreter driver.
It passes the include and library paths and the bundled translations of a case like the other drivers do.
Like them, it compiles each case with the edition of this Slint, since layout fixes such as #407 only apply from edition 1.19,
and a case with an `//edition:` line gets that edition instead.
It compiles each case to a unit too, with the same settings, and the runner embeds them, so every case runs from its unit.
The generated code would compile the case at run time without it, from a project directory that the driver doesn't create,
so a unit that doesn't load fails the case.
The driver generates the cases on every core, which takes it to about a minute on an Apple Silicon Mac.

The ```` ```csharp ```` blocks of a case go into `cases/<case>.test.cs`, which the runner calls after the `test` check.
The runner is the assembly `Slint.TestDriver`, which sees the internal `Slint.Testing`.
`Testing.Init` installs the testing backend with mocked time before the first use of Slint, like `initTesting` in Node.js.
`Slint.Tests` keeps the testing backend of `SLINT_BACKEND=testing`, which runs on real time for its timer tests.

## Packages

There are three packages.
`Slint` has the library, `build/Slint.targets`, and the native library of each platform in `runtimes/<rid>/native/`,
the iOS framework in `ios/slint_dotnet.xcframework`, outside `runtimes/` so that NuGet leaves it alone,
and the static library for `browser-wasm` with `slint_emscripten.js` in `browser/`, see roadmap item 24.
It depends on `Slint.Compiler`, which has `slint-compiler` in `tools/<rid>/`,
and a `buildTransitive` props file that tells `Slint.targets` where to look.
`Slint.targets` picks the binary for the runtime identifier of the SDK, and restores its executable bit,
since NuGet doesn't keep it.
`Slint.Templates` has the `dotnet new` templates in `content/`, see roadmap item 20;
its pack writes the IDs and the version of the other two into each `template.json`.
The desktop templates set `OutputType` to `WinExe`, like those of WPF and Avalonia,
so Windows opens no console window for the app.
The README's manual setup does the same, after `dotnet new console`.

Pack them with directories that have one sub-directory per runtime identifier:

```sh
dotnet pack api/dotnet/Slint.Compiler -c Release -p:Version=<version> -p:SlintCompilerBinariesDir=<dir>
dotnet pack api/dotnet/Slint -c Release -p:Version=<version> -p:SlintNativeRuntimesDir=<dir> -p:SlintIOSFramework=<xcframework> \
    -p:SlintBrowserLibrary=<slint_dotnet.a>
dotnet pack api/dotnet/Templates -c Release -p:Version=<version>
```

`.github/workflows/publish_nuget_package.yaml` builds the binaries on each platform, packs them,
and builds projects, and apps from each template, with the packages on macOS, Linux, Windows, Android, iOS, and the browser.
It runs the desktop projects, starts the iOS ones in a simulator, and clicks a published web app in headless Chrome,
and publishes the packages to nuget.org when asked to.

### Building the Packages Locally

A local pack has the platforms whose binaries you built, such as your machine's and Android's.
From the repository root, on an Apple Silicon Mac:

```sh
# The native library and the compiler for this machine
cargo build --release -p slint-dotnet -p slint-compiler

# The native library for Android devices, with the NDK variables of the Android section
cargo build --release -p slint-dotnet --target aarch64-linux-android

# One directory per runtime identifier
mkdir -p out/native/osx-arm64 out/native/android-arm64 out/compiler/osx-arm64
cp target/release/libslint_dotnet.dylib out/native/osx-arm64/
cp target/aarch64-linux-android/release/libslint_dotnet.so out/native/android-arm64/
cp target/release/slint-compiler out/compiler/osx-arm64/

cd api/dotnet
dotnet pack Slint.Compiler -c Release -o ../../out/packages -p:Version=1.19.0-local.1 \
    -p:SlintCompilerBinariesDir=$PWD/../../out/compiler
dotnet pack Slint -c Release -o ../../out/packages -p:Version=1.19.0-local.1 \
    -p:SlintNativeRuntimesDir=$PWD/../../out/native -p:SlintAndroid=true
dotnet pack Templates -o ../../out/packages -p:Version=1.19.0-local.1
```

For the browser, run `scripts/build_dotnet_browser.sh`, and pack `Slint` with `-p:SlintBrowserLibrary=$PWD/../../target/browser/slint_dotnet.a`.

| Platform | Runtime identifiers | Native library | Compiler |
|---|---|---|---|
| macOS | `osx-arm64`, `osx-x64` | `libslint_dotnet.dylib` | `slint-compiler` |
| Linux | `linux-x64`, `linux-arm64` | `libslint_dotnet.so` | `slint-compiler` |
| Windows | `win-x64`, `win-arm64` | `slint_dotnet.dll` | `slint-compiler.exe` |
| Android | `android-arm64`, `android-x64` | `libslint_dotnet.so`, from `target/<triple>/release` | none |

- `-p:SlintAndroid=true` needs the .NET Android workload, from `dotnet workload install android`.
  Leave it out, and the Android directories, for a desktop-only package.
- These packages have the ID `Slint`.
  For another ID, add `-p:SlintPackageId=<id> -p:SlintCommunityPackage=true` to each command, as the workflow does for a fork.
- Try the templates with `dotnet new install out/packages/Slint.Templates.1.19.0-local.1.nupkg`;
  an app from them references the packages of the same version, through the NuGet source below.
  Uninstall them before installing another pack of the same version,
  since `dotnet new install --force` over the same version leaves two registrations that break `dotnet new`.
- Use the packages from another project through a NuGet source:
  `dotnet nuget add source $PWD/out/packages --name slint-local`, or a `nuget.config` that lists the directory.
  NuGet caches a version once it installed it, so give each pack a new version, or clear `~/.nuget/packages/<id>`.

To generate the C# code of a `.slint` file without MSBuild, see "Generating the Code by Hand" in `api/dotnet/README.md`.
NuGet license expressions only know SPDX licenses, so the packages carry `LICENSE.md` instead.

NuGet only imports `build/<id>.targets` and `buildTransitive/<id>.props`,
so the packed MSBuild files take the name of the package.
`SlintPackageId` sets the ID, `Slint` by default, and the compiler package is `<id>.Compiler`.
`SlintCommunityPackage=true` packs a build that the Slint project doesn't publish:
it takes the authors and repository from `SlintPackageAuthors` and `SlintPackageRepositoryUrl`,
leaves out the Slint logo, and says so in the description.
The workflow switches to it when the repository variable `SLINT_NUGET_PACKAGE_ID` is set,
and refuses to pack `Slint` outside `slint-ui/slint`.

Publishing uses nuget.org trusted publishing, so the repository stores no API key.
`NuGet/login` trades the GitHub OIDC token for an API key that's valid for an hour.
It needs a nuget.org policy for the repository, the workflow file `publish_nuget_package.yaml`,
and the `nuget` environment, plus the secret `NUGET_USER` with the nuget.org profile name that owns the policy.

## Threading and macOS

winit and AppKit need the event loop on the process main thread.
A console app's `Main` runs there, so call `EventLoop.Run()` from `Main`.

On Windows, winit calls `OleInitialize` for drag and drop when it creates a window,
which panics on a thread in a multithreaded apartment.
The main thread of a .NET console app is one, unless `Main` has `[STAThread]`,
so the README, the samples, and the templates use an explicit `[STAThread] Main`.
Top-level statements and `async Main` can't have it.
With the winit backend, `ComponentDefinition.Create`, `ComponentInstance.CreateLive`, and `Run` throw an `InvalidOperationException` on such a thread,
before winit can abort the process.
`slint_dotnet_backend_is_winit` reads `SLINT_BACKEND` the way the backend selector does.

While the loop runs, `SynchronizationContext.Current` is a `SlintSynchronizationContext`,
which posts through `invoke_from_event_loop`.
So `await` in a callback continues on the Slint thread,
and `EventLoop.Run(Func<Task>)` runs an `async` main function until it completes.

Hiding the last window queues a quit, even while the loop isn't running.
The next `EventLoop.Run` then returns right away.

Test runners call tests from thread pool threads.
`Slint.Tests` runs every test on one dedicated thread and uses the testing backend
(`SLINT_BACKEND=testing`, crate feature `backend-testing`).

## Lifetime

A callback that captures its own `ComponentInstance` forms a cycle:
Rust holds a `GCHandle` to the delegate, and the delegate holds the instance.
Dispose the instance explicitly, or capture a `WeakReference` in the callback.

## Building and Testing

[Testing on Windows](dotnet-windows-testing.md) lists the checks to run on a Windows machine.

```sh
cargo build -p slint-dotnet --features testing
cargo build -p slint-compiler
dotnet test --project api/dotnet/Slint.Tests
cargo test --manifest-path tests/Cargo.toml -p test-driver-dotnet
```

`Slint.csproj` copies `target/debug/libslint_dotnet.*` to the output of every project that references it.
Build with `-p:SlintCargoProfile=release` to use the release build instead,
and rebuild the C# project after building the native library for the first time.
At run time, `SLINT_DOTNET_NATIVE_LIBRARY` overrides the library path.

For the browser, with rustup's `wasm32-unknown-emscripten` target and the `wasm-tools` workload, but no Emscripten SDK of its own:

```sh
scripts/build_dotnet_browser.sh
cd api/dotnet/BrowserTest
dotnet publish -c Release
node ../../../scripts/run_in_chrome.mjs steps/run.json bin/Release/net11.0/publish/wwwroot
```

`dotnet run` in a browser project serves it for a try by hand.
The `testing` feature of the desktop build matters: without it, `SLINT_BACKEND=testing` falls back to winit, which aborts the test host.

The C++ build compiles `slint-compiler` without its `csharp` feature,
so C# code in `tools/compiler` needs `#[cfg(feature = "csharp")]`, which only the C++ jobs of CI catch.
A clean checkout has no build of `Slint.SourceGenerator` when MSBuild evaluates a project,
so `Slint.targets` adds it as an analyzer in a target, after the project references are built.

GitHub runs no workflow for a pull request with merge conflicts, so a push that doesn't start CI needs a merge of `master`.
A version bump of `master` conflicts in `Cargo.toml`, where `i-slint-backend-emscripten` is ours,
and `scripts/upgrade_version.sh` also bumps `api/dotnet/Directory.Build.props`.
When `master` ports the test cases, it doesn't update their `csharp` blocks,
such as `assign_equal_model`, which now calls `do()` in `init`, so its block reads `test` instead.
The .NET jobs for macOS and iOS run on `xcode-27` with Xcode 27.2, which `.github/actions/select-xcode-27` selects.
The smoke test of the samples runs them with the testing backend, which creates no `NSApplication`,
so `SystemTrayIcon` opens the shared application before it uses the status bar,
which otherwise fails `CGSConnectionByID` on the runner, which has no window server session.
With units, nothing else connects to the window server first, as the compiler's font lookup did.
MSBuild gives a runtime path with the separator of the platform, such as `ui\generated.slint` on Windows,
and so does the name of a unit's resource.

`api/dotnet/global.json` pins the .NET SDK to 11.0.100, accepting newer patches of its feature band locally,
and the workflows install exactly that version.
The day a new SDK appears in the release list, its download can still fail, which broke every .NET job once.

## Samples

A C# port of an example or demo lives in its `dotnet/` directory, like `examples/memory/dotnet`:

- The project references `api/dotnet/Slint/Slint.csproj` and imports `Slint.targets`,
  with a comment on the `PackageReference` to use outside the repository.
- `<SlintFile>` or `<SlintProject>` points at the shared `.slint` files of the sample, which stay where they are.
- `Main` is explicit and has `[STAThread]`, see [Threading and macOS](#threading-and-macos).
- `examples/dotnet.slnx` lists every port, and CI builds it and checks its formatting on macOS, Linux, and Windows.
- CI then starts each port with the testing backend, through `examples/dotnet-smoke-test.cs`,
  and fails if one exits within 5 seconds.
  Run it locally after a build with `dotnet run examples/dotnet-smoke-test.cs -- examples/dotnet.slnx`.
  A port that needs arguments gets them from the table in the script.
- `tests/cases/7guis` links to `examples/7guis`, and the test drivers run every `.slint` file under it,
  so the 7GUIs ports set `SlintCopyToOutput` to false, which keeps copies out of `bin`.
- The README of the sample gets a C# column or section next to the other languages.

## Android

Slint owns the entry point on Android, as in the C++ API:

1. The app's activity derives from `SlintActivity`, a `NativeActivity`.
   Its `OnCreate` registers the C# entry point and event callbacks with `slint_dotnet_android_set_callbacks`.
2. `NativeActivity` loads `libslint_dotnet.so`, named by the `android.app.lib_name` meta-data,
   and android-activity runs `android_main` in `api/dotnet/native/android.rs` on a thread of its own.
3. `android_main` installs Slint's Android platform, claims that thread as the Slint thread, and calls the entry point,
   which extracts the `.slint` assets, if there are any, and runs `SlintMain`.
4. The platform's event listener passes Android's activity events back to C#, while `Run` polls them:
   the saved state, and the pause, resume, and low-memory events.

Slint's state is thread-local, and `SLINT_THREAD` stays with the first thread,
so a second `android_main` in the same process can't use Slint.
`SlintActivity` handles configuration changes itself, and ends the process in `OnDestroy`.

An APK has no output directory, so `SlintEmbedFiles` is on by default on Android and iOS,
and the assembly embeds the `.slint` files with the images and fonts they use.
With `SlintEmbedFiles=false`, `Slint.targets` adds only the files of `SlintFile` and `SlintProject` items as assets under `slint/`,
at the paths that the generated code loads, and their runtime paths stay relative even with `SlintCopyToOutput=false`.
`SlintActivity` then extracts them to its files directory and sets `GeneratedApi.BaseDirectory`.

The `net11.0-android` build of `Slint.csproj` needs the .NET Android workload, so it's only built with `SlintAndroid=true`,
in `obj/android` and `bin/android`.
Build the native library with the NDK, for `aarch64-linux-android` on devices and Apple Silicon emulators,
and `x86_64-linux-android` for other emulators.
Use NDK 30, as CI does: with NDK 28, the library fails to load, missing `std::__hash_memory`.

```sh
NDK=$HOME/Library/Android/sdk/ndk/30.0.16248370
BIN=$NDK/toolchains/llvm/prebuilt/darwin-x86_64/bin   # linux-x86_64 on Linux
export ANDROID_NDK_ROOT=$NDK
export CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER=$BIN/aarch64-linux-android26-clang
export CC_aarch64_linux_android=$BIN/aarch64-linux-android26-clang
export CXX_aarch64_linux_android=$BIN/aarch64-linux-android26-clang++
export AR_aarch64_linux_android=$BIN/llvm-ar
cargo build --release -p slint-dotnet --target aarch64-linux-android
dotnet build examples/todo/dotnet-android -p:SlintAndroid=true
scripts/dotnet_android_smoke_test.sh examples/todo/dotnet-android/bin/Debug/net11.0-android/dev.slint.dotnet.todo-Signed.apk dev.slint.dotnet.todo
```

Apps that reference `Slint.csproj` get the release builds from `target/<triple>/release`,
since a debug build makes every APK hundreds of megabytes.
The package has them in `runtimes/android-arm64` and `runtimes/android-x64` instead.
The ".NET Android" job of CI builds the todo example for `x86_64` and starts it in an emulator with the smoke test script.


## iOS

Slint owns the app on iOS too, as in the C++ API:
the C# `Main` creates components and calls `Run`, where the winit backend calls `UIApplicationMain`, which doesn't return.
There's no C# app delegate; the app's `Info.plist` names `SlintWindowSceneDelegate`, the scene delegate of the winit backend.

An iOS app embeds `slint-dotnet` as a dynamic framework, like SkiaSharp and the .NET runtime's own libraries:

- `scripts/build_dotnet_ios.sh` builds it with `cargo rustc --crate-type cdylib` for `aarch64-apple-ios` and `aarch64-apple-ios-sim`,
  with the winit backend and Skia only, as `slint_dotnet.framework`, and combines them into `target/ios/slint_dotnet.xcframework`.
- A static library would be 216 MB for the two, since it keeps all the code of Rust's standard library and Skia,
  and stripping it breaks the link; the frameworks, already linked and stripped, are 43 MB, 21 MB in a package.
- For a `net11.0-ios` app, `Slint.targets` adds it as a `NativeReference` of kind `Framework`,
  from `ios/` in the package, outside `runtimes/` so that NuGet doesn't treat it as native assets.
- `NativeLibraryResolver` loads `@rpath/slint_dotnet.framework/slint_dotnet` on iOS, so `Slint.dll` needs no iOS build.
- The assembly embeds the `.slint` files, as on Android.
  With `SlintEmbedFiles=false`, `Slint.targets` adds them as bundle resources instead, at the paths that the generated code loads relative to the bundle.
- `Slint.targets` keeps the desktop library that `Slint.csproj` copies out of the app.

```sh
scripts/build_dotnet_ios.sh
dotnet build examples/todo/dotnet-ios -t:Run
scripts/dotnet_ios_smoke_test.sh examples/todo/dotnet-ios/bin/Debug/net11.0-ios/iossimulator-arm64/TodoIOS.app dev.slint.dotnet.todo
```

The ".NET iOS" job of CI builds the library for both targets and the todo example, and starts it in an iPhone simulator with the smoke test script.
Each .NET for iOS requires one Xcode version, so CI installs the workload set `11.0.100.1`, whose .NET for iOS 27.2 takes Xcode 27.2,
and selects that Xcode on the runner `xcode-27`, whose default is 27.1.

## Roadmap

The numbers stay stable, so that commits and discussions can refer to them.

Done:

- **1.** Native crate and C# library: compile from a string or file, properties, callbacks, functions, globals, event loop.
- **2.** Models, timers, `async` through a `SynchronizationContext`, lifetime tests.
- **3.** `-f csharp` generator, MSBuild `<SlintFile>` items, API match check, `tests/driver/dotnet`.
- **4.** CI workflow, user documentation, an example, NuGet packages per runtime identifier.
  `.github/workflows/dotnet_test_reusable.yaml` runs the tests on macOS, Linux, and Windows,
  and `examples/memory/dotnet` is the example.
- **5.** Live reload of `.slint` files, see [Live Reload](#live-reload).
  Together with .NET Hot Reload, through `dotnet watch` or a debugger, both `.slint` and C# changes apply without a restart.
- **6.** Publishing to nuget.org with trusted publishing, see [Packages](#packages).
  Until the Slint project publishes them, a fork publishes community packages under its own IDs,
  such as `yurkinh.slint.net` and `yurkinh.slint.net.Compiler`.
  `api/dotnet/WHATS_NEW.md` lists what each preview added, up to 1.19.0-preview.12.
  To build packages without the workflow, such as for a fork or an unpublished change,
  follow [Building the Packages Locally](#building-the-packages-locally);
  to generate the C# code in a script, "Generating the Code by Hand" in `api/dotnet/README.md`.
- **7.** The proposal to upstream the bindings, in [discussion #3550](https://github.com/slint-ui/slint/discussions/3550).
  The pull request itself is item 14.
- **8.** API gaps compared to Python and Node.js:
  - a `Window` API, for size, position, scale factor, and close requests
  - typed `brush`, gradients, `LogicalPosition`, and `LogicalSize`
  - typed `keys`, styled text, and data transfer
  - include and library paths in generated code
  - translations, bundled and through an `ITranslator`
  - the model adapters, in C# in `Slint/ModelAdapters.cs`
  - C# names for exported aliases of components; structs and enums keep only their own name
- **9.** `csharp` test blocks in `tests/cases`, see [Test Driver](#test-driver).
  The 18 cases with Python blocks and `callbacks/handler` have one.
  They use `Slint.Testing` for clicks, keys, and mocked time.
  Writing them found that generated records ignored struct field defaults,
  and that numbers converted to integers by rounding, and threw on overflow.
- **12.** Project directories, with `<SlintProject>`, see [MSBuild](#msbuild).
  They compile and load with the edition and the settings of their `slint-project.json`.
  A `.slint` path still compiles without a project file, and so without an edition.
- **15.** C# ports of the examples and demos, see [Samples](#samples): 31 projects in `examples/dotnet.slnx`.
  - Ports of the samples with Python or JavaScript logic, such as `todo`, `printerdemo`, `dnd-kanban`, and `slide_puzzle`.
  - Ports of the samples with logic only in Rust, such as `7guis`, `todo-mvc`, `gallery`, and `usecases`.
  - `imagefilter`, `plotter`, and `maps`, whose images come from pixels and downloads, with filters and a 3D plot in plain C#.
  - `weather-demo`, a `launcher` of the C# ports, and `examples/dotnet-viewer` for the samples without logic.
  - `examples/lols`, a port of the [LOLs per second](https://github.com/jonathanpeppers/lols) test, also for Android.
    The draft [jonathanpeppers/lols#5](https://github.com/jonathanpeppers/lols/pull/5) proposes it to the original as `src/slint`,
    built from the `yurkinh.slint.net` package, next to the Java, .NET for Android, MAUI, and Flutter versions,
    updated to build today, and `scripts/compare-android.sh`, which runs them all on a phone.
    Following its review, the .NET for Android versions build their Java helper from `src/android-native`
    with `AndroidGradleProject`, updated to Gradle 8 for the JDK 21 of .NET 10, instead of shipping `lols.aar`,
    and their `nuget.config` with the `dotnet6` feed is gone.
  - The ports needed `Window.DispatchEvent`, `DataTransfer.UserData`, `FilterModel` and `SortModel` with `SourceRow` and `Reset`,
    `Keys.ToParts`, the `Image` functions for pixels and data, and tray icon components without `Window` and `Run`.
  - `opengl_underlay` and `opengl_texture` draw with OpenGL, see item 18.
  - Not ported: the samples for embedded platforms, WGPU, and native media,
    such as `mcu-*`, `uefi-demo`, `wgpu_texture`, `bevy`, `vtk`, `ffmpeg`, `gstreamer-player`, and `servo`; see items 17 and 18.
  - The stock quote service of `async-io` no longer answers in any language, so the C# version reports the error.
- **11.** On Windows, a clear exception in `Create` and `Run` for a thread that isn't in a single-threaded apartment,
  instead of a winit panic, see [Threading and macOS](#threading-and-macos).
  Turning off drag and drop in winit would make such threads work, but lose file drops,
  and Slint doesn't expose that option.
  On 2026-11-10 on Windows, it caught the examples of item 26, which had no `[STAThread]`.
- **13.** More `csharp` blocks, ported from the `rust` or `js` blocks of the cases for models, focus, callbacks,
  globals, animations, and timers: 112 cases have one.
  Writing them found that `.slint` code couldn't add or remove rows of a C# model,
  and that a global exported under more names got a class for only one of them.
  Cases with pinch gestures or flickable physics have no block,
  since `Slint.Testing` has no helpers for those.
  On Windows, on 2026-11-10, all 974 cases pass, and so do the 138 tests of the library.
- **16.** A smoke test of the sample ports in CI, see [Samples](#samples).
  On Windows, on 2026-11-10, all 37 projects keep running for 5 seconds.
  It uses the testing backend, which skips the apartment check of item 11, so it can't find a missing `[STAThread]`.
  It catches a port that fails at startup, such as on a `.slint` file it can't load or an exception in `Main`.
  It doesn't click through them, so their logic still has no tests beyond the parser of `7guis/Cells`.
- **14.** The upstream pull request, [#14498](https://github.com/slint-ui/slint/pull/14498), out of draft.
  Superseded: upstream declined new language bindings on 2026-11-12, and #14498 closed on 2026-11-17.
  [Splitting the .NET bindings for upstream](dotnet-upstream-split.md) replaces it, with its status:
  #15016, #15017, and #15325 merged, #15018 waits for a new design, and #15019, the minimal binding of `dotnet/core`, waits for review.
  The history below is of #14498.
  On 2026-11-04, `dotnet_bindings` merged `dotnet_dev` up to item 25, phase 4,
  so it has iOS, the templates, Microcharts' `Image.FromPremultipliedRgba8`, the browser, embedding, and MVVM,
  items 17 and 20 to 25.
  Its description lists what each preview added, up to preview 12.
  On 2026-11-06, it renamed struct fields that collide with the members of a C# record, which a Copilot review found,
  and merged `master` at 1.20.0.
  Then all its 47 CI jobs passed, with 17 skipped.
  On 2026-11-07, it took the embedding of `.slint` files and their images on Android and iOS, from iOS phase 4 of item 17.
  On 2026-11-09, it took item 27, units compiled at build time, with `master`, and its description lists them in preview 12.
  Its CI then found two failures, both fixed in the pull request:
  the unit test named its resource with `/`, which is `\` on Windows,
  and the SystemTray example crashed on the macOS runner, fixed in Slint's tray code, see [Building and Testing](#building-and-testing).
  The ".NET Android" job also failed once, when Android ended the todo example as its incremental install finished.
  After a merge of `master` on 2026-11-09, all its 48 CI checks pass, with 18 skipped.
  On 2026-11-10, after another merge of `master`, the ".NET Android" job failed when adb lost the emulator
  just as the smoke test asked whether the app ran, which counted as an app that had ended.
  The smoke test now runs each query again after reconnecting when adb itself fails; then all 48 checks pass again, with 18 skipped.
  The `linuxkms` change of the manual test fixes Slint itself, so it went upstream on its own,
  as [#14565](https://github.com/slint-ui/slint/pull/14565), merged on 2026-10-31.
  Before it's merged, it needs the official `Slint` package IDs, a squash, and a `ChangeLog:` trailer.
  Until then, `master` of the fork mirrors `slint-ui/slint`, and `dotnet_bindings` merges it after each sync.
  `dotnet_bindings` takes only fixes for the review and CI now, with new work staying on `dotnet_dev`,
  which merges `dotnet_bindings` back.
  The README links to `WHATS_NEW.md` and the community page on the fork, which the pull request points at `slint-ui/slint` instead.

- **19.** Performance compared with Rust, measured with lols and profiled on macOS and an Android emulator.
  The model ranges and the struct call below are in 1.19.0-preview.9.
  The generated code compiles its `.slint` files at startup: in a release build, 20 to 100 ms for the samples,
  such as about 100 ms for `gallery` and 40 ms for `printerdemo`, plus about 50 ms for the first compile in a process.
  Layout, rendering, and text are the same Rust code as in a Rust app; only bindings and callbacks in `.slint` run in the interpreter.
  - The lols canvas showed that calls across the native boundary cost the most:
    notifying a model change per row halved its rate, compared with once per frame.
    `ListModel` has `InsertRange` and `RemoveRange`, and the elements mode of lols changes its rows once per frame with them.
    A struct crosses with one call, `slint_dotnet_value_new_struct`, which takes the field names, the values,
    and the numbers inline, instead of three calls per field.
    On a Pixel 9 emulator, both together took the Slint thread's CPU time during the test from about 3050 to 2830 ms in the elements mode,
    and from 500 to 470 ms in the canvas mode, about 6%; LOL/s is bound by the producer's sleeps in both.
    What's left is Slint's own work: in the canvas mode, the Slint thread is busy for almost the whole test.
  - Profiles of lols, against a Rust version with the same `.slint` file, logic, and Skia renderer,
    with `sample` on macOS and `simpleperf` on a Pixel 9 emulator:
    - On macOS, `canvas` keeps the Slint thread busy in both languages, 65 to 69% of it in Skia rasterizing the glyphs of rotated text.
      The interpreter and the bindings add about 5% in C#.
      In `elements`, the Slint thread is busy 32% of the time in C# and 21% in Rust:
      the interpreter evaluates the row bindings and creates a `Text` per row (about 8 points),
      and the bindings convert rows (about 3).
    - On the emulator, the Slint thread's CPU time during the test is 450 ms in C# and 390 ms in Rust for `canvas`,
      and 2570 ms in C# and 1690 ms in Rust for `elements`, at the same LOL/s.
      In `elements`, the interpreter cloning expressions and allocating for each new row dominates the difference.
    - Every export checks the Slint thread with `std::thread::current`, which costs a `pthread_getspecific` call on Android,
      about 5% of the busy time in `canvas`.
      Reading the thread from a register instead made no measurable difference, so the check stays.
    - What the bindings could still save is small: a generated record converts through a `Struct` dictionary per row,
      which the generator could replace with a direct conversion.
      The larger share is the interpreter's, and so a matter of Slint itself, see the next item.
  - LOL/s can't show such changes, since the producer's sleeps bound it.
    Compare the Slint thread's CPU time during the test instead, from `/proc/thread-self/stat`, on one emulator session.
    On a phone, the Slint thread draws frame after frame while the screen is on, so the frame rate shows the cost there,
    and with the screen off it doesn't draw at all.
  - Compiling `.slint` ahead of time, like the Rust and C++ generators, isn't planned:
    every app build would need a Rust or C++ toolchain for each target, compiled components would need a C ABI and C# wrappers of their own,
    and live reload and loading `.slint` files at run time would go.

- **18.** Drawing with OpenGL, for the samples `opengl_underlay` and `opengl_texture`, published in 1.19.0-preview.9.
  `BackendSelector` requires a renderer that uses OpenGL, `Window.SetRenderingNotifier` passes each `RenderingState`
  and a `GraphicsApi`, whose `GetProcAddress` loads OpenGL functions, and `Image.FromBorrowedOpenGLTexture` shows a texture.
  The C# samples call OpenGL through function pointers in a small `GL` class, without a binding library,
  and pick GLSL 1.50 or ES 3.00 at run time, since macOS only has desktop OpenGL.
  `wgpu_texture` and `bevy` aren't portable: Slint's WGPU notifier hands over Rust `wgpu` objects,
  which C# can't use, and Bevy is a Rust engine.
- **24.** Slint.NET in the browser, on .NET's WebAssembly runtime: the same C# API, generated code, and models as on the desktop.
  Done in two commits, the shared Emscripten backend and the .NET support, merged into `dotnet_bindings` on 2026-11-03;
  1.19.0-preview.11 is the first package with it.
  `slint-dotnet` builds as a static library for `wasm32-unknown-emscripten` and links into the app's `dotnet.native.wasm`
  through `NativeFileReference`, so the 153 imports stay P/Invokes.
  It uses the Emscripten backend of C++, which moved to `internal/backends/emscripten` for both:
  it renders into a `<canvas>` with FemtoVG on WebGL 2, or with the software renderer through `SLINT_BACKEND=emscripten-software`.
  The test app is `api/dotnet/BrowserTest`, and `run_in_chrome.mjs` drives it in headless Chrome.
  - Phase 0, done: in headless Chrome, an app compiles a component, sets and reads its properties, has Slint call a C# callback,
    and renders a frame to a canvas.
    It needed four changes:
    - The objects lose the target features `bulk-memory-opt` and `call-indirect-overlong`, which the Emscripten 3.1.56 of .NET 10 doesn't know,
      and `WasmNativeStrip` is off. .NET 11 needs neither, see item 29.
    - The interpreter's web-only code checks `target_os = "unknown"`, so Emscripten takes the native code, without `wasm-bindgen`.
    - The 10 imports that take function pointers take them as `nint`, behind wrappers with the typed signatures:
      Mono on WebAssembly has no interpreter-to-native call for function-pointer parameters, and aborts at the first one.
    - The backend selector has no backend to pick for Emscripten, so `slint-dotnet` installs the Emscripten backend itself.
      Slint reads Emscripten's environment, which the page sets with `withEnvironmentVariable`, not .NET's.
  - Phase 1, done: the platform.
    - `EventLoop.RunAsync`, `ComponentInstance.RunAsync`, and `RunAsync` on generated windows.
      In the browser they return while the loop runs from `requestAnimationFrame`, through the backend's `start_event_loop`,
      and the task completes when the loop quits, or fails with the exception of a callback; `Run` throws there.
      Elsewhere they run like `Run`.
    - `scripts/build_dotnet_browser.sh` builds `target/browser/slint_dotnet.a`, with the testing exports, since the app links every import.
      For `browser-wasm`, `Slint.targets` adds it, Slint's JavaScript glue with `--js-library`, and the WebGL 2 settings.
    - .NET's WebAssembly SDK has no files for Emscripten's file system, so the assembly embeds the `.slint` files and the images they use,
      from the dependency file of `slint-compiler`, which lists the images for C# too.
      `GeneratedApi` writes them back before it loads the first file.
      On WebAssembly, Slint embeds the Inter font, so text needs no font from the page.
    - `api/dotnet/BrowserTest`, a counter, and `examples/todo/dotnet-browser` run in headless Chrome with both renderers, also at a device pixel ratio of 2:
      clicks, typing, a timer, `await` in a callback, quitting, and an exception in a callback.
      `scripts/run_in_chrome.mjs` drives them with the steps of a JSON file, such as `BrowserTest/steps/run.json`.
    - `dotnet.native.wasm` is 34.6 MB, or 11 MB with gzip, before any work on its size.
  - Phase 2, done: input and paths, in the Emscripten backend, so C++ gets the input too.
    - A hidden `<input>` has the focus while a Slint text input has it, at the text cursor, with the `inputmode` of its input type:
      phones show their keyboard, and text without key events, an input method's composition, and the browser's `paste`, `copy`, and `cut` events reach Slint.
      Outside those events, a copy goes to `navigator.clipboard`, and a paste gets nothing, since the browser reads the clipboard only in a `paste` event.
    - Touch works with pointer events; tested with Chrome's emulation of a phone at a device pixel ratio of 3.
      Since phase 3 of item 28, each finger reaches Slint as a touch point, as with winit,
      so two fingers give `ScaleRotateGestureHandler` pinches and rotations.
    - The assembly embeds the files at their paths relative to the project, and `GeneratedApi` writes them under `/slint/`,
      one level deeper for each `../` they start with.
      The generated code has absolute include and library paths, so a project with them also embeds its directory, to map them.
    - `BrowserTest` has steps for a phone's keyboard, an input method, the clipboard, touch, and an import through an include path.
    - Slint draws text with the Inter font that it embeds on WebAssembly, and can't use the browser's fonts,
      so Japanese and other scripts that Inter lacks show no glyphs; the steps check the text that reaches C#, not the pixels.
    - Limits: a path with a space doesn't work, since the dependency file separates paths with spaces;
      the files of all assemblies share `/slint/`; and an include path from a Windows build isn't mapped.
  - Phase 3, done: packaging.
    - `SlintBrowserLibrary` packs the static library with `slint_emscripten.js` in `browser/` of the package, where `Slint.targets` finds them.
      `build_browser` of the publish workflow builds it, and `test_browser_package` publishes a trimmed Release app from the `slint-web` template,
      clicks its button in headless Chrome, and builds `slint-xplat --platforms web`.
      A package with it worked locally in the same steps.
    - The templates `slint-web`, and `web` in `slint-xplat`, which isn't in the defaults since it needs the `wasm-tools` workload.
    - `examples/gallery/dotnet-browser`, with its bundled translations, which the build embeds too; the gallery's logic moved to `GalleryLogic.cs`.
    - The Emscripten backend creates the WebGL context in `slint_emscripten.js`:
      the attributes struct of `emscripten_webgl_create_context` has `int` fields up to Emscripten 3.1.56, which .NET 10 links with,
      and `bool` fields after, so the Rust struct overran the stack, which only the optimized link of a publish showed.
    - `run_in_chrome.mjs` renders WebGL with SwiftShader, as CI's machines without a GPU do, and `LOCALE` sets the browser's language.
    - A published app downloads `dotnet.native.wasm` of 33 MB, or 7.2 MB with Brotli; with .NET 11, 18.5 MB, or 4.4 MB.
    - The browser examples aren't in `examples/dotnet.slnx`, since CI builds it without the `wasm-tools` workload.
  - Phase 4, CI and docs:
    - Done: `dotnet_browser` of `ci.yaml` publishes a trimmed Release build of `BrowserTest`, runs all its steps in headless Chrome,
      with both renderers and a phone's touch, and builds the todo and gallery examples for the browser.
      The steps press the shortcut key as `Mod`, which `run_in_chrome.mjs` turns into Meta on macOS and Control elsewhere.
    - Done: the README's Web section, What's New of 1.19.0-preview.11, the community page's Web section, and the article "Slint ♥ .NET, Part 2", see item 10.
    - `build_browser` of the publish workflow built the library on its first run on GitHub.
  - From [Platform.Maui.Web](https://github.com/shinyorg/mauiplatforms), a MAUI backend for the browser that renders DOM elements:
    `requestAnimationFrame` drives its animations from C#; a `buildTransitive` targets file registers its resources as static web assets;
    and its CI tests the published, trimmed build in headless Chrome over the DevTools protocol, since trimming breaks most often.
    It needs no workload, unlike Slint, which links native code: apps need the `wasm-tools` workload.
  - Risks: the download, where `wasm-opt`, trimming, and precompiled `.slint` files without the compiler can help;
    trimming of the generated code; and one thread, so nothing may block, such as a modal dialog's nested event loop.
  - Limits of the backend: one window, which renders into the canvas.
  - Hot reload, tested with an app from the `slint-web` template of 1.19.0-preview.11:
    `dotnet watch` applies C# changes while the page runs, and keeps its state.
    A `.slint` change regenerates the C# code but leaves the embedded file in the running assembly,
    so it needs a restart with Ctrl+R; the README and the web templates say so.
  - Next, when an app needs it:
    - Live reload of `.slint` files in the browser, such as by serving them in Debug builds,
      so that `dotnet watch` refreshes the page or the app recompiles them.
    - Fonts for the scripts that Inter lacks, such as an app's own font through the `.slint` files, embedded like the images.
    - The download: `wasm-opt` on the link, and `.slint` files compiled at build time, so that the compiler stays out of the app.
    - Paths with spaces, the files of several assemblies in directories of their own, and include paths from Windows builds.
    - WebAssembly AOT compilation of the C# code.
- **20.** `dotnet new` templates, in the package `yurkinh.slint.net.Templates`, with the version of the other packages:
  `slint` for the desktop, `slint-android`, `slint-ios`, and `slint-xplat`, a solution with a project per platform.
  Debug builds turn on `SlintLivePreview` on the desktop, for `dotnet watch`; Android and iOS wait for .NET 11, see item 17.
  Release builds turn on `PublishAot` on the desktop and iOS, in the project, and keep .NET for Android's default AOT.
  The UI lives in `ui/`, and C# that the platforms share in `Shared/`, which each project compiles,
  since each one generates its own classes and packs its own `.slint` files.
  - Phase 1, done: `api/dotnet/Templates/Slint.Templates.csproj`, which writes the package ID and version into each `template.json` when it packs,
    and the desktop template `slint`, with `--style` and `--slint-version`.
    An app from it builds and runs, live preview included, and `dotnet publish -r osx-arm64` builds it with Native AOT.
    The template content has no license headers, since `dotnet new` copies it into the user's project; `REUSE.toml` licenses it as MIT.
  - Phase 2, done: `slint-android`, with `SlintActivity`, and `slint-ios`, with the `Info.plist` for Slint's scene delegate and Native AOT in Release builds.
    Both take `--app-id`, which is `com.companyname.<name>` by default.
    An Android app from preview.9 runs on the Pixel 9 emulator, and an iOS app from a local package with the framework in the simulator.
  - Phase 3, done: `slint-xplat`, a `.slnx` with `<name>.Desktop`, `<name>.Android`, and `<name>.iOS`,
    and a `Directory.Build.props` that gives each one the package, the style, `ui/`, and `Shared/`.
    `--platforms` picks the projects, for a machine without the Android or iOS workload.
    Each template has `--no-restore`, and an `ide.host.json` that shows its options in Visual Studio.
    All three projects run: on the desktop, on the Pixel 9 emulator, and in the iOS simulator.
  - Phase 4, done: `pack` of the publish workflow packs the templates with the README of the other packages, and `publish` pushes them.
    The package tests create an app from each template and build it with the packages:
    `slint` also publishes with Native AOT on each desktop runner, and `slint-ios` starts in a simulator.
    The .NET job of CI only instantiates each template, since it has no packages to build them with.
    The dry run passed every job, Native AOT on the Linux and Windows runners included, and 1.19.0-preview.10 published the templates.
  - Phase 5, done: the README's Quick Start lists the four templates, and its Android and iOS sections start from them.
    The documentation page and the article have them too, and What's New lists them in 1.19.0-preview.10.
  - Windows, on 2026-11-10, with the templates of 1.19.0-preview.13 from nuget.org:
    apps from `slint` and `slint --markup` build without warnings, open their windows, and count clicks,
    and the markup app publishes with Native AOT without `IL` warnings and runs the same.
  - Later: a test project, which needs the testing backend in the packaged library.
- **22.** Desktop apps published as one file, without the `ui/` directory and `slint_dotnet` next to the executable.
  With phase 1, a single-file publish with `IncludeNativeLibrariesForSelfExtract=true` gives one executable,
  and Native AOT gives `MyApp.exe` and `slint_dotnet.dll`, without `ui/`.
  - Phase 1, done: `SlintEmbedFiles`, on by default with `PublishSingleFile`, makes `Slint.targets` embed the `.slint` files,
    the images and fonts that they use, and the bundled translations into the assembly, from the compiler's dependency file,
    as for the browser of item 24, which now takes the same path.
    `GeneratedApi` hands them to the compiler, below a directory that exists only for it,
    and `slint_dotnet_compiler_set_embedded_files` serves them from memory through three hooks of the interpreter:
    the file loader for `.slint` files, the resource URL mapper, which turns each image into a `data:` URL,
    and the resource loader for imported fonts.
    `Compiler.BuildFromPath` compiles an embedded main file from its source, since the interpreter reads the main file from disk.
    - The compiler reads bundled translations only from a directory, so `GeneratedApi` writes the `.po` files below the user's temporary files;
      reading them from memory needs a change to `translations.rs`, whose parser takes contents too.
    - `SourcePath::to_url` gave no URL for a file on any WebAssembly target, so Emscripten's images missed the mapper;
      it now excludes only `target_os = "unknown"`, like the interpreter's web-only code.
    - The todo example runs as one executable from a single-file publish, and with Native AOT as the executable and the library;
      the gallery runs with its images and German translation, on the desktop and in the browser.
    - Live preview still loads the source files.
  - Phase 2, postponed until an app needs it, static linking for Native AOT: `<DirectPInvoke Include="slint_dotnet" />`
    and `<NativeLibrary Include="slint_dotnet.lib" />` link the native library into the executable.
    It needs a `staticlib` build of `api/dotnet/native` for each runtime identifier, with the C runtime that Native AOT links,
    such as `+crt-static` on Windows, and `Slint.targets` adding the items when `PublishAot` is set.
    - Gains: one executable that runs in place, unlike a single-file publish that extracts to a temporary directory;
      no missing, mismatched, or planted `slint_dotnet` library; and one file to sign and ship.
      The direct calls and the saved library load take microseconds, so speed doesn't change.
    - Costs: larger packages, a static build per runtime identifier, and longer links.
      `SLINT_DOTNET_NATIVE_LIBRARY` and swapping in a debug build of the library stop working, and apps without Native AOT gain nothing.
    - Prototype it on Windows first, and measure how much the static libraries add to the package.
- **25.** MVVM: view models drive a `.slint` UI through bindings, without glue code, first of items 25 to 27.
  The bindings use the interfaces of .NET, which [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm) implements,
  so the `Slint` package doesn't depend on the toolkit:
  `INotifyPropertyChanged`, `INotifyCollectionChanged`, `ICommand`, and `INotifyDataErrorInfo`.
  The messenger and dependency injection of the toolkit need nothing from Slint.
  - Phase 1, done: `ComponentInstance.WatchProperty` and `WatchGlobalProperty` call C# after a property changes,
    through a `ChangeTracker` of Slint's core, which runs once per frame.
    `ObservableCollectionModel<T>` follows a list with `INotifyCollectionChanged`, and the items with `INotifyPropertyChanged`,
    and passes the rows that `.slint` code sets, inserts, or removes to the list; Slint has no notification for a move,
    so a move is a removal and an insertion.
    A watch of a live component reads the instance it started with, until it reads again after a reload.
  - Phase 2, done: `ComponentInstance.Bind(viewModel)` returns a `ViewModelBinding<T>`,
    whose `Property`, `Collection`, `Command`, and `ToViewModel` bind members one by one.
    On `PropertyChanged`, from any thread, it reads its getters again on the Slint thread and sets the values that changed,
    so a property computed from others needs no notification of its own.
    `[SlintViewModel(typeof(Component))]` makes the source generator in `api/dotnet/Slint.SourceGenerator`,
    packed in `analyzers/` of the package, generate `component.Bind(viewModel)`, which binds members by their C# names,
    and warns with `SLINT102` and `SLINT103` about members whose types don't fit.
    It reads the Slint names from `[SlintName]`, which `slint-compiler -f csharp` now puts on properties and the `On` methods of callbacks.
    One generator doesn't see what another generates, so it derives the members of `[ObservableProperty]` and `[RelayCommand]`
    from the rules of CommunityToolkit.Mvvm.
    The tests bind a view model of CommunityToolkit.Mvvm both ways, with a command whose `CanExecute` follows a property.
  - Phase 3, done: a bound command refreshes the bindings when it raises `PropertyChanged`,
    so `IsRunning` of an asynchronous command binds as a property, which the generator does for a boolean `save-running`.
    `Errors` binds a string property to the errors of a field from `INotifyDataErrorInfo`, refreshed on `ErrorsChanged`,
    which the generator does for a string `name-error`; `HasErrors` binds by name.
    The test binds an `ObservableValidator` with `[NotifyDataErrorInfo]`, and an asynchronous `[RelayCommand]`.
  - Phase 4, done: `[SlintViewModel]` also takes the class of an exported global, which `slint-compiler -f csharp` marks with `[SlintName]`,
    and its `Bind` calls `BindGlobal`, which reads and writes the global's properties and callbacks.
    `examples/mvvm/dotnet`, in `examples/dotnet.slnx`, binds the view models of [MVVM-Samples](https://github.com/CommunityToolkit/MVVM-Samples)
    to a Slint UI, one global per page, ported with their MIT notice.
    `dotnet new slint --mvvm` adds a `MainViewModel`; CI instantiates it, and the publish workflow builds it with the packages.
- **27.** Faster startup: the build compiles the `.slint` files, as a Rust app's build does, instead of the generated code at startup.
  It's in 1.19.0-preview.12, published on 2026-11-09.
  - Phase 0, done on 2026-11-07, with release builds on an Apple Silicon Mac:
    - Compiling takes 24 ms for the todo example, 41 ms for the printer demo, and 102 ms for the gallery.
      The 180 ms of item 26 for `Button` and `VerticalBox` didn't hold: that page compiles in 17 ms.
    - The first call into `slint-dotnet` takes about 35 ms more, for creating the winit platform, which a Rust app also does.
    - In the gallery, loading the files, the standard widgets included, takes 16% of the time,
      the passes over the inlined tree 51%, and lowering to the item tree 27%.
      So keeping the widgets across compiles would save at most 15 ms, and only on a second compile in a process.
    - `i_slint_compiler::llr::serialize`, which the visual editor uses for previews on microcontrollers,
      writes a compiled unit as bytes, and `CompilationResult::from_compilation_unit` of the interpreter runs it.
      Reading a unit takes 0.5 ms for the todo example, 1 ms for the printer demo, and 3 to 5 ms for the gallery,
      from units of 100, 243, and 818 KB.
  - Phase 1, done: units at build time, for the desktop, see [Generated Code](#generated-code).
    `SlintPrecompile`, on by default on the desktop, makes `Slint.targets` pass `--csharp-unit` and embed the unit.
    - In a release build, `App.Create()` of the gallery takes 17 ms instead of 106 ms; the rest is creating the instance.
    - The printer demo renders its images and fonts from the unit with its `.slint` files deleted,
      while the same app compiling at startup fails to load them.
      On 2026-11-09, screenshots of the gallery and the printer demo, with their `.slint` files moved away, showed the same.
    - The interpreter's `CompilationResult::from_compilation_unit_with_fonts` takes the font files,
      which the unit registers by their paths on the build machine.
    - `slint-dotnet` enables the interpreter's `internal-mcu-interpreter` feature, and the compiler's `serde` feature.
    - A unit fixes the style, from `SlintStyle` or else `fluent`, and `SlintStyle=native` writes no unit.
    - `generator::csharp::bundle` records the Slint version, so a unit of another version compiles instead,
      but two builds of one version can't tell apart a change of the format.
  - Phase 2, done: units on Android, iOS, and in the browser, where `SlintPrecompile` is now on by default too.
    `App.Create()`, or `MainWindow.Create()` of the todo example, in release builds:
    - The gallery in Chrome with the GPU: 165 ms instead of 385 ms; reading the unit takes 22 ms, and the instance 110 ms.
      Headless Chrome with SwiftShader, as in CI, spends 400 to 600 ms creating the WebGL context, so it can't measure this.
    - The todo example on the Pixel 9 emulator: 24 ms instead of 57 ms.
    - The todo example on an iPhone 13: 73 to 95 ms instead of 99 to 133 ms,
      both with the 50 to 70 ms of creating the platform, which is the first call into `slint-dotnet` there.
    - The gallery renders its icons from the unit in the browser, and the browser test steps of CI pass.
    - Android and iOS apps embed the `.slint` files too, for the fallback, which a unit of the same build never takes.
  - Phase 3, done: the test driver runs every case from its unit, see [Test Driver](#test-driver),
    and `GeneratedTests` covers the fallback that compiles at startup.
    The publish workflow checks that the apps built from the packages compile their units,
    and runs the desktop one again without its `.slint` file.

- **26.** UI written in C#, with a shared core and two front ends, in `Slint.Markup`: done on 2026-11-09 in phases 0 to 10,
  on `dotnet_dev` only, for 1.19.0-preview.13, which isn't released yet.
  It has five examples in `examples/dotnet.slnx`: the todo example, three ports of Comet's samples, and a contacts form bound to a view model.
  Slint creates no elements from C# at run time, so the core turns a tree of C# builders into `.slint` source,
  which the interpreter compiles once per page, and C# then sets the page's properties.
  Measured on an Apple Silicon Mac with the release build, see item 27: a page without the standard widgets compiles in 1 ms,
  one with `Button` and `VerticalBox` in 17 ms, the gallery in 102 ms, and an instance of a compiled component takes 0.11 ms.
  - The core, 2.5–3 weeks, from a 3–4 day spike: typed builders, generated from the elements and widgets of the compiler,
    layout helpers, a cache of compiled pages, `.slint` components and raw expressions as escape hatches,
    and hot reload through a .NET metadata update handler.
    - Phase 0, the spike, done on 2026-11-09 in `api/dotnet/Slint.Markup`, with `MarkupTests` and `examples/todo/dotnet-markup`:
      - `Page.Create(tree)` writes the tree as the source of one component, compiles it, and caches the definition by its source.
        A lambda becomes an `in` property of the root, and a handler a callback of the root, which forwards to C#.
        After a handler, or on `Update()`, the page reads the lambdas again and sets the properties that changed.
      - A two-way binding is `<=>` to an `in-out` property, which `WatchProperty` reports back to C#.
        `ForEach<T>` is Slint's `for` over a struct model from `T`'s properties, and `row.Do` gives a handler the row's item;
        `If` is Slint's `if`. So the page compiles once, whatever the data.
      - The todo example in C# renders like the `.slint` one, with nine hand-written builders.
      - Release build, Apple Silicon Mac: compiling a page with `VerticalBox`, `Button`, `CheckBox`, and a `ForEach` takes 16 to 19 ms
        in a warm process, and a page from the cache 0.1 to 0.2 ms.
        The first page of a process takes 80 to 170 ms, with the first call into Slint.
      - Found: `Window` clashes with `Slint.Window` in code that uses both namespaces;
        a page compiles without an edition, so the compiler says so;
        and `\{` in a string starts an interpolation, so only `"` and `\` need escaping.
    - Phase 1, done on 2026-11-09: `slint-compiler -f csharp --csharp-markup` generates the builders,
      and `Slint.Markup.csproj` runs it on `widgets.slint` with `<SlintFile Markup="true" />` of `Slint.targets`.
      - A builder for each built-in element that isn't internal, global, or a non-item, and for each component that the input imports.
        The input imports the standard widgets rather than exporting them, since an exported popup would have to be a top-level component.
      - `Element<TSelf>` gets the properties of every element, such as `Width`, `Opacity`, `Row`, and `Col`.
      - Each property that C# can set has overloads for a value, a lambda, and an `Expr`,
        and an `in-out` one also for a getter and a setter.
        Strings, numbers, lengths, colors, brushes, durations, and angles become literals;
        images and enums become properties that C# sets once, through the enum conversions of the generated code.
      - Each callback without a return value gets `On…` with typed arguments, or without arguments when one has no C# type,
        such as a `PointerEvent`, and an overload for a `RowAction`.
      - Names that clash with the `Slint` namespace get a suffix, such as `WindowElement`, `ImageElement`, and `StyledTextElement`,
        and a test checks that no type of `Slint.Markup` clashes.
      - The documentation comments of the built-in elements become the summaries.
      - The todo example uses the generated builders, with its layout fixed through `Alignment` and `HorizontalStretch`.
    - Phase 2, done on 2026-11-09:
      - `slint_dotnet_compiler_build_unit` compiles a page into a unit with `csharp::unit::compile` of item 27,
        so `slint-dotnet` enables the compiler's `csharp` feature.
        `Page` keeps the units in `Page.CacheDirectory`, by default `Slint/markup` in the local application data,
        named by a hash of the Slint version, the style, and the source, and keeps the newest 256.
        A file that isn't a unit of this version is compiled again; one that can't be read or written means compiling.
        `Page.Origin` tells whether a page compiled, read the cache directory, or reused a page of the process.
      - Release build, Apple Silicon Mac: reading a page from the cache directory takes 0.2 to 0.5 ms instead of 17 to 19 ms.
        The first page of a process takes 70 to 90 ms instead of 80 to 170 ms;
        the rest is the first call into Slint, which a `.slint` app pays too.
      - Pages compile with the current edition, so the compiler no longer reports that none is set.
      - `Page.Create(Func<Element>)` keeps the function, and a `MetadataUpdateHandler` calls `Rebuild` on the Slint thread after a hot reload.
        With the same source, the page takes the new lambdas and handlers; with another, it creates a new instance,
        which takes the place, position, and size of the visible window.
        With `dotnet watch`, a changed title of the todo example replaced the window, and a changed text kept it, with the C# state.
      - `Path` and `File` of `System.IO` clash too, through implicit usings, so the builder is `PathElement`,
        and the test checks the implicitly imported namespaces.
      - Disposing a page hides its window.
      - Not done: documentation comments for the properties of the widgets.
        The widgets have none in their `.slint` files; their documentation is in the pages of the website.
    - Phase 3, done on 2026-11-09:
      - `<SlintFile Include="ui/card.slint" Markup="true" />` in an application generates builders for the components that the file exports,
        with `--csharp-markup`, while `Slint.Markup` uses `Markup="builtins"`, which adds `--csharp-markup-builtins`.
        The compiler keeps every export, with `ComponentSelection::AllExported`, so it doesn't warn about components that aren't windows.
        It still turns them into windows, so a builder takes its members from the base that the source names and the component's own declarations.
      - A page imports the components and enums of such a file from its copy in the output directory, through `Element.ApplicationFile`.
        The name of a cached page includes the size and time of the `.slint` files around the files it imports, so a change of them compiles again.
      - The enums of the file are generated next to the builders, which register them in a static constructor;
        the built-in enums are the ones of `Slint.Markup`.
      - `GridRow` is the `Row` of a `GridLayout`; `Row` and `Col` of every element place a child anywhere.
      - The items of `ForEach` may have records as properties, which become nested structs, and colors, durations, images, and enums;
        `row.Get(t => t.Owner.Home.City)` reads a nested field.
      - `row.Bind(t => t.Done, (item, value) => ...)` binds an `in-out` property to a field of the row,
        and a `changed` handler passes the user's change to C#.
        A click on a check box of a row, with the testing backend, sets the item's field.
      - Limits: a component file works from the output directory only, not with `SlintEmbedFiles`, so not on Android, iOS, or in the browser yet;
        an enum of an application's file can't be a field of a `ForEach` item, since the page doesn't know the file to import it from;
        and the same `.slint` file can't have both `Markup="true"` and the usual generated classes.
  - The front end like [Comet](https://github.com/dotnet/maui-labs/tree/main/src/Comet), 2–3 weeks:
    `Component<TState>`, `Render()`, lambdas in the constructors of controls, `SetState`, `Signal<T>`, and `SignalList<T>`.
    A lambda becomes a property, which C# updates after `SetState`.
    `If` and `ForEach` compile to Slint's `if` and `for`, so a page compiles once,
    while a C# condition in `Render()` recompiles through the cache, with a warning in Debug builds.
    Comet itself depends on MAUI's handlers, so only its API is a model.
    - Phase 4, done on 2026-11-09, in `Slint.Markup`:
      - `Component` has an abstract `Render()`, and creates its `Page` on first use.
        After a handler of the page, and after a change of a `Signal<T>` or `SignalList<T>` field, which it finds by reflection like Comet's `State<T>`,
        it calls `Render()` again through `Page.Rebuild`.
        A tree with the same source only sets the values that changed; the changes of one handler render once.
      - `Component<TState>` has `State` and `SetState`, with an action or a new state.
      - A changed structure compiles another source, and the Debug build of an application writes a warning that points to `If` and `ForEach`.
      - Slint asserts that no callback gets a new handler while it runs, so a page sets each callback once per instance,
        and its handler looks up the C# handler of the current tree.
      - The generator adds Comet's constructors, such as `new Button("Add", () => count.Value++)`, to builders with `text` and `clicked`,
        and `row.Item` refers to an item without fields, such as a string.
      - `examples/todo/dotnet-markup` is a `Component` with a `SignalList<Todo>` and a `Signal<string>`.
    - Phase 5, done on 2026-11-09:
      - `Slint.Markup` packs as `<package ID>.Markup`, which depends on the `Slint` package with its build files,
        so an app that references only it gets `Slint.targets` too.
        The pack job generates the builders with the Linux `slint-compiler` of the artifacts.
      - `IsAotCompatible` is on: `Component` declares the fields that it reads, `ForEach<T>` the properties of `T`,
        and the nested records of items are read with a justified suppression, since their struct type and values come from the same properties.
        Signals are the fields of the component's class, and the inherited ones that aren't private.
      - The todo example published with Native AOT renders, with its rows and signals.
      - The publish workflow builds an app from the package with a `Markup="true"` file, clicks it through `Invoke`,
        and runs it again published with Native AOT; the same steps passed locally with packages packed for macOS.
      - `dotnet new slint --markup` writes the window as a component in `Program.cs`, without `ui/`,
        with `Page.Style` for `--style`; the app from local packages ran published with Native AOT.
      - The README has a section "UI Written in C#", the package its own README, and What's New an entry for preview 13.
      - Not done: the samples of Comet ported, which move to phase 6.
    - Phase 6, done on 2026-11-09:
      - `Element.Add(Component)` puts a component inside the tree of another, such as a field of the parent, which keeps its state.
        The page of the outer component renders it inline, and the signals and `SetState` of the inner one render that page again.
        A component in a tree that no component renders throws, and a hot reload renders the inner components too.
        Inlining replaced the plan's `.slint` component per inner component: a page compiles once either way.
      - `Element.ApplicationFile` resolves against `GeneratedApi.BaseDirectory`, and pages read the files that the assemblies embed,
        so component files work with `SlintEmbedFiles`, which Android, iOS, and the browser use.
        A desktop app with `SlintEmbedFiles` and no `.slint` file in its output imports them; the devices aren't tried yet.
        With embedded files, the cache key has the build of the application instead of the times of the files.
      - `examples/digits/dotnet-markup` ports the Digits game of Comet, in `examples/dotnet.slnx`, so CI builds and smoke-tests it.
        Playing it through its callbacks wins, undoes, shows the error of an invalid division, and lists the operations,
        all with one compiled source.
      - What the port showed:
        - Comet renders the tree from the state with C# conditions and loops, which here would compile a page per state;
          the port keeps the tree fixed, with a tile per place of the board, lambdas for the values, and `If` for the tabs and messages.
        - The style's `Button` has no background or text color, so the tiles and keys are a `Rectangle` with a `Text` and a `TouchArea`;
          a builder for such a clickable shape would save that.
        - Slint has no margin, so spacing and padding go on the layouts.
        - The fonts that Slint embeds have no undo arrow, where Comet shows an image.
    - Phase 7, done on 2026-11-09:
      - A signal registers with the component that reads it while it renders, or while its page reads the lambdas,
        so signals in state that components share work, like Comet's `[State]`, and `Component` needs no reflection.
        `SignalList<T>` is a list of its own whose reads register too; a disposed component stops following them.
      - `Navigation` is a component with a stack of pages, which a page reaches through `Component.Navigation`:
        `Push` and `Pop` render the window again, without the warning about another structure.
        Each combination of pages compiles once, and the page replaces the window, at its place and size.
      - `Tab` is the child of a `TabWidget`, and `[string]` properties, such as the model of a `ComboBox`, take a list of strings.
      - A two-way binding keeps the value of the UI in the type that C# sets, since Slint returns numbers as doubles,
        so the next update doesn't set it again.
      - `examples/tasks/dotnet-markup` ports the task app of Comet: tabs, a stack for the tasks, a list with search and filters,
        forms with `ComboBox`, statistics, and settings.
        Driven through its callbacks, it opens, edits, and saves a task, toggles one, adds one after the error of an empty title,
        filters by category, and clears the completed ones, with three compiled sources and no warning.
      - What the port showed:
        - The items of a `ForEach` can't have a C# enum or a `DateTime`, so the list maps the tasks to rows of strings, colors, and numbers.
        - Comet's `TaskItem` changes in place, which a `SignalList` doesn't see, so it's a record that the state replaces.
        - The sample's colors are for a light theme, so the port sets `Page.Style = "fluent-light"`.
        - A new window per page loses what the window shows that C# doesn't bind, such as the scrolling of a list.
          Slint's `ComponentContainer` could swap the page inside the window instead, once it's no longer experimental.
    - Phase 8, done on 2026-11-09:
      - `Computed<T>`, like Comet's, computes a value from signals, again after a change of one that it read,
        and a component that reads it renders again then; a component and a `Computed<T>` are both observers of the reads.
      - The changes of signals from other threads render a component once, on the Slint thread.
      - `RadioGroup` is in `widgets.slint`; `RadioButton` is its child, and a selection comes to C# through `OnSelected`,
        since the built-in `RadioGroup` has no `current-index`.
        A click on an option with the testing backend selects it.
      - `row.Do` also has a handler with the row's index, such as to remove a row from a list with equal items.
      - `examples/controls-gallery/dotnet-markup` ports eight pages of Comet's controls gallery: the controls, the pickers,
        and the six pages about state, behind a sidebar, in `examples/dotnet.slnx`.
        Each page sits under an `If`, so the gallery compiles once, and every page keeps its state;
        only the push of the child page of the state preservation page compiles another source.
        Driven through its callbacks, every page behaves as in Comet, and the window renders once for a handler.
      - What the port showed:
        - A gradient button is a `Rectangle` with an `@linear-gradient` expression, a `Text`, and a `TouchArea`,
          since the style's `Button` has no background; the pages of Comet's helpers style many controls that way.
        - Slint's date and time pickers are popups, which open with `show()` on their id;
          `Slint.Markup` has neither element ids nor `.slint` code in handlers, so the port leaves them out.
        - The other 23 pages are about MAUI's platform APIs, such as maps, the battery, and the clipboard, or MAUI's own pages,
          and the remaining samples of Comet show nothing new for the core.
    - Phase 9, done on 2026-11-09:
      - `.Id(name)` names an element, and every callback has an `On…(Expr)` overload with `.slint` statements,
        which name the arguments as the widget declares them, or `a0`, `a1`.
        A callback with several handlers, such as C# and then `picker.close()`, runs them in order.
        A click with the testing backend on a button with `popup.show()` shows the popup.
      - Struct types, such as `Date` and `Time`, are `Slint.Struct` in C#, imported from the standard widgets or the application's file;
        a callback with arguments also has an overload without them.
      - `Clickable` is a `Rectangle` with a centered `Text` and a `TouchArea`, which darkens on hover and press through `parent.pressed`,
        without ids, so its source stays the same.
        The tiles, keys, and tabs of Digits, the filter pills of the task app, and the gradient button of the gallery use it,
        and their checks pass as before.
      - The gallery's Pickers page has Slint's `DatePickerPopup` and `TimePickerPopup`, opened by buttons with `show()`.
      - Found: Slint rejects a component that inherits `PopupWindow`, such as `DatePickerPopup` or one of the application,
        inside an `if` or a `for`, with "PopupWindow cannot be directly repeated or conditional", while a plain `PopupWindow` works there.
        `lower_popups` reports a popup that is the root of its component, which such a component's popup is.
        `Component.Popups()` works around it: the page puts the popups of its components at its root, where the tree reaches them by id.
        Reported upstream as [#14856](https://github.com/slint-ui/slint/issues/14856).
    - Phase 10, done on 2026-11-09: the front end like CommunityToolkit.Maui.Markup, below.
  - The front end like [CommunityToolkit.Maui.Markup](https://github.com/CommunityToolkit/Maui.Markup), done on 2026-11-09 as phase 10,
    with its own notifications rather than the `ViewModelBinding` of item 25, since the page reads the lambdas:
    - The generator writes a descriptor for each property, such as `LineEdit.TextProperty`,
      and `BindCommand` for the builders with `clicked`, which binds `enabled` when they have it.
    - `.BindingContext(vm)` sets the view model of an element and its descendants, which the writer passes down;
      `.Bind(property, (Vm vm) => …)` binds one way, and with a setter both ways; a binding without a context throws.
    - The page follows `PropertyChanged` and `ErrorsChanged` of the contexts, `CanExecuteChanged` and `PropertyChanged` of the commands,
      such as `IsRunning`, and `CollectionChanged` and `PropertyChanged` of the lists of `ForEach` and their items,
      and updates once for the notifications of other threads.
    - `Column`, `ColumnSpan`, and `RowSpan` are aliases of Slint's `col`, `colspan`, and `rowspan`.
    - `examples/contacts/dotnet-markup` binds a view model of CommunityToolkit.Mvvm: a form with validation, a search,
      a list with removal, and an asynchronous refresh with a spinner.
      Driven through its callbacks, its errors, `CanExecute`, list, search, and `IsRunning` follow the view model.
    - Found: an enum value, such as an alignment, becomes a property that C# sets, which keeps the source the same,
      but adds a property per value.
  - Not classic MVU, such as MauiReactor's: a `Render()` that runs on every change would recompile whenever the structure changes,
    and lose the focus, scrolling, and animations of the UI.
  - Windows, on 2026-11-10: the five examples open their windows and look as on macOS,
    and the gallery's Pickers page opens the date and time pickers, which set the page's labels.
    The todo example publishes with Native AOT without `IL` warnings, a 3 MB executable, and opens its window.
    Found and fixed: the examples had no `[STAThread]`, see item 28;
    and the gallery formatted times with `hh:mm tt`, which shows 22:09 as 10:09 in `uk-UA`, so it uses the culture's `t` and `T`.

Next:

- **10.** A C# tab in the pages of the documentation website that have a Python tab, and in `live-preview.mdx`,
  once the bindings are part of a Slint release.
  The tutorial needs its C# code next to the other languages in `docs/astro/src/content/code/`.
  Until then, a community page on the fork's `gh-pages` branch, at <https://yurkinh.github.io/slint/>,
  extends the README with deployment, troubleshooting, and samples, and has sections for iOS and for charts with Microcharts.
  It also hosts the article "Slint ♥ .NET", at <https://yurkinh.github.io/slint/slint-loves-dotnet/>,
  a tour of the bindings up to preview.10, which the documentation's overview links to,
  and "Slint ♥ .NET, Part 2", at <https://yurkinh.github.io/slint/slint-loves-dotnet-2/>, with only what's new since: the browser and DrawnUI.
  The page has a Web section from preview.11, and View Models, `SlintEmbedFiles`, and `SlintPrecompile` from preview.12.
  Part 2, now covering preview.11 and preview.12, waits for approval on the local branch `slint-loves-dotnet-2-draft`.
  It says it isn't affiliated with SixtyFPS, links to `docs.slint.dev` for the language, and doesn't use the Slint logo.
  The branch shares no history with `dotnet_bindings`, so it stays out of the upstream pull request.
- **17.** Platforms beyond the desktop: packages for Android and iOS, and the `linuxkms` backend on embedded Linux,
  which works in a virtual machine and waits for a test on real hardware.
  The packages ship the native library for macOS, Linux, and Windows, and for Android from 1.19.0-preview.7.
  Both mobile platforms follow the C++ API, where Slint owns the entry point and calls the application's code,
  so neither needs Native AOT or .NET 11.
  - Android works in preview, see [Android](#android): `SlintActivity`, generated code with `.slint` assets,
    the libraries in the package, `examples/todo/dotnet-android`, and an emulator test in CI.
    Published in 1.19.0-preview.7, and tested on a Motorola edge 60 neo.
    - Published in 1.19.0-preview.8: Android's activity events, such as saving and restoring state, like `init_with_event_listener` in Rust.
      Android ends the process of an app in the background when it needs memory,
      and starts a new one with the state the app saved when the user returns,
      and `SlintActivity` also ends the process when Android destroys the activity.
      `android_main` installs the platform with an event listener, which calls back into C# on the Slint thread:
      `SlintSaveState` returns the bytes to keep, `SlintRestoreState` gets them back once per process,
      and `SlintPause`, `SlintResume`, and `SlintLowMemory` report the other events.
      The bytes go through a buffer that C# fills with `slint_dotnet_android_state_set`, so that neither side frees the other's memory.
      `examples/todo/dotnet-android` keeps its list this way, like the Rust version.
    - C# hot reload works in the Android emulator, the iOS simulator, and on an iPhone with .NET 11, whose `dotnet watch` has a transport for mobile,
      see [phase 4 of the migration](dotnet-net11-migration.md#phase-4-hot-reload-on-android-and-ios) of item 29.
      With .NET 10, `dotnet watch` deploys and starts an app, but its Hot Reload agent never connects back,
      for a plain `dotnet new android` app as much as for a Slint one, so C# changes don't apply.
      Live reload of `.slint` files would need the changed files on the device, since the app loads them from its files directory;
      until then, `Slint.targets` ignores `SlintLivePreview` on Android, with the warning `SLINT002`,
      instead of generating code that loads the files from the build machine's paths.
  - iOS next, in about three to four weeks to a preview, through the winit backend and Skia on Metal, like Rust and C++.
    Like a C++ `main`, the C# `Main` creates components and calls `Run`, where winit calls `UIApplicationMain` and never returns,
    instead of `UIApplication.Main` with a C# app delegate.
    The app's `Info.plist` names Slint's `SlintWindowSceneDelegate` in its scene manifest, which iOS 27 requires.
    `slint-dotnet` builds as a dynamic framework in an `.xcframework`, which the package embeds with a `NativeReference`;
    a static library, as Slint's C++ build makes, worked too, but was too large for a NuGet package.
    An app bundle has files, so the `.slint` files can be bundle resources, without extracting them.
    - Phase 0, a prototype, worked: the C# `Main` starts UIKit through `Run`, P/Invoke finds the native library,
      and a window and its callbacks work in the simulator.
    - Phase 1, done, see [iOS](#ios): `scripts/build_dotnet_ios.sh`, the framework `NativeReference` and the bundle resources in `Slint.targets`,
      and the resolver for the framework; `Slint.dll` needs no `net10.0-ios` build.
    - Phase 2, done: `examples/todo/dotnet-ios` and `examples/lols/dotnet-ios`, documentation, and a simulator test in CI.
    - Phase 3, done: the `.xcframework` in `ios/` of the package, built by `build_ios` in the publish workflow,
      and tested by `test_ios_package`, which builds an app from the packages and starts it in a simulator.
      A package with it worked locally, and the first dry run of the publish workflow built and packed it.
      That dry run also caught a bug in `Slint.targets`, which failed every desktop build from the packages, now fixed,
      and a second dry run passed every job.
      Published in 1.19.0-preview.10, with the templates of item 20.
    - Phase 4, done, retested on 2026-11-07 with 1.20.0:
      - On an iPhone 13 with iOS, signed by a free personal team, Release builds of the todo example and lols work.
        lols reaches 202,000 to 210,000 LOL/s in canvas mode and 880 LOL/s in elements mode, like the Motorola edge 60 neo.
      - On the iPhone, the todo example takes text from the on-screen keyboard, keeps its list across the background,
        and follows rotation; an app from `dotnet new slint-ios` with the preview.11 packages of nuget.org starts.
      - Apps on Android and iOS lacked the images of their `.slint` files, such as the todo example's window icon,
        since only the `.slint` files went into the APK or the bundle.
        `SlintEmbedFiles` is now on by default there, and the assembly embeds the images too.
      - The OpenGL samples run without their OpenGL content on iOS, as designed: Slint renders with Skia through WGPU on Metal,
        and its rendering notifier offers no OpenGL there. The plotter, which draws 3D in C#, works.
      - The app lifecycle needs no bindings: UIKit's notifications, which .NET for iOS offers in C#, arrive on the main thread,
        which is the Slint thread. `examples/todo/dotnet-ios` writes its list to a file when the app enters the background,
        and reads it at startup, with `TodoState`, which the Android version now shares.
      - Native AOT works on the iPhone, with `PublishAot` in the app's project and `dotnet publish -r ios-arm64`:
        the app has no Mono runtime or assemblies, only its executable and the framework.
        The iOS SDK takes `PublishAot` only when publishing for a device, and as `-p:`, it would also reach `Slint.csproj`.
    - Later, postponed until .NET 11, like on Android: Hot Reload on iOS.
      `dotnet watch` needs `--device` with more than one simulator booted,
      and the iOS SDK refuses it unless Mono's interpreter is on, with `UseInterpreter` in the project,
      since iOS allows no JIT; `.slint` live reload would also need the changed files in the app's container.
    - Later, postponed: drawing with Metal from C#. Slint's notifier hands over Rust `wgpu` objects, and only behind an unstable feature,
      so it would need the `MTLDevice` and command queue under WGPU as raw pointers, which the `Metal` API of .NET for iOS could use,
      and a way to show a Metal texture in an `Image`, both new work in Slint.
  - `linuxkms` works on an arm64 Kali Linux VM in UTM on macOS, with its `virtio-gpu` display and virgl,
    for samples published from the 1.19.0-preview.9 package for `linux-arm64`, run as root on the console:
    - The software renderer runs all the tested samples, including the Gallery, the printer demo, and lols,
      and libinput delivers keys and clicks: a virtual keyboard from `/dev/uinput` adds a todo.
    - The OpenGL renderers failed at the first frame, because `GbmDisplay` named a modifier to a driver
      without `DRM_CAP_ADDFB2_MODIFIERS`. It now checks the capability, like `GbmDmabufDisplay`,
      and Skia, FemtoVG, and both OpenGL samples render; that change is upstream as #14565, see item 14.
    - Building `slint-dotnet` without the `live-preview` feature failed, since `is_window` needs the interpreter's `internal` feature,
      which `Cargo.toml` now enables directly.
    - The Linux .NET job of CI loads `vkms`, the kernel's virtual display driver, and starts the todo example
      on `linuxkms-software` as root, failing on an error or when no frame was rendered.
      A probe on GitHub's runners rendered it at 60 frames per second on Ubuntu 22.04 and 24.04,
      and a `kmsgrab` screenshot of the `vkms` display showed the UI.
      Ubuntu 22.04 has `vkms` in `linux-modules-extra`, which the step installs, and 24.04 has it already.
      The runners also have a Hyper-V display; `linuxkms` takes the first card with a connected output, which is `vkms`'s `card0`.
      The step passed its first run in the job itself.
    - On a Raspberry Pi 3 Model B, 2026-12-04, with [its checklist](dotnet-raspberry-pi-testing.md):
      the 64-bit Raspberry Pi OS on Debian 13, the official 7" touchscreen at 800x480,
      and apps published on the Mac from the 1.19.0-preview.13 package for `linux-arm64`.
      - The GPU is VC4, with OpenGL ES 2.0 through GBM. The software renderer, FemtoVG, and Skia all start and draw correctly,
        and `linuxkms` picks Skia. The power supply first reported under-voltage, which a stronger one fixed.
      - Touch works on all three renderers: taps, scrolling, sliders, combo boxes, the virtual keyboard example,
        and panning, pinching, and rotating the Mapsui map. `SLINT_KMS_ROTATION` at 90, 180, and 270 turns the UI, and taps follow.
      - Frames per second at full speed, software, FemtoVG, and Skia: the printer demo 48, 59, and 60;
        home automation 37, 60, and 60; the energy monitor 11, 60, and 60; the Gallery 60 on all three.
        The display's 60 Hz caps the rest, so the GPU renderers are the right choice on a Pi 3.
      - lols, canvas mode: 122,000, 116,000, and 72,000 LOL/s; elements mode: 907, 857, and 828 LOL/s, bound by the producer's sleeps.
      - Every run warns that it can't open `/dev/tty0`, since the user isn't in the `tty` group; nothing looked wrong.
      - The energy monitor showed no logo: its unit held the logo as a `file://` URL of the build machine,
        since the image didn't exist when the unit compiled, and the package didn't compile it again when it did.
        The repository already compiles it again, since 9969f777bd, and the unit now fails on an image it can't read.
      - From the start of the process to the todo example's first frame, with the files in the page cache,
        on Skia and on the software renderer: JIT 1.7 and 1.15 s, ReadyToRun 1.5 and 1.0 s,
        and with the `.slint` files compiled at startup, `SlintPrecompile=false`, 2.15 and 1.7 s.
        The first run after copying took 3.4 s with JIT and 4.5 s with ReadyToRun, whose files are larger.
        Resident memory: 141 MB on Skia and 67 MB on the software renderer, and 19 MB more without a precompiled unit.
      - The library's tests on arm64, from 4e00aa578b: 140 pass, and the one for Windows skips, in 19 s.
        The native library came from a Debian 13 VM in Lima, which has the Pi's glibc 2.41, with the default features and `testing`.
      - Native AOT, published in the VM: the todo example reaches its first frame in 1.05 s on Skia and 0.59 s on the software renderer,
        against 1.65 and 1.15 s with JIT in the same session, with 115 and 41 MB resident, against 141 and 67 MB.
        Its first run after copying took 1.9 s; the executable is 2.8 MB, next to the native library.
        The todo example of `Slint.Markup`, from 4e00aa578b, publishes without `IL` warnings, and adds and checks todos on the touchscreen.
      - On the desktop, labwc on Wayland, the todo example runs on winit, which picks Skia,
        and on FemtoVG and the software renderer: the window resizes, and touch works like a mouse.
        Stopping the desktop ends the app with an unhandled `SlintException` from the winit event loop.
        From the console afterwards, `linuxkms` takes the display again.
      - Not done yet: a kiosk service.
- **21.** Microcharts for Slint: `Microcharts.Slint` in `examples/microcharts`, MIT licensed, and the package `Slint.Microcharts`,
  which depends on the published `Microcharts.Core`.
  Microcharts takes no new UI frameworks, so it closed [the pull request](https://github.com/microcharts-dotnet/Microcharts/pull/388) on 2026-11-12,
  and the fork maintains the package itself.
  Phases 0 to 2 happened in a branch of yurkinh/Microcharts, which is gone; their paths below are from there.
  - What there is: `Microcharts.Core`, about 4,300 lines, draws eight chart types onto an `SKCanvas` with SkiaSharp,
    through `Chart.Draw(canvas, width, height)`:
    bar, line, point, donut, pie, radar, radial gauge, and half radial gauge, and legacy versions of the first three.
    Each platform view, about 80 lines, is a Skia canvas view that calls `Draw`, and redraws on the chart's `Invalidated` event.
    `AnimationProgress` drives the entrance animation, stepped by an `ITimer` that `Microcharts.Timer.Create` makes.
  - The port keeps that drawing: `Microcharts.Slint` draws a chart into an `SKBitmap` at the view's size in physical pixels,
    and hands the pixels to a Slint `Image` with `Image.FromPremultipliedRgba8`.
    Slint draws no chart itself, so the charts look the same as on MAUI, on every platform and renderer that Slint has,
    including `linuxkms` with the software renderer.
    The cost is a CPU draw and a copy per frame, which matters only while a chart animates.
  - Not chosen, for now: charts in `.slint` with `Path` and repeaters, drawn by Slint's renderer without SkiaSharp.
    They'd follow Slint's styles and live preview, and leave out SkiaSharp's native library, about 10 MB per platform,
    but would rewrite every chart type and its text measurement.
  - Phase 0, done: a prototype on macOS with one bar chart, drawn by SkiaSharp into an `Image`, animated, and resized with the window.
    - A `net10.0` app that references `Microcharts.Core` gets no MAUI package or assembly, despite `UseMaui` in its project,
      and runs on the desktop; the app gets SkiaSharp's native library, 15 MB on macOS.
    - The chart draws at the view's size in physical pixels, with the canvas scaled by the window's scale factor,
      so its sizes, which are in pixels, scale like the rest of the UI. At 2x, the labels are sharp.
    - At 1920 by 934 pixels and 2x, a frame takes 1.4 ms to draw and copy on average, and 12 ms for the first one;
      the animation of 1.5 s has about 45 frames. `Microcharts.Timer.Create` makes a timer on Slint's `Timer`.
    - Skia draws premultiplied pixels, and `FromRgba8` takes straight alpha.
      With an opaque background, the default, the two are the same.
      With a transparent one, the light tops of the bars came out much darker, such as 5, 13, 17 instead of 40, 104, 135 at alpha 32.
      Converting with Skia's `ReadPixels` fixes it, at 3 ms more per frame.
      Instead, Slint.NET now has `Image.FromPremultipliedRgba8`, in 1.19.0-preview.10, on Slint's `RGBA8Premultiplied` buffers,
      which Skia, FemtoVG, and the software renderer each draw; the prototype ran with each of them.
  - Phase 1, done: `Sources/Microcharts.Slint`, for `net10.0`, `net10.0-android`, and `net10.0-ios`, like `Microcharts.Core`,
    so that an Android app gets the Android build of Slint, with `SlintActivity`.
    - `ChartRenderer` draws a chart into images at an element's size, again when the chart invalidates or the size changes.
      A size change draws on a timer of zero, once the callback returns,
      since drawing in it replaced the row of a repeater while Slint was still creating it.
    - `SlintTimer` steps the animations on the Slint thread; `SlintTimer.Install` comes before the charts, which animate when they get entries.
    - `chart-view.slint` has a `ChartView`, an `Image` that reports its size.
      The C# side has no `.slint` file, so the library needs no `.slint` resources on Android and iOS.
    - `SlintReference.targets` references `yurkinh.slint.net` 1.19.0-preview.10, or a Slint checkout with `-p:SlintRepository=<path>`.
    - `Microcharts.Core` builds without `UseMaui`, which gave its assemblies MAUI's XAML namespace attributes.
      Mono decodes those when it loads the assembly, so an Android app without MAUI aborted at startup,
      with the published `Microcharts.Core` too; it uses no MAUI API, and `Microcharts.Maui` still builds.
  - Phase 2, done: `Sources/Microcharts.Samples.Slint`, the charts of `Data.CreateQuickstart`, in a desktop, an Android, and an iOS project,
    which share the UI and `Gallery.cs`. It runs on macOS, the Pixel 9 emulator, and the iPhone simulator,
    where SkiaSharp's framework and Slint's framework sit side by side without a conflict.
    The fork's README has a Slint section with the code and screenshots.
  - Phase 3, done on 2026-12-23: the code moved to `examples/microcharts`, with a gallery for the desktop, Android, and iOS,
    and tests on the testing backend. The publish workflow packs it like the Mapsui control, and runs an app with the package.
    - `ChartView` is imported with `import { ChartView } from "@microcharts"`.
      It reports its size from a timer, since `init` runs before the app can set the callback,
      so a view with a fixed size stayed empty.
    - The published `Microcharts.Core` 3.1.0-preview.5 has .NET 11 builds,
      and an Android app without MAUI starts with it on CoreCLR, unlike on Mono.
    - The packages of Mapsui and Microcharts have no Android build and work in one Android app, with one SkiaSharp.
    - On Linux, SkiaSharp's library without dependencies draws text with the system's fonts, checked on Debian 13.
    - The gallery runs on macOS, in the Pixel 9 emulator, in the iPhone simulator, and with Native AOT on an iPhone 13,
      where the app has both SkiaSharp's framework and Slint's, 32 MB in all.
      On the iPhone, all eight charts, their replay, and rotation were checked by hand on 2026-12-23.
      .NET for iOS 27.2 refuses Xcode 27.3; with `-p:ValidateXcodeVersion=false`, both iOS builds work.
  - Risk: on embedded Linux, the labels need a font on the system.
- **23.** DrawnUI for Slint, in the branch [`slint`](https://github.com/yurkinh/DrawnUi.Maui/tree/slint) of the fork yurkinh/DrawnUi.Maui, MIT licensed:
  `DrawnUi.Slint`, a host for DrawnUI next to its MAUI, Blazor, OpenTK, and WPF hosts, for a pull request to DrawnUI.
  DrawnUI is a UI framework drawn with SkiaSharp; a host gives its `Canvas` a surface, input, a UI thread, and frames.
  - Phase 0 and 1, done: `SlintCanvasHost` runs a canvas in a `DrawnUiView` of `drawnui.slint`, on a raster surface,
    with several views per window, the mouse, the wheel, and the keyboard, and DrawnUI's main thread on the Slint thread.
  - Phase 2, done: the GPU path, opt-in with `SlintCanvasHost.UseGpu`, draws on the OpenGL context of Slint's FemtoVG renderer.
    Slint's Skia renderer keeps its own Skia state of the context, which a second Skia on that context breaks.
  - Phase 3, done: touch, a hidden `TextInput` for on-screen keyboards, and the sample on Android and iOS.
    Still to check by hand: the on-screen keyboard's text reaching a DrawnUI editor on Android.
    Not done: a `linuxkms` run.
  - Phase 4, done: the `DrawnUi.Slint` package, whose build files make `drawnui.slint` importable and copy it to the output;
    `DrawnUi.Slint.Game`; `SlintGallery`, with the OpenTK Hello app's pages, compiled unchanged, next to a Slint sidebar;
    and `SlintPong`, DrawnUI's shared Pong in a whole window.
  - Next: the pull request to [DrawnUi/DrawnUi.Net](https://github.com/DrawnUi/DrawnUi.Net),
    so DrawnUI publishes the packages with its other hosts, depending on `yurkinh.slint.net` until Slint.NET has an official package ID.
  - Limits: one pointer per view, so no pinch or rotation; inside a view, screen readers see one image.
- **28.** Mapsui for Slint: `Mapsui.UI.Slint`, a map control for Slint.NET next to Mapsui's controls for MAUI, Avalonia, WPF, WinUI, Uno, Eto,
  Windows Forms, Blazor, Android, iOS, and the browser, MIT licensed, about 5 weeks.
  Status: phases 0 to 5 done on 2026-11-10, on macOS, Android, iOS, and the browser, and checked on Windows the same day;
  decided on 2026-12-23: the fork maintains the control and its package itself.
  [Mapsui](https://github.com/Mapsui/Mapsui) is a map component for .NET that draws with SkiaSharp,
  with tiles from OpenStreetMap and other servers, vector layers, styles, widgets, and NetTopologySuite geometries.
  - What there is, at 4bed0e7 of 2026-11-09, the 5.0 betas:
    - `Mapsui`, `Mapsui.Rendering.Skia`, and `Mapsui.Tiling` target `net8.0` and `net9.0`, need no UI framework,
      use SkiaSharp 3.119.4, and are AOT compatible; version 5.0.0-beta.8 is on nuget.org.
    - Each platform's `MapControl` imports the shared project `Mapsui.UI.Shared`:
      `MapControl.cs`, 602 lines with `#if` per platform, and `RenderController.cs`, 243 lines.
      The platform part is 167 lines for Eto, the smallest, and 300 for Avalonia.
    - A platform supplies a canvas, `InvalidateCanvas` on its UI thread, the size, the pixel density, the pointer, the wheel,
      the Shift key, the cursor, and opening a link.
      `RenderController` asks for a redraw at most every 8 ms, and `ManipulationTracker` turns pointers into pan, zoom, and rotation.
    - `global.json` pins the .NET 9 SDK, 9.0.305, while Slint.NET needs .NET 10, so a Slint project can't build in Mapsui's repository as it is.
      Mapsui's contributors keep a plan per pull request in `plans/`, and agents follow `.agents/`.
  - The control draws the map with SkiaSharp into a raster surface and shows it with `Image.FromPremultipliedRgba8`,
    which DrawnUI's host of item 23 does, and which works with every Slint renderer, `linuxkms` included.
    Its OpenGL path is for later, if panning a full-screen map is too slow.
  - Slint's side, `mapsui.slint`, follows DrawnUI's: a `MapsuiView` with a `view-id`, an `Image`, a `TouchArea`,
    a `ScaleRotateGestureHandler` for pinch and rotation, and a `FocusScope`, and a `MapsuiHost` global with callbacks for the size and the input.
    C# attaches a control to a view: `using var map = SlintMapControl.Attach(window.Instance, viewId: 0);`.
    With `Markup="true"`, `mapsui.slint` also gives `Slint.Markup` a `MapsuiView` builder of item 26.
  - Decision before phase 1, which needs the user and Mapsui's maintainers:
    - The control as a project of Mapsui, in a fork's branch `slint`, which needs Mapsui to build it with the .NET 10 SDK,
      or the package `Mapsui.Slint` in a repository of its own, which depends on Mapsui's packages and copies the shared project, as phase 0 does.
    - Recommended: ask Mapsui's maintainers in an issue after phase 0, with its screenshots and numbers,
      and keep the separate package if they'd rather not move to .NET 10 yet.
  - Phase 0, done on 2026-11-10: a prototype in `examples/mapsui/dotnet`, outside Mapsui, with Mapsui 5.2.0-beta.1 from nuget.org,
    the newest release, whose `Mapsui.UI.Shared` is the same as on `main`.
    - It has a copy of `MapControl.cs` and `RenderController.cs` of `Mapsui.UI.Shared` under Mapsui's MIT license, now in `Mapsui.UI.Slint`,
      with an `#elif __SLINT__` for the namespace, and `MapControl.Slint.cs`, the Slint part, 190 lines like Eto's.
      The copy compiles unchanged otherwise, so the Slint part covers what the shared file needs.
    - `ui/mapsui.slint` has `MapsuiView` and `MapsuiHost`; the view reports its size again when C# attaches,
      through the global's `attached`, since its `init` runs before the handlers exist.
    - OpenStreetMap tiles show Kyiv next to Slint buttons; `Map.ViewportInitialized` centers the map once the view has a size.
      Requests for a frame from other threads run once on the Slint thread.
    - `MAPSUI_BENCH=1` pans through the view's pointer callbacks and zooms with its wheel callback, which both work, and measures,
      with the release build on an Apple Silicon Mac: at 2x, frames of 1768×822 px take 2.0–2.1 ms to draw, at most 6 ms, and 0.08 ms to copy;
      at 1x, 0.1–0.2 ms and 0.03 ms. So the raster path is enough, and DrawnUI's OpenGL path stays for later.
    - Mapsui's `net9.0` assemblies run in the `net10.0` app, and the app publishes with Native AOT,
      as a 14.6 MB executable without trimming warnings, which pans and zooms the same.
    - Found: the wheel only gives Mapsui a sign, so a trackpad's many small events zoom a step each, for phase 2;
      the prototype isn't in `examples/dotnet.slnx`, since the copy keeps Mapsui's code style and its tiles need the network.
  - Phase 1, done on 2026-11-10: the control, in `examples/mapsui/Mapsui.UI.Slint`, with `mapsui.slint`,
    which an app imports as a library, `import { MapsuiView } from "@mapsui"`, through `<SlintLibraryPath>`.
    - `MapsuiViews` keeps the frames model and the callbacks of a window's `MapsuiHost`, and passes them to the control of each `view-id`,
      so a window shows several maps; a second control for one view throws, and `Dispose` gives the view back.
    - The shared code already turns a release into a tap, so `Info`, widgets, and links work; hovering moves without a button,
      the Shift key comes with the pointer's modifiers, and the view shows the grabbing cursor while it's pressed.
    - `Mapsui.UI.Slint.Tests` runs on Slint's testing backend, without a screen, through the view's callbacks:
      the viewports of two views, the frame size, `Info` on a tap, the link of a `HyperlinkWidget`, the wheel, a drag,
      a new scale factor, and `Dispose`; all 6 pass.
    - Limits: Slint.NET reports no change of the scale factor, so the frame after one, such as during the next pan, has the new size;
      Mapsui needs no keyboard, so the view has no focus.
  - Phase 2, done on 2026-11-10: pinch, rotation, the trackpad, and the samples `examples/mapsui/dotnet-android` and `dotnet-ios`,
    which share `SampleMap.cs` and `ui/main.slint` with the desktop sample.
    - A `ScaleRotateGestureHandler` around the view's `TouchArea` passes the gesture to `MapsuiHost.pinch`,
      and the control gives Mapsui's navigator the change since the last update, as `ManipulationTracker` would.
    - Slint releases the first finger, with the second finger's id, when a second finger touches, and presses the remaining one again when one lifts;
      the view passes `touch-finger-id`, and the control ignores the pointer from such a release until the last finger lifts, so a pinch is no tap.
    - The wheel zooms a step for each line, 60 logical pixels in Slint's winit backend;
      other amounts come from a trackpad, and zoom continuously, a level per 200 pixels.
    - Tested on the Pixel_9 emulator, with two-finger gestures sent through `adb emu event send`:
      a pinch out to 5x and 37° zooms and rotates around its center, a pinch in zooms out, and one finger pans after it.
      On the iPhone 13, a Release build with Mapsui's assemblies trimmed starts and shows the map, and in the iPhone simulator too.
      The macOS trackpad and real fingers need a person; the tests cover the control's side, 9 now, with the trackpad and a pinch.
    - Found and fixed:
      - On Android, a `net10.0` library that references `Slint.csproj` left the app without any Java types, its activity included,
        so `Mapsui.UI.Slint` also targets `net10.0-android` with `SlintAndroid=true`, and the copy's `__ANDROID__` branch excludes `__SLINT__`.
        A package of Slint.NET doesn't have this problem, since NuGet picks the Android assembly for the whole app.
      - OpenStreetMap blocks Mapsui's default user agent on Android, which comes from the process name, so the sample sets its own.
      - The view keeps out of `safe-area-insets`, so the buttons don't sit under Android's status bar.
      - `Slint.targets` compiled a `.slint` file again only when it changed itself, not when a file it imports changed, such as `mapsui.slint`;
        the fix reads the compiler's dependency file, and is on `dotnet_bindings`.
      - A library of `slint-dotnet` built with NDK 28 fails to load; [Android](#android) now names NDK 30.
    - Mapsui's dependencies BruTile and NetTopologySuite warn about trimming in the iOS build, which is theirs to fix.
  - Phase 3, done on 2026-11-10: the browser, in `examples/mapsui/dotnet-browser`, with `SampleMap.cs` and `ui/main.slint` of the other samples.
    - SkiaSharp's and HarfBuzzSharp's WebAssembly libraries link into `dotnet.native.wasm` next to Slint's, which draws with FemtoVG or its software renderer, not Skia,
      so nothing clashes; the app downloads 42 MB of WebAssembly, or 9.2 MB with Brotli, 2 MB more than Slint alone.
    - OpenStreetMap's tiles load with `fetch`, since its servers allow other origins, and the browser sends its own user agent.
    - `steps/run.json` and `steps/touch.json` drive it in headless Chrome, with new `drag`, `wheel`, and `pinch` steps of `run_in_chrome.mjs`,
      and the console's viewport lines: the wheel zooms a level, a drag pans 100 pixels, and a pinch zooms and rotates,
      with FemtoVG, with the software renderer, and as a phone at 3x, where frames are 2352×1632 pixels.
    - Found and fixed:
      - The Emscripten backend passed fingers on as one mouse, so two fingers jumped between their points;
        `slint_emscripten.js` now gives each finger the smallest free id, and `slint_em_on_touch` passes it to Slint's touch recognizer.
        `BrowserTest`'s steps, its touch steps included, pass as before.
      - Slint's touch recognizer reported the change of the scale as a difference, which `ScaleRotateGestureHandler` multiplies in as a ratio,
        as for the trackpad, so a pinch of fingers zoomed in too far and out too little on every platform;
        it now reports `current / last - 1`, with a unit test of two steps. This is a bug of Slint's `master`, for a pull request of its own.
      - Mapsui fetches the data of a new viewport only on a discrete change, which a release gives a drag, so after a pinch the tiles stayed blurry;
        the control refreshes when a pinch ends, with a test.
    - In phone emulation, Chrome reports a wheel event of 120 pixels as 40, so the control zooms continuously there; phones have no wheel.
    - Mapsui's rotation snapping adds the rotation of the whole gesture to the current rotation, so a rotation back towards 0 can overshoot;
      that's Mapsui's shared code, the same on its other platforms.
    - In the browser, `OpenInBrowser` opens a link with `window.open` through a `JSImport`, since there's no `Process.Start`;
      a click on the attribution of OpenStreetMap opens its copyright page in a new tab.
  - Phase 4, done on 2026-11-10: Mapsui's samples, and the `MapsuiView` builder of `Slint.Markup`.
    - `examples/mapsui/samples`, `Mapsui.Samples.Slint`, lists the categories and samples of `Mapsui.Samples.Common`, like `Mapsui.Samples.Eto`,
      and shows the selected one; `--sample <category>/<name>` starts with one, and `--check` shows each in turn, draws it, and quits.
    - The samples aren't a package, so it builds them from a checkout of Mapsui at the tag 5.2.0-beta.1, next to the Slint repository or at `MapsuiSource`.
      It compiles the control's files itself, against that Mapsui, since its packages would be a second Mapsui;
      NuGet's restore ignores `AdditionalProperties`, so the control's project can't switch to the checkout for it.
    - With the .NET 10 SDK, Mapsui's build needs two changes, which the sample passes without editing the checkout:
      `EnforceCodeStyleInBuild=false`, since the newer analyzers disagree with its formatting,
      and `MapsuiSamples.targets`, through `CustomAfterMicrosoftCommonTargets`,
      since the SDK takes `shp` of `cities.shp.sidx` for the culture Shipibo-Conibo and moves those files into a satellite assembly.
    - `--check` on macOS: 147 of 153 samples show and draw without an error.
      The other 6 aren't the control's: `LoggingWidget` logs an error on purpose, four WMS servers are gone or answer 404,
      one WMS sample needs a server on `localhost:8080`, and Zurich's WMTS server answers 500.
      SVG symbols, images, labels, shapefiles with themes, and Mapsui's widgets look as in Mapsui's other sample apps.
    - With `<SlintFile Include="../Mapsui.UI.Slint/mapsui.slint" Link="ui/mapsui.slint" Markup="true" />`, a project gets a `MapsuiView` builder.
      A builder now lists the globals that its file exports, and a page with it exports them too,
      so `MapControl.Attach(component.Page.Instance)` finds `MapsuiHost`; a test in `MarkupTests` covers it.
    - `examples/mapsui/dotnet-markup` shows a map below buttons for four cities, in UI written in C#.
      The map stays with the page's first instance, so a rebuild of the page, such as by hot reload of its structure, needs it attached again.
    - Not in the controls gallery of item 26, as the plan had it, since the gallery would then need Mapsui and SkiaSharp.
  - Phase 5, done on 2026-11-10: the package, `<SlintPackageId>.Mapsui`, so `yurkinh.slint.net.Mapsui`,
    an ID outside Mapsui's own prefix, which its owners can reserve on nuget.org.
    - It depends on Slint's package of the same version, with its build files, so an app needs only this package,
      and on Mapsui's packages; MIT, with a README of its own.
    - `buildTransitive/<id>.props` adds `mapsui.slint`, packed in `slint/`, as the library path `@mapsui`,
      and with `MapsuiSlintMarkup=true` as a `SlintFile` with `Markup="true"`, for the `MapsuiView` builder,
      which needs the export of globals of phase 4, so it works from the preview after 1.19.0-preview.13.
    - Packed against 1.19.0-preview.13 of nuget.org, it works in an app outside the repository on macOS,
      and in an app from the `slint-android` template on the Pixel_9 emulator:
      with packages, NuGet picks Slint's Android assembly for the whole app, so the missing Java types of phase 2 don't happen.
    - CI: `dotnet_test_reusable.yaml` runs the control's tests and builds the desktop and markup samples on Linux, macOS, and Windows,
      and `examples/mapsui/**` is in the paths of `api_dotnet`.
      `publish_nuget_package.yaml` packs it with the other packages, and builds and runs an app with it on the three systems,
      which draws a frame; the step works locally.
      So the next release publishes it, as the other packages.
    - The fork maintains the package itself, decided on 2026-12-23.
      [A draft of an issue](dotnet-mapsui-issue-draft.md) still reports what we found in Mapsui: the `shp` culture of the .NET 10 SDK,
      IDE0055 with its analyzers, the rotation snapping, and the user agent on Android.
      Its question whether Mapsui wants the control in its repository is obsolete.
  - Windows, on 2026-11-10, Windows 11 on x64, with check 6 of [the Windows checklist](dotnet-windows-testing.md):
    - The control's tests pass, 10 of 10.
    - `MAPSUI_BENCH=1` with the release build: panning and the wheel work.
      At 1x, frames of 884×584 px take 1.4–1.7 ms to draw, at most 6.6 ms, and 0.5–0.6 ms to copy.
      At 2x, frames of 1768×1168 px take 25 ms to draw, at most 44 ms, and 2.4–2.5 ms to copy.
      Drawing at 2x is about 12 times as slow as on macOS, and the same with a Release build of the app,
      so the time is in SkiaSharp's native raster drawing, which needs profiling.
      With the debug build, the copy takes 22 ms at 1x and 90 ms at 2x, so measure with the release build.
    - `--check`: 149 of 153 samples show and draw without an error.
      The other 4 are among the 6 of macOS: `LoggingWidget`, `WmsBasilicata`, `WmsOpenSea`, and `WmsProjectionDotSpatial`.
    - The package, packed as 1.19.0-preview.13 against Slint's package on nuget.org, draws a frame of 320×240 in an app outside the repository.
    - Found and fixed:
      - The six `dotnet-markup` samples, this one included, had top-level statements without `[STAThread]`,
        so they threw at startup on Windows, as item 11 intends; they now have an explicit `[STAThread] Main`, and open their windows.
        CI's smoke test didn't catch it, since the testing backend skips the check.
      - A build of the samples after cloning Mapsui could fail with IDE0055 in `Mapsui.csproj`.
        The SDK adds Mapsui's projects to the app as transitive project references, without `EnforceCodeStyleInBuild=false`,
        so each built twice into one `obj` directory, and the build that enforced the code style sometimes compiled first.
        The app now gives every reference into the checkout the same properties; three builds from a clean checkout pass.
    - Left for a person: panning and zooming with the mouse, and two fingers on a touchscreen.
      The browser sample runs on macOS, and Windows adds nothing to it.
  - Later: DrawnUI's OpenGL path, for less copying.
  - Limits: inside a view, screen readers see one image; Mapsui's `MapView`, a MAUI control with pins and callouts, isn't part of it.

- **29.** .NET 11, as the only version that the bindings support, on the branch `dotnet/feature-net11`,
  with [a plan of its own](dotnet-net11-migration.md).
  - In progress since 2026-12-23: the projects target `net11.0`, and the tests, the test driver, and the examples pass on macOS.
  - C# hot reload, which didn't work with .NET 10, works in the Android emulator, the iOS simulator, and on an iPhone 13.
  - Release builds of `todo` and `lols` run on the iPhone 13, with CoreCLR and with Native AOT.
  - The browser works with Emscripten 6.0.2, with a download 40 percent smaller.
  - Next: CI, and the open checks of the plan.
  - `dotnet/main` stays on .NET 10 until the migration is finished.

## Live Reload

Generated code with `--csharp-live-preview`, from the MSBuild property `SlintLivePreview`,
loads the main `.slint` file from its absolute source path,
and creates components with `ComponentInstance.CreateLive`.
They reload when the file or a file it imports changes, like the live preview of Rust and C++
(`docs/astro/src/content/docs/guide/tooling/live-preview.mdx`).
Combined with `dotnet watch`, C# changes apply with .NET Hot Reload and `.slint` changes with live reload.

The native crate reuses `LiveReloadingComponent` from `internal/live-preview/live_component.rs`,
behind the `live-preview` feature, which is on by default:

- `LiveReloadingComponent` watches the files, compiles on a thread of its own,
  and on the event loop thread creates the new version in the existing window.
  It then sets every property and callback that it recorded again.
- The instance handle is `DotnetInstance` in `api/dotnet/native/instance.rs`:
  `Static` for a component from `ComponentDefinition.Create`, `Live` for a reloading one.
  Every `slint_dotnet_component_instance_*` export works on both, so the C# API is the same.
- The `Live` setters use the `try_` setters of `LiveReloadingComponent`, which record a member only if it exists.
  Its error hook prints a warning for a recorded member that a reload removed, where the default hook panics.
- `Run` doesn't keep the instance borrowed during the event loop, since a reload replaces it.
- The reload hook calls a `LiveEvents` object, which raises `ComponentInstance.Reloaded`.
  It doesn't reference the instance, so the hook doesn't keep the instance alive.

Without the feature in the native library, generated code warns and creates components that don't reload.

`Slint.targets` writes the generator options to `obj/.../slint/options.txt`, an input of the generation,
because changing an option such as `-p:SlintLivePreview=true` changes no other input.
In live mode, the `.slint` files get `Watch="false"`, so that `dotnet watch` doesn't restart the application for them.

Renaming a member that code sets only warns at the next reload; calls to the old member throw until a rebuild.

`LiveReloadTests` changes files in the test output directory, not in the system temporary directory:
that one can be behind a symbolic link, such as `/var` on macOS, and the file watcher doesn't resolve links.
The tests wait for `Reloaded` with a timeout.
Only the check that a file with errors doesn't reload waits a fixed two seconds.

The `.NET` tab of `live-preview.mdx` waits until the bindings are part of a release.
