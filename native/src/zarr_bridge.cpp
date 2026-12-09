// Zarr GDExtension bridge: TensorStore-backed reads of WeatherBench2 stores.
//
// Build contract: see ../SConstruct and ../README.md. Requires godot-cpp
// (4.7) and TensorStore headers/libs at build time.

#include "zarr_bridge.h"
#include "netcdf_backend.h"

#include <cstring>
#include <filesystem>
#include <fstream>
#include <cstdio>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

#include <godot_cpp/classes/json.hpp>
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/core/class_db.hpp>
#include <godot_cpp/core/defs.hpp>
#include <godot_cpp/godot.hpp>
#include <godot_cpp/variant/dictionary.hpp>
#include <godot_cpp/variant/string.hpp>
#include <godot_cpp/variant/utility_functions.hpp>

#include <tensorstore/array.h>
#include <tensorstore/cast.h>
#include <tensorstore/data_type.h>
#include <tensorstore/index_space/dim_expression.h>
#include <tensorstore/open.h>
#include <tensorstore/tensorstore.h>
#include <tensorstore/util/result.h>
#include <tensorstore/util/status.h>

namespace fs = std::filesystem;

namespace {

// ---------------------------------------------------------------- sessions

struct CachedArray {
  tensorstore::TensorStore<> store;
  std::vector<std::string> dim_names;
};

struct Session {
  std::string group_path;
  std::unordered_map<std::string, CachedArray> arrays;  // array name -> open store
  // Set when group_path is a netCDF file (A-28); zarr fields are unused then.
  std::unique_ptr<wz::NetcdfFile> netcdf;
};

std::mutex g_mutex;
std::unordered_map<int64_t, Session> g_sessions;
int64_t g_next_handle = 1;

tensorstore::TensorStore<> OpenArrayStore(const std::string &array_path) {
  auto future = tensorstore::Open({{"driver", "zarr"},
                                   {"kvstore", {{"driver", "file"}, {"path", array_path}}}},
                                  tensorstore::OpenMode::open);
  auto result = future.result();
  if (!result.ok()) {
    // message() is a non-nul-terminated view; copy before logging.
    std::string msg(result.status().message());
    godot::UtilityFunctions::printerr("zarr_bridge: open failed for ", array_path.c_str(),
                                      ": ", msg.c_str());
    return {};
  }
  return result.value();
}

CachedArray *GetOrOpenArray(Session &session, const std::string &var) {
  auto it = session.arrays.find(var);
  if (it != session.arrays.end()) return &it->second;
  auto store = OpenArrayStore(session.group_path + "/" + var);
  if (!store.valid()) return nullptr;
  CachedArray entry{std::move(store), {}};
  auto inserted = session.arrays.emplace(var, std::move(entry));
  return &inserted.first->second;
}

// Reads xarray-style `_ARRAY_DIMENSIONS` from the array's `.zattrs` sidecar.
// Falls back to dim_0..dim_{rank-1} when absent or unparsable.
std::vector<std::string> ReadDimNames(const std::string &array_path, int rank) {
  std::vector<std::string> fallback;
  for (int i = 0; i < rank; ++i) fallback.push_back("dim_" + std::to_string(i));
  std::ifstream f(array_path + "/.zattrs");
  if (!f.good()) return fallback;
  std::stringstream ss;
  ss << f.rdbuf();
  godot::String text(ss.str().c_str());
  godot::Variant parsed = godot::JSON::parse_string(text);
  if (parsed.get_type() != godot::Variant::DICTIONARY) return fallback;
  godot::Dictionary attrs = parsed;
  if (!attrs.has("_ARRAY_DIMENSIONS")) return fallback;
  godot::Variant dims_var = attrs["_ARRAY_DIMENSIONS"];
  if (dims_var.get_type() != godot::Variant::ARRAY) return fallback;
  godot::Array dims = dims_var;
  if (dims.size() != rank) return fallback;
  std::vector<std::string> names;
  for (int i = 0; i < dims.size(); ++i) {
    if (dims[i].get_type() != godot::Variant::STRING) return fallback;
    names.push_back(std::string(godot::String(dims[i]).utf8().get_data()));
  }
  return names;
}

// Reads a string attribute (e.g. the "units" of the `time` coordinate)
// from an array's `.zattrs` sidecar. Returns "" when absent/unparsable.
std::string ReadStringAttr(const std::string &array_path, const std::string &key) {
  std::ifstream f(array_path + "/.zattrs");
  if (!f.good()) return "";
  std::stringstream ss;
  ss << f.rdbuf();
  godot::String text(ss.str().c_str());
  godot::Variant parsed = godot::JSON::parse_string(text);
  if (parsed.get_type() != godot::Variant::DICTIONARY) return "";
  godot::Dictionary attrs = parsed;
  godot::String gkey(key.c_str());
  if (!attrs.has(gkey)) return "";
  godot::Variant value = attrs[gkey];
  if (value.get_type() != godot::Variant::STRING) return "";
  return std::string(godot::String(value).utf8().get_data());
}

std::string EscapeJson(const std::string &s) {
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

// Every string-valued attribute of an array's `.zattrs` sidecar (CF
// metadata such as units / standard_name / long_name). Non-string values
// and `_ARRAY_DIMENSIONS` are skipped. Empty when absent/unparsable.
std::vector<std::pair<std::string, std::string>> ReadStringAttrs(
    const std::string &array_path) {
  std::vector<std::pair<std::string, std::string>> out;
  std::ifstream f(array_path + "/.zattrs");
  if (!f.good()) return out;
  std::stringstream ss;
  ss << f.rdbuf();
  godot::String text(ss.str().c_str());
  godot::Variant parsed = godot::JSON::parse_string(text);
  if (parsed.get_type() != godot::Variant::DICTIONARY) return out;
  godot::Dictionary attrs = parsed;
  godot::Array keys = attrs.keys();
  for (int i = 0; i < keys.size(); ++i) {
    if (keys[i].get_type() != godot::Variant::STRING) continue;
    godot::Variant value = attrs[keys[i]];
    if (value.get_type() != godot::Variant::STRING) continue;
    std::string key(godot::String(keys[i]).utf8().get_data());
    if (key == "_ARRAY_DIMENSIONS") continue;
    out.emplace_back(key, std::string(godot::String(value).utf8().get_data()));
  }
  return out;
}

}  // namespace

// ---------------------------------------------------------------- C API

extern "C" {

WZ_API int64_t wz_open(const char *group_path) {
  if (!group_path) return 0;
  std::lock_guard<std::mutex> lock(g_mutex);
  Session session{std::string(group_path), {}, nullptr};
  // A regular file is a netCDF file; a directory is a zarr group.
  if (wz::IsNetcdfPath(session.group_path)) {
    session.netcdf.reset(wz::NetcdfFile::Open(session.group_path));
    if (!session.netcdf) return 0;
  }
  int64_t handle = g_next_handle++;
  g_sessions.emplace(handle, std::move(session));
  return handle;
}

WZ_API void wz_close(int64_t handle) {
  std::lock_guard<std::mutex> lock(g_mutex);
  g_sessions.erase(handle);
}

WZ_API int64_t wz_schema_json(int64_t handle, char *out, size_t cap) {
  std::lock_guard<std::mutex> lock(g_mutex);
  auto sit = g_sessions.find(handle);
  if (sit == g_sessions.end()) return 0;
  Session &session = sit->second;

  if (session.netcdf) {
    std::string text = session.netcdf->SchemaJson();
    int64_t needed = static_cast<int64_t>(text.size() + 1);
    if (out && cap > 0) {
      size_t n = std::min(cap - 1, text.size());
      memcpy(out, text.data(), n);
      out[n] = '\0';
    }
    return needed;
  }

  std::stringstream json;
  json << "{\"arrays\":[";
  bool first = true;
  std::error_code ec;
  for (const auto &entry : fs::directory_iterator(session.group_path, ec)) {
    if (ec || !entry.is_directory()) continue;
    if (!fs::exists(entry.path() / ".zarray", ec)) continue;  // zarr v2 array marker
    std::string name = entry.path().filename().string();
    CachedArray *cached = GetOrOpenArray(session, name);
    if (!cached) continue;
    auto shape_span = cached->store.domain().shape();
    std::string dtype_name(cached->store.dtype().name());
    if (cached->dim_names.empty()) {
      cached->dim_names =
          ReadDimNames(entry.path().string(), static_cast<int>(shape_span.size()));
    }
    if (!first) json << ",";
    first = false;
    json << "{\"name\":\"" << EscapeJson(name) << "\",\"dtype\":\"" << EscapeJson(dtype_name)
         << "\",\"shape\":[";
    for (size_t i = 0; i < shape_span.size(); ++i) {
      if (i) json << ",";
      json << shape_span[i];
    }
    json << "],\"dims\":[";
    for (size_t i = 0; i < cached->dim_names.size(); ++i) {
      if (i) json << ",";
      json << "\"" << EscapeJson(cached->dim_names[i]) << "\"";
    }
    json << "],\"attrs\":{";
    bool first_attr = true;
    for (const auto &kv : ReadStringAttrs(entry.path().string())) {
      if (!first_attr) json << ",";
      first_attr = false;
      json << "\"" << EscapeJson(kv.first) << "\":\"" << EscapeJson(kv.second) << "\"";
    }
    json << "}}";
  }
  json << "],\"time_units\":\""
       << EscapeJson(ReadStringAttr(session.group_path + "/time", "units")) << "\"}";
  std::string text = json.str();
  int64_t needed = static_cast<int64_t>(text.size() + 1);
  if (out && cap > 0) {
    size_t n = std::min(cap - 1, text.size());
    memcpy(out, text.data(), n);
    out[n] = '\0';
  }
  return needed;
}

namespace {

int ReadSlab(int64_t handle, const char *var, const int64_t *origin, const int64_t *shape,
             int rank, void *out, int64_t out_len, bool as_double) {
  if (!var || !origin || !shape || !out || rank <= 0) return WZ_ERR_BOUNDS;
  std::lock_guard<std::mutex> lock(g_mutex);
  auto sit = g_sessions.find(handle);
  if (sit == g_sessions.end()) return WZ_ERR_HANDLE;
  if (sit->second.netcdf)
    return sit->second.netcdf->Read(var, origin, shape, rank, out, out_len, as_double);
  CachedArray *cached = GetOrOpenArray(sit->second, var);
  if (!cached) return WZ_ERR_OPEN;
  auto &store = cached->store;
  if (store.rank() != rank) return WZ_ERR_BOUNDS;

  int64_t count = 1;
  std::vector<tensorstore::Index> shape_vec(shape, shape + rank);
  auto domain_shape = store.domain().shape();
  for (int i = 0; i < rank; ++i) {
    if (shape[i] < 0 || origin[i] < 0 || origin[i] + shape[i] > domain_shape[i]) {
      return WZ_ERR_BOUNDS;
    }
    count *= shape[i];
  }
  if (out_len < count) return WZ_ERR_BUFFER;
  if (count == 0) return WZ_OK;

  tensorstore::TensorStore<> sub = store;
  for (int i = 0; i < rank; ++i) {
    auto sliced = sub | tensorstore::Dims(i)
        .ClosedInterval(origin[i], origin[i] + shape[i] - 1).TranslateTo(0);
    if (!sliced.ok()) return WZ_ERR_BOUNDS;
    sub = std::move(sliced).value();
  }
  // TensorStore -> in-memory Array reads go through Read (Copy is
  // TensorStore -> TensorStore). Cast normalizes the stored dtype
  // (e.g. int64 coords) to the requested buffer type; Read accepts the
  // Result-wrapped source directly. UnownedToShared retains no ownership;
  // the caller keeps the pinned buffer alive until result() completes.
  if (as_double) {
    tensorstore::Array<double> dest(static_cast<double *>(out), shape_vec);
    auto status =
        tensorstore::Read(tensorstore::Cast(sub, tensorstore::dtype_v<double>),
                          tensorstore::UnownedToShared(dest))
            .result();
    if (!status.ok()) return WZ_ERR_READ;
  } else {
    tensorstore::Array<float> dest(static_cast<float *>(out), shape_vec);
    auto status =
        tensorstore::Read(tensorstore::Cast(sub, tensorstore::dtype_v<float>),
                          tensorstore::UnownedToShared(dest))
            .result();
    if (!status.ok()) return WZ_ERR_READ;
  }
  return WZ_OK;
}

}  // namespace

WZ_API int wz_read_f32(int64_t handle, const char *var, const int64_t *origin,
                       const int64_t *shape, int rank, float *out, int64_t out_len) {
  return ReadSlab(handle, var, origin, shape, rank, out, out_len, false);
}

WZ_API int wz_read_f64(int64_t handle, const char *var, const int64_t *origin,
                       const int64_t *shape, int rank, double *out, int64_t out_len) {
  return ReadSlab(handle, var, origin, shape, rank, out, out_len, true);
}

}  // extern "C"

// ------------------------------------------------------- GDExtension class

class ZarrBridge : public godot::RefCounted {
  GDCLASS(ZarrBridge, godot::RefCounted);

