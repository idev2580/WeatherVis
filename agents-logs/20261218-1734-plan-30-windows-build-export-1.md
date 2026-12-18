# Plan 30 — Windows x86_64 네이티브 빌드 및 내보내기 (1)

- 일시: 2026-12-18 17:34 (KST)
- 환경: Windows 11 Pro / AMD Radeon(Vulkan 1.3) / Visual Studio Community 2026 (MSVC 14.51, VS 번들 CMake·Ninja) / Python 3.13 / .NET SDK 10.0.3xx + .NET 8 런타임 / Godot 4.7.2 .NET

## 요청
이 프로젝트를 Windows용으로 빌드.

## 과정과 원인
1. 의존성 4종을 FROM_SOURCE.md의 고정 커밋으로 clone. 빌드 디렉터리는 경로 길이 때문에 `C:\wvb\{debug,release}`를 썼다(출력 DLL은 `native/build/windows/x86_64/<target>/`로 간다).
2. CMake 구성 실패: `CMAKE_ASM_NASM_COMPILER` 없음 → NASM 설치(winget `NASM.NASM`, `%LOCALAPPDATA%\bin\NASM`).
3. CMake 구성 실패: envoy 코드 생성 스크립트가 cp949로 파일을 읽다 `UnicodeDecodeError` → `PYTHONUTF8=1`.
4. 링크 실패: `RuntimeLibrary` 불일치(godot-cpp `/MT`, 나머지 `/MD`), `__imp_nextafterf` 미해결 →
   `CMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded`. abseil은 `ABSL_MSVC_STATIC_RUNTIME`이 꺼져 있으면 `/MD`로 덮어쓰므로(re2·gtest가 이를 물려받음) 일반 변수로 켰다. 캐시 변수로 넣으면 이전 구성의 OFF 캐시가 이긴다.
5. 링크 실패: `_fstat64` 중복 정의(`libucrt.lib`와 `netcdf.lib(posixio.c.obj)`). netcdf-c `config.h`가 `#define fstat _fstat64`이고,
   UCRT `sys/stat.h`의 인라인 `fstat`이 정적 CRT에서는 외부 링크라 `_fstat64` 정의가 하나 더 생긴다 → netCDF/HDF5 빌드에 `/D_STATIC_INLINE_UCRT_FUNCTIONS=1`.
6. NativeSmoke 실패 1: `.nc` 샘플 없음 → `.venv` 생성 후 `data/scripts/zarr_to_netcdf.py`로 4종 변환.
7. NativeSmoke 실패 2: `CheckNetcdfParity`에서 `mini_ensemble` Import가 `Ensemble member dim required` →
   검사 코드가 앙상블 차원을 넘기지 않았다(Plan 24 이후 Godot .NET 부재로 한 번도 실행 안 됨). `number` 지정.
8. Godot .NET export template 4.7.2 mono를 공식 릴리스에서 받아(SHA-512 일치) `%APPDATA%\Godot\export_templates\4.7.2.stable.mono`에 설치.

## 변경
- `native/CMakeLists.txt`, `native/cmake/netcdf_static.cmake`, `export_presets.cfg`(Windows Desktop), `scripts/NativeSmoke.cs`, `FROM_SOURCE.md`, `Plan.md`.

## 검증
- `template_debug`/`template_release` `weather_vis_zarr.dll` 빌드 성공(각 약 18MB, 정적 CRT라 VC++ 재배포 패키지 불필요).
- `dotnet build` 경고 0·오류 0, `dotnet run --project tests/RegressionChecks` ALL PASS.
- Godot headless import 오류 0.
- NativeSmoke(headless·Vulkan GPU 둘 다): 픽스처 값, netCDF parity, CONVENTION SMOKE PASS, UI SMOKE PASS, 로딩 팝업·공유 채널·GPU 유도값·섹션 접기·분할 선택·플레이어까지 통과.
  `CheckPlaybackModes`에서 중단: `wb2_era5_240x121_...zarr`, `wb2_neuralgcm_deterministic_...zarr`(WB2 실데이터, 미다운로드)가 필요하다.
- `--export-release "Windows Desktop"` 종료 코드 0, 오류 0. 출력: `../WeatherVisGodot-windows/` (`WeatherVisGodot.exe`, `.pck`, `weather_vis_zarr.dll`, `data_WeatherVisGodot_windows_x86_64/`).
- 내보낸 exe 실행(`--quit-after 600`): Vulkan Forward+ 초기화, `.NET` 초기화, `Native reader library: ...\WeatherVisGodot-windows\weather_vis_zarr.dll`, ERROR 0, 정상 종료.

## 남은 것
- WB2 실데이터(`data/scripts/download_samples.sh era5_1p5 ngcm_det`)를 받아 NativeSmoke 끝까지(`NATIVE SMOKE PASS`) 확인.
- 내보낸 exe에서 UI로 Import → Load 수동 확인은 하지 않았다.
- Windows 아이콘(.ico) 미설정. exe 리소스 수정(rcedit)도 꺼 둠.
