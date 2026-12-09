// netCDF backend: see netcdf_backend.h.

#include "netcdf_backend.h"

#include <cstdio>
#include <filesystem>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

#include <netcdf.h>

#include <godot_cpp/variant/utility_functions.hpp>

#include "zarr_bridge.h"

namespace fs = std::filesystem;

namespace wz {
namespace {

std::string Escape(const std::string &s) {
  std::string out;
  for (char c : s) {
    unsigned char u = static_cast<unsigned char>(c);
    if (c == '"' || c == '\\') {
      out += '\\';
      out += c;
    } else if (c == '\n') {
      out += "\\n";
    } else if (u < 0x20) {
      char buf[8];
      std::snprintf(buf, sizeof(buf), "\\u%04x", u);
      out += buf;
    } else {
      out += c;
    }
  }
  return out;
}

// netCDF type -> TensorStore-style dtype name (same names the zarr path reports).
// Empty for non-numeric types (char / string / compound ...), which are skipped.
const char *DtypeName(nc_type t) {
  switch (t) {
    case NC_BYTE: return "int8";
    case NC_UBYTE: return "uint8";
    case NC_SHORT: return "int16";
    case NC_USHORT: return "uint16";
    case NC_INT: return "int32";
    case NC_UINT: return "uint32";
    case NC_INT64: return "int64";
    case NC_UINT64: return "uint64";
    case NC_FLOAT: return "float32";
    case NC_DOUBLE: return "float64";
    default: return "";
  }
}

// String-valued attribute (NC_CHAR text or a single NC_STRING). False otherwise.
bool ReadStringAttr(int ncid, int varid, const char *name, std::string *out) {
  nc_type type;
  size_t len = 0;
  if (nc_inq_att(ncid, varid, name, &type, &len) != NC_NOERR) return false;
  if (type == NC_CHAR) {
    std::string text(len, '\0');
    if (len > 0 && nc_get_att_text(ncid, varid, name, text.data()) != NC_NOERR) return false;
    // Trailing NULs are common in files written by C tools.
    while (!text.empty() && text.back() == '\0') text.pop_back();
    *out = std::move(text);
    return true;
  }
  if (type == NC_STRING && len == 1) {
    char *value = nullptr;
    if (nc_get_att_string(ncid, varid, name, &value) != NC_NOERR) return false;
    *out = value ? value : "";
    nc_free_string(1, &value);
    return true;
  }
  return false;
}

}  // namespace

bool IsNetcdfPath(const std::string &path) {
  std::error_code ec;
  return fs::is_regular_file(fs::u8path(path), ec);
}

NetcdfFile *NetcdfFile::Open(const std::string &path) {
  int ncid = -1;
  int rc = nc_open(path.c_str(), NC_NOWRITE, &ncid);
  if (rc != NC_NOERR) {
    godot::UtilityFunctions::printerr("zarr_bridge: netCDF open failed for ", path.c_str(), ": ",
                                      nc_strerror(rc));
    return nullptr;
  }
  return new NetcdfFile(ncid);
}

NetcdfFile::~NetcdfFile() { nc_close(ncid_); }

std::string NetcdfFile::SchemaJson() const {
  std::stringstream json;
  json << "{\"arrays\":[";
  int nvars = 0;
  nc_inq_nvars(ncid_, &nvars);
  bool first = true;
  for (int varid = 0; varid < nvars; ++varid) {
    char name[NC_MAX_NAME + 1] = {};
    nc_type type;
    int ndims = 0, natts = 0;
    if (nc_inq_var(ncid_, varid, name, &type, &ndims, nullptr, &natts) != NC_NOERR) continue;
    const char *dtype = DtypeName(type);
    if (!*dtype) continue;
    std::vector<int> dimids(static_cast<size_t>(ndims));
    if (ndims > 0 && nc_inq_vardimid(ncid_, varid, dimids.data()) != NC_NOERR) continue;

    if (!first) json << ",";
    first = false;
    json << "{\"name\":\"" << Escape(name) << "\",\"dtype\":\"" << dtype << "\",\"shape\":[";
    for (int i = 0; i < ndims; ++i) {
      size_t len = 0;
      nc_inq_dimlen(ncid_, dimids[i], &len);
      json << (i ? "," : "") << len;
    }
    json << "],\"dims\":[";
    for (int i = 0; i < ndims; ++i) {
      char dim[NC_MAX_NAME + 1] = {};
      nc_inq_dimname(ncid_, dimids[i], dim);
      json << (i ? "," : "") << "\"" << Escape(dim) << "\"";
    }
    json << "],\"attrs\":{";
    bool first_attr = true;
    for (int a = 0; a < natts; ++a) {
      char att[NC_MAX_NAME + 1] = {};
      if (nc_inq_attname(ncid_, varid, a, att) != NC_NOERR) continue;
      std::string value;
      if (!ReadStringAttr(ncid_, varid, att, &value)) continue;
      json << (first_attr ? "" : ",") << "\"" << Escape(att) << "\":\"" << Escape(value) << "\"";
      first_attr = false;
    }
    json << "}}";
  }
  std::string time_units;
  int time_id = -1;
  if (nc_inq_varid(ncid_, "time", &time_id) == NC_NOERR)
    ReadStringAttr(ncid_, time_id, "units", &time_units);
  json << "],\"time_units\":\"" << Escape(time_units) << "\"}";
  return json.str();
}

int NetcdfFile::Read(const char *var, const int64_t *origin, const int64_t *shape, int rank,
                     void *out, int64_t out_len, bool as_double) const {
  int varid = -1;
  if (nc_inq_varid(ncid_, var, &varid) != NC_NOERR) return WZ_ERR_OPEN;
  int ndims = 0;
  if (nc_inq_varndims(ncid_, varid, &ndims) != NC_NOERR) return WZ_ERR_OPEN;
  if (ndims != rank) return WZ_ERR_BOUNDS;
  std::vector<int> dimids(static_cast<size_t>(rank));
  if (nc_inq_vardimid(ncid_, varid, dimids.data()) != NC_NOERR) return WZ_ERR_OPEN;

  std::vector<size_t> start(static_cast<size_t>(rank)), count(static_cast<size_t>(rank));
  int64_t total = 1;
  for (int i = 0; i < rank; ++i) {
    size_t len = 0;
    nc_inq_dimlen(ncid_, dimids[i], &len);
    if (shape[i] < 0 || origin[i] < 0 || origin[i] + shape[i] > static_cast<int64_t>(len))
      return WZ_ERR_BOUNDS;
    start[i] = static_cast<size_t>(origin[i]);
    count[i] = static_cast<size_t>(shape[i]);
    total *= shape[i];
  }
  if (out_len < total) return WZ_ERR_BUFFER;
  if (total == 0) return WZ_OK;

  // netcdf-c converts the stored type to the requested one. NC_ERANGE means
  // some value did not fit the target type; the data is still written.
  int rc = as_double
      ? nc_get_vara_double(ncid_, varid, start.data(), count.data(), static_cast<double *>(out))
      : nc_get_vara_float(ncid_, varid, start.data(), count.data(), static_cast<float *>(out));
  if (rc != NC_NOERR && rc != NC_ERANGE) {
    godot::UtilityFunctions::printerr("zarr_bridge: netCDF read failed for ", var, ": ",
                                      nc_strerror(rc));
    return WZ_ERR_READ;
  }
  return WZ_OK;
}

}  // namespace wz