 protected:
  static void _bind_methods() {
    godot::ClassDB::bind_method(godot::D_METHOD("open_store", "group_path"),
                                &ZarrBridge::open_store);
    godot::ClassDB::bind_method(godot::D_METHOD("close_store", "handle"),
                                &ZarrBridge::close_store);
    godot::ClassDB::bind_method(godot::D_METHOD("schema_json", "handle"),
                                &ZarrBridge::schema_json);
  }

 public:
  int64_t open_store(const godot::String &group_path) {
    std::string path(group_path.utf8().get_data());
    return wz_open(path.c_str());
  }
  void close_store(int64_t handle) { wz_close(handle); }
  godot::String schema_json(int64_t handle) {
    int64_t needed = wz_schema_json(handle, nullptr, 0);
    if (needed <= 1) return "{}";
    std::string buf(static_cast<size_t>(needed), '\0');
    wz_schema_json(handle, buf.data(), static_cast<size_t>(needed));
    return godot::String(buf.c_str());
  }
};

// ------------------------------------------------------- GDExtension entry

extern "C" {

#ifdef _WIN32
#define GDEXP __declspec(dllexport)
#else
#define GDEXP __attribute__((visibility("default")))
#endif

// Entry symbol must match zarr_bridge.gdextension (entry_symbol).
GDEXP GDExtensionBool weathervis_zarr_init(
    GDExtensionInterfaceGetProcAddress p_get_proc_address, GDExtensionClassLibraryPtr p_library,
    GDExtensionInitialization *r_initialization) {
  godot::GDExtensionBinding::InitObject init_obj(p_get_proc_address, p_library, r_initialization);
  init_obj.register_initializer([](godot::ModuleInitializationLevel p_level) {
    if (p_level == godot::MODULE_INITIALIZATION_LEVEL_SCENE) {
      godot::ClassDB::register_class<ZarrBridge>();
    }
  });
  init_obj.register_terminator([](godot::ModuleInitializationLevel) {});
  init_obj.set_minimum_library_initialization_level(godot::MODULE_INITIALIZATION_LEVEL_SCENE);
  return init_obj.init();
}

}  // extern "C"
