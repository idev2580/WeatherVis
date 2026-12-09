# Plan 24 — netCDF 읽기 + 샘플 netCDF 변환 (A-28, A-29)

## 요청
1. WeatherVisGodot이 zarr가 아닌 netCDF를 읽을 수 있는지 확인하고 구현.
2. data 샘플을 netCDF로 옮길 수 있는지 확인하고 구현.

## 확인 결과 (변경 전)
- 읽기 불가. 리더는 TensorStore `zarr` 드라이버만 쓴다. TensorStore 드라이버 목록
  (`zarr`, `zarr3`, `n5`, `neuroglancer_precomputed`, `image`, `array`, `json`, `stack`,
  `downsample`, `cast`, `virtual_chunked`)에 netCDF/HDF5는 없다.
- 데이터 경로는 `IZarrReader` 계약 하나로 모여 있어 리더 백엔드만 추가하면 Import/Load 이후는 그대로 동작한다.
- 변환은 가능하나 venv에 netCDF 쓰기 백엔드가 없었고, xarray 경유는 두 가지 이유로 부적합했다.
  - mini 픽스처의 zarr fill_value=0을 xarray가 NaN으로 가린다.
  - `wb2_era5_64x32_sample`은 같은 `time` 차원이 배열마다 길이가 달라(6 vs 2) xarray Dataset으로 열리지 않는다.

## 사용자 결정 (ADDITIONAL_SPEC A-28, A-29)
- "TensorStore로 netCDF 못 읽어?" → 드라이버가 없음을 소스에서 확인해 답했다.
- "P/Invoke면 라이브러리 안 깔린 경우(특히 Windows)는?" → 동봉/정적 링크/순수 C# 대안을 설명했다.
- 최종: **GDExtension에 netcdf-c + HDF5 정적 링크**. 변환은 Python `netCDF4`, 샘플 **전부**, zarr 유지.
- 잘린 메모("만약 ERA5 net.")는 사용자 확인 결과 별 내용 없음.

## 변경
- `native/cmake/netcdf_static.cmake` (신규): HDF5 1.14.6, netcdf-c 4.9.3 ExternalProject 정적 빌드(SHA256 고정).
  - zlib은 TensorStore의 Chromium zlib(`ZLIB_zlib_impl`)을 공유한다. 심볼 이름 변경을 막기 위해 `-DCHROMIUM_ZLIB_NO_CHROMECONF`.
  - netcdf-c는 DAP/NCZarr/S3/플러그인/필터/유틸/테스트를 끄고 HDF5 백엔드만 쓴다.
  - Linux는 `--exclude-libs`로 netcdf/hdf5 심볼을 밖으로 내보내지 않는다(확인: 내보낸 `nc_`/`H5` 심볼 0개).
- `native/cmake/wz_find_zlib.cmake` (신규): netcdf-c `project()` 직후 `find_package(ZLIB)`를 주입한다.
  - 이슈: HDF5가 내보낸 정적 타깃이 `ZLIB::ZLIB`를 참조하는데, netcdf-c의 `check_symbol_exists` try_compile에 그 타깃이 없어 구성 실패. 주입 후 `HAS_READCHUNKS=1`.
- `native/src/netcdf_backend.{h,cpp}` (신규): `NetcdfFile` — 스키마 JSON(zarr 경로와 같은 모양, dtype 이름 동일), `nc_get_vara_float/double` 하이퍼슬랩 읽기.
- `native/src/zarr_bridge.cpp`: `Session.netcdf` 추가. `wz_open`은 경로가 일반 파일이면 netCDF로 열고 실패 시 0. schema/read가 netCDF 세션이면 백엔드로 위임. 전역 mutex가 netcdf-c 호출을 직렬화한다(netcdf-c 비스레드안전).
- C#: `ImportDialog` FileDialog를 OPEN_ANY + `*.nc, *.nc4, *.netcdf` 필터로, `FileSelected`도 처리. 안내 문구·HelpDialog 수정.
- `scripts/NativeSmoke.cs`: `CheckNetcdfParity()` — mini 3종 + 64x32 샘플의 zarr/nc 스키마·속성·값, unlimited 꼬리 NaN, `DatasetRegistry.Build` 결과 동일성.
- `data/scripts/zarr_to_netcdf.py` (신규), `requirements-data.txt`에 `netCDF4`.
- 문서: ADDITIONAL_SPEC(A-28, A-29), ALLOWED_LIBRARIES(netcdf-c, HDF5, netCDF4), README, native/README, Plan.md.

## 변환 결과 (`data/samples/*.nc`, 8종 모두)
| 샘플 | zarr | nc |
|---|---|---|
| mini_gt / mini_forecast / mini_ensemble | 76K / 84K / 108K | 28K / 29K / 43K |
| wb2_era5_64x32_sample | 256K | 190K |
| wb2_era5_240x121_2020010100_372h | 121M | 107M |
| wb2_neuralgcm_deterministic_240x121_2020010100_360h | 60M | 52M |
| wb2_neuralgcm_ens_240x121_2020010100_372h | 2.9G | 2.6G |
| wb2_era5_1440x721_2020010100_360h | 3.4G | 2.9G |

