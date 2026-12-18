# Native Zarr bridge

빌드 및 실행 절차는 [FROM_SOURCE.md](../FROM_SOURCE.md)에 있다.
CMake가 godot-cpp와 TensorStore 및 그 하위 의존성을 정적으로 링크한다.
기존 SCons 진입점도 CMake/Ninja를 호출한다.

- Godot 클래스: `ZarrBridge` (`open_store`, `close_store`, `schema_json`).
- C ABI: `wz_open`, `wz_close`, `wz_schema_json`, `wz_read_f32`, `wz_read_f64`.
- C# 진입점: `scripts/Core/NativeZarrReader.cs`.
- 입력: 로컬 디렉터리 Zarr v2(`_ARRAY_DIMENSIONS` 이름 기반 축 매핑), 또는 netCDF 파일(경로가 일반 파일일 때, `src/netcdf_backend.cpp`).
- netCDF: `thirdparty/hdf5-src`(1.14.6)와 `thirdparty/netcdf-c-src`(4.9.3)를 정적 빌드해 링크한다(`cmake/netcdf_static.cmake`). zlib은 TensorStore가 빌드한 것을 같이 쓴다.
  netcdf-c는 스레드 안전하지 않으므로 모든 호출은 브리지의 전역 mutex 안에서 한다.
- 출력: `build/<platform>/<arch>/<template_debug|template_release>/weather_vis_zarr.*`.
- Unix에는 C#용 `libweather_vis_zarr.*` symlink도 생성한다.
- 실제 네이티브 통합 검증: `scenes/NativeSmoke.tscn` (Mock 폴백 없음).
