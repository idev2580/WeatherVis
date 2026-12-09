#pragma once

// netCDF backend of the bridge (ADDITIONAL_SPEC A-28): a netCDF file is
// exposed through the same C ABI as a zarr group (see zarr_bridge.h).
// netcdf-c and HDF5 are statically linked (native/cmake/netcdf_static.cmake).
//
// netcdf-c is not thread-safe: every call must happen under the bridge's
// global mutex (zarr_bridge.cpp holds g_mutex around all session access).

#include <cstdint>
#include <string>

namespace wz {

class NetcdfFile {
 public:
  // Opens `path` read-only. Returns nullptr (and logs) on failure.
  static NetcdfFile *Open(const std::string &path);
  ~NetcdfFile();
  NetcdfFile(const NetcdfFile &) = delete;
  NetcdfFile &operator=(const NetcdfFile &) = delete;

  // Schema JSON in the same shape wz_schema_json emits for zarr:
  //   {"arrays":[{"name","dtype","shape","dims","attrs"}...],"time_units":"..."}
  // Only numeric variables are listed; string attributes only.
  std::string SchemaJson() const;

  // Reads a hyperslab cast to float32/float64 into `out` (C-order).
  // Returns a WZ_* code from zarr_bridge.h.
  int Read(const char *var, const int64_t *origin, const int64_t *shape, int rank, void *out,
           int64_t out_len, bool as_double) const;

 private:
  explicit NetcdfFile(int ncid) : ncid_(ncid) {}
  int ncid_;
};

// True when `path` should be opened as netCDF (a regular file, not a directory).
bool IsNetcdfPath(const std::string &path);

}  // namespace wz
