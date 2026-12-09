#pragma once

// C ABI for bulk data reads. The same shared library is loaded by Godot as a
// GDExtension (see register_types) AND by C# via NativeLibrary/P-Invoke.
// The C++ class `ZarrBridge` (RefCounted) covers metadata; these C functions
// cover bulk reads so C# can hand over a pinned buffer that TensorStore
// writes into directly (SPEC: minimize memory copies).
//
// All functions are thread-safe. Errors are returned as int codes (0 = ok).

#include <cstddef>
#include <cstdint>

#if defined(_WIN32)
#define WZ_API __declspec(dllexport)
#else
#define WZ_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define WZ_OK 0
#define WZ_ERR_OPEN 1     // store / array could not be opened
#define WZ_ERR_BOUNDS 2   // origin/shape out of range or rank mismatch
#define WZ_ERR_READ 3     // TensorStore read failed
#define WZ_ERR_HANDLE 4   // unknown handle
#define WZ_ERR_BUFFER 5   // output buffer too small / null

// Opens a zarr group (directory store, zarr format v2) or a netCDF file
// (regular file; netCDF-3/4 via statically linked netcdf-c, A-28) and
// returns a handle (>0). Returns 0 on failure.
WZ_API int64_t wz_open(const char *group_path);

// Closes a handle. No-op for unknown handles.
WZ_API void wz_close(int64_t handle);

// Writes the store schema as JSON into `out` (UTF-8, nul-terminated).
// Returns the required buffer size INCLUDING the nul terminator.
// Call with out=nullptr / cap=0 to query the size first.
//
// Schema JSON shape:
//   {"arrays": [{"name": "...", "dtype": "float32",
//                "shape": [6, 9, 16],
//                "dims": ["time", "latitude", "longitude"]}, ...]}
WZ_API int64_t wz_schema_json(int64_t handle, char *out, size_t cap);

// Reads a hyperslab of `var` cast to float32 into `out` (C-order).
// `origin`/`shape` have `rank` entries (must equal the array rank).
// `out_len` is the float count available in `out`.
WZ_API int wz_read_f32(int64_t handle, const char *var, const int64_t *origin,
                       const int64_t *shape, int rank, float *out, int64_t out_len);

// Same as above but cast to float64 (used for 1-D coordinates like time).
WZ_API int wz_read_f64(int64_t handle, const char *var, const int64_t *origin,
                       const int64_t *shape, int rank, double *out, int64_t out_len);

#ifdef __cplusplus
}
#endif