- `wb2_era5_64x32_sample.nc`의 `temperature`는 `time`이 unlimited라 shape [6,13,64,32]로 보이고 2~5칸은 NaN(결측).
  zarr에서는 [2,13,64,32]. 앱에서는 두 경우 모두 그 시간이 회색 결측으로 보인다.

## 검증
- 네이티브 빌드(Linux x86_64, template_debug) 성공. `ldd`에 libnetcdf/libhdf5 없음(정적).
- 네이티브 ctypes parity: 8종 전 배열에서 .nc(브리지 경유) = zarr(zarr-python) — 스키마·dtype·차원·문자열 속성·time units·값(대용량은 앞 2칸), float32 비영 원점, unlimited 꼬리 NaN. `NATIVE PARITY PASS`.
  - 참고: zarr 경로는 Godot `JSON`을 써서 Godot 밖 ctypes 호출 시 segfault → zarr 쪽 기준값은 zarr-python으로 읽었다.
- C# Import(`DatasetRegistry.Build` + `SliceReader.Read`, NativeZarrReader → .so): 8종 모두 종류·앙상블 차원·멤버·리드·격자·레벨·변수 정상. `NC IMPORT PASS`.
- `dotnet build` 오류 0, `dotnet run --project tests/RegressionChecks` ALL PASS(.NET 8 런타임 부재로 `DOTNET_ROLL_FORWARD=Major`).
- 미실행: `NativeSmoke`(GPU/headless) — 이 머신에 Godot 4.7 .NET 없음(4.5.3 커스텀 빌드만 있음).
- 미검증: macOS/Windows 네이티브 빌드(정적 링크 라이브러리 이름: Windows `libhdf5.lib`/`libhdf5_hl.lib`/`netcdf.lib`, `shlwapi` 추가).

## 남은 일 / 주의
- `data/samples/`는 gitignore 대상이다. NativeSmoke가 mini 3종 + 64x32 `.nc`를 요구하므로, 추적하려면 `git add -f`가 필요하다(또는 변환 스크립트를 먼저 실행).

## 후속 (A-30): 64x32 샘플 temperature 6스텝 채우기
- 사용자가 "time이 왜 6칸으로 늘어나냐"고 물었다. 설명이 불명확했다(칸 수 차이를 "길이"라고만 써서 단위 문제로 읽힘).
  원인: 원래 zarr 샘플에서 `temperature`만 2스텝으로 잘려 있었고, netCDF는 차원 하나에 길이가 하나라 unlimited로 처리했었다.
- 사용자 요청으로 `temperature`를 원본(`gs://weatherbench2/datasets/era5/1959-2023_01_10-6h-64x32_equiangular_conservative.zarr`,
  time 0..5 = 0..30h, 13레벨)에서 다시 받아 [6,13,64,32]로 교체했다.
  - 새로 받은 앞 2스텝 = 기존 2스텝(완전 일치), NaN 0개, 범위 187.1~313.5 K.
  - 같은 압축(blosc lz4 clevel 5)과 `.zattrs`를 유지했다. 샘플 256K → 568K.
- `.nc` 재변환: 이제 `time`은 unlimited가 아닌 6칸 차원이다. 네이티브 parity PASS, C# Import PASS, 회귀 ALL PASS.
- 문서: ADDITIONAL_SPEC A-2 주석 + A-30, README 샘플 설명 수정.

## 후속: 의존성 받는 방식을 기존 방식으로 통일
- 사용자 지적: godot-cpp·TensorStore는 `native/thirdparty/`에 고정 커밋으로 clone하는데, netcdf-c·HDF5만 CMake가
  URL로 자동으로 받게 만들었고 README에도 기존 형식과 다르게 길게 적었다. 기존 방식을 따르지 않은 실수.
- 변경: `native/thirdparty/hdf5-src`(tag hdf5_1.14.6, 7bf34044), `native/thirdparty/netcdf-c-src`(tag v4.9.3, 3a6b1deb)를 clone.
  `netcdf_static.cmake`는 URL 다운로드 대신 `HDF5_SOURCE_DIR`/`NETCDF_SOURCE_DIR`(기본 thirdparty 경로)를 빌드하고,
  없으면 README를 가리키는 오류를 낸다. `WZ_*_URL` 변수는 없앴다.
- README: "의존성 소스 받기" 코드 블록에 clone/checkout 4줄과 설명 한 줄만 추가하고, 앞서 붙인 표·오프라인 안내 등은 지웠다.
- 검증: 의존성 빌드 디렉터리를 지우고 다시 빌드(다운로드 단계 없음 확인), 네이티브 netCDF parity PASS.
