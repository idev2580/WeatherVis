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

1. Check out godot-cpp **master** (it carries `extension_api-4.7.json`;
   there is no `godot-4.7` branch) at `native/thirdparty/godot-cpp`
   (or export `GODOT_CPP_DIR`), then build it, e.g.:
   `scons platform=linux api_version=4.7 target=template_debug` (and release).
2. Build TensorStore with CMake (the zarr driver is included) and export
   `TENSORSTORE_INCLUDE` (source dir) / `TENSORSTORE_BUILD` (build dir), or
   install it system-wide (`TENSORSTORE_LIB`). Build only the aggregate
   static target (skips tests):
   `cmake --build <build-dir> --target tensorstore_tensorstore`.
   All archives link statically into the extension (self-contained output).
3. Run from `native/`: `scons platform=<...> arch=<...> target=<template_debug|template_release> api_version=4.7`.
4. The `.gdextension` file maps each platform/arch/target to
   `native/build/<platform>/<arch>/<target>/weather_vis_zarr.<ext>`.

Library naming: the build emits `weather_vis_zarr.<ext>` (as the
`.gdextension` file expects) plus a `libweather_vis_zarr.<ext>` symlink for
C# `NativeLibrary` resolution (same inode, one shared instance). Windows
needs no alias (`weather_vis_zarr.dll` in both places).

## Current status

- [x] C++/SCons sources written, C# side compiles (`dotnet build`).
- [ ] **SPIKE (blocking for native work): compile + load in Godot 4.7 editor,
  open `data/samples/mini_gt.zarr`, compare schema/values against the Python fixtures.**
  TensorStore call shapes (`Open`/`Dims(...).ClosedInterval`/`AllocateArray`/`Copy`)
  follow the public API from memory and must be verified here first.
