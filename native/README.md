# native/ — Zarr GDExtension (`weather_vis_zarr`)

TensorStore-backed reader for WeatherBench2 (directory-based zarr **v2**) stores,
exposed to the Godot project in two ways from a single shared library:

| Surface | Used for | Notes |
|---|---|---|
| `ZarrBridge` (RefCounted GDExtension class) | `open_store`, `close_store`, `schema_json` | Callable from GDScript and C#. |
| C ABI (`wz_*` in `src/zarr_bridge.h`) | bulk `float32`/`float64` hyperslab reads | Called from C# (`NativeZarrReader`) via `NativeLibrary` + P/Invoke into pinned buffers. Zero-copy: TensorStore `Copy` casts directly into the C#-owned buffer. |

C# entry point: [scripts/Core/NativeZarrReader.cs](../scripts/Core/NativeZarrReader.cs).
No-native fallback for UI development: [scripts/Core/ZarrBridgeMock.cs](../scripts/Core/ZarrBridgeMock.cs).

## Build (dev machine with Godot 4.7 .NET)

1. Check out godot-cpp (branch `godot-4.7`, exact engine match) at
   `native/thirdparty/godot-cpp` (or export `GODOT_CPP_DIR`), then build it:
   `scons platform=<macos|linux|windows> target=template_debug` (and release).
2. Build TensorStore (Bazel or CMake, with the zarr driver) and export
   `TENSORSTORE_INCLUDE` / `TENSORSTORE_LIB`, or install it system-wide.
3. Run from `native/`: `scons platform=<...> arch=<...> target=<template_debug|template_release>`.
4. The `.gdextension` file maps each platform/arch/target to
   `native/build/<platform>/<arch>/<target>/weather_vis_zarr.<ext>`.

Expected library names for C# P/Invoke resolution:
`weather_vis_zarr.dll` (Windows), `libweather_vis_zarr.so` (Linux),
`libweather_vis_zarr.dylib` (macOS). If SCons emits a different prefix,
rename or adjust `NativeZarrReader.LibraryFileName`.

## Current status

- [x] C++/SCons sources written, C# side compiles (`dotnet build`).
- [ ] **SPIKE (blocking for native work): compile + load in Godot 4.7 editor,
  open `data/samples/mini_gt.zarr`, compare schema/values against the Python fixtures.**
  TensorStore call shapes (`Open`/`Dims(...).ClosedInterval`/`AllocateArray`/`Copy`)
  follow the public API from memory and must be verified here first.
