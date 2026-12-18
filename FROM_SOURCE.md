# WeatherVisGodot — Building from Source

> To just run the app, use the prebuilt binaries described in the [README](README.md). This document is for building and running from source.

WeatherBench2 Zarr v2 / netCDF 기상 데이터를 Godot 4.7 .NET으로 시각화하는 데스크톱 앱.
C# UI/계산 코드와 TensorStore C++ GDExtension을 **모두 빌드**해야 실제 데이터를 읽을 수 있다.
명세는 [SPEC](docs/SPEC.md), 구현 이력은 [Plan.md](Plan.md)에 있다.

## 공통 준비

- Godot **4.7.2 .NET** 에디터 (일반판은 C# 실행 불가).
- .NET **8 SDK 및 런타임** (`net8.0` 프로젝트). 새 SDK만 설치하면 8 런타임이 없을 수 있다.
- Git, CMake 3.24 이상, Ninja, Python **3.10 이상**, C++20 컴파일러.
- 처음 CMake 구성 시 TensorStore의 압축 라이브러리 등 하위 의존성을 인터넷으로 받는다. 충분한 디스크 공간과 빌드 시간을 확보한다.
- 모든 명령은 저장소 루트에서 실행한다. OS와 CPU 아키텍처가 Godot·.NET·네이티브 라이브러리에서 일치해야 한다.

### 의존성 소스 받기 (세 플랫폼 공통)

```sh
git clone https://github.com/godotengine/godot-cpp.git native/thirdparty/godot-cpp
git -C native/thirdparty/godot-cpp checkout ed79ed472127e86f619d0ecc1274a943278d5257
git clone https://github.com/google/tensorstore.git native/thirdparty/tensorstore-src
git -C native/thirdparty/tensorstore-src checkout 5f3b76b9ec4e8c20ab2eae723d1a8bb5dbe87b8c
git clone https://github.com/HDFGroup/hdf5.git native/thirdparty/hdf5-src
git -C native/thirdparty/hdf5-src checkout 7bf340440909d468dbb3cf41f0ea0d87f5050cea
git clone https://github.com/Unidata/netcdf-c.git native/thirdparty/netcdf-c-src
git -C native/thirdparty/netcdf-c-src checkout 3a6b1debf1557f07b606ce3653e44f0d711203be
```

고정된 커밋으로 재현한다. 이미 받은 경우 clone을 생략하고 checkout한다.
`native/thirdparty/`와 `native/build/`는 Git 추적 대상이 아니다.
TensorStore의 하위 의존성은 CMake가 관리하며 별도 시스템 TensorStore 설치는 필요 없다.
netCDF 읽기용 HDF5(1.14.6)와 netcdf-c(4.9.3)는 위 소스로 정적 빌드되므로 별도 설치가 필요 없다.
Linux/macOS에서는 `./setup_all.sh`가 위 소스 받기, 네이티브 빌드(CPU 코어 수만큼 병렬), `.venv`, WB2 샘플 받기, netCDF 변환을 한 번에 한다.

## macOS (Apple Silicon / Intel)

Xcode Command Line Tools, Homebrew, .NET 8 SDK, Godot .NET을 설치한다.

```sh
xcode-select --install
brew install cmake ninja python
```

아래 `GODOT`은 실제 앱 경로에 맞춘다. `Python3_EXECUTABLE`은 Python 3.10 이상을 지정한다.
macOS 기본 `/usr/bin/python3`이 3.9이면 TensorStore 구성에 실패한다.

```sh
export GODOT="/Users/idev/Program/Godot_mono.app/Contents/MacOS/Godot"
cmake -S native -B native/build/cmake-debug -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DGODOTCPP_TARGET=template_debug \
  -DPython3_EXECUTABLE="$(brew --prefix)/bin/python3"
cmake --build native/build/cmake-debug --target weather_vis_zarr --parallel 4
dotnet build
"$GODOT" --headless --editor --path . --import
"$GODOT" --path .
```

Apple Silicon은 arm64, Intel은 x86_64 네이티브 셸에서 빌드한다. Rosetta 셸과 혼용하지 않는다.
출력: `native/build/macos/<arm64|x86_64>/template_debug/weather_vis_zarr.dylib`.

## Linux (x86_64 / arm64)

Ubuntu/Debian 예시. .NET 8 SDK와 Godot 4.7.2 .NET은 각 공식 설치 절차로 설치한다.
GUI 실행에는 그래픽 드라이버와 Vulkan 지원이 필요하다.

```sh
sudo apt-get update
sudo apt-get install build-essential git cmake ninja-build python3 patch
export GODOT="/absolute/path/to/Godot_v4.7.2-stable_mono_linux.x86_64"
cmake -S native -B native/build/cmake-debug -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DGODOTCPP_TARGET=template_debug \
  -DPython3_EXECUTABLE="$(command -v python3)"
cmake --build native/build/cmake-debug --target weather_vis_zarr --parallel 4
dotnet build
"$GODOT" --headless --editor --path . --import
"$GODOT" --path .
```

출력: `native/build/linux/<x86_64|arm64>/template_debug/weather_vis_zarr.so`.
arm64는 해당 CPU용 Godot .NET과 .NET SDK를 준비해야 한다.

## Windows (x86_64)

Visual Studio 2022 이상(2026에서 확인)의 **Desktop development with C++** 워크로드(MSVC, Windows SDK, VS 번들 CMake·Ninja 포함),
Git, Python 3.10+, .NET 8 SDK(또는 상위 SDK + .NET 8 런타임), Godot 4.7.2 .NET, **NASM**(TensorStore 하위 의존성의 어셈블리)을 설치한다.

```powershell
winget install --id NASM.NASM -e
```

**Developer PowerShell for VS (x64)** 에서 실행한다. `cl`, `cmake`, `ninja`, `python`, `dotnet`, `nasm`이 PATH에 있어야 한다.
TensorStore 경로가 길어지므로 Windows 긴 경로(LongPathsEnabled)를 켜거나, 짧은 경로에 checkout하거나 `-B C:\wvb\debug`처럼 짧은 빌드 디렉터리를 쓴다.
시스템 코드 페이지가 UTF-8이 아니면(예: 한국어 cp949) TensorStore 코드 생성 스크립트가 실패하므로 `PYTHONUTF8=1`을 설정한다.
모든 의존성은 정적 MSVC 런타임(/MT)으로 빌드되며 DLL은 VC++ 재배포 패키지 없이 동작한다.

```powershell
$env:PYTHONUTF8 = '1'
$GODOT = 'C:\Tools\Godot\Godot_v4.7.2-stable_mono_win64_console.exe'
cmake -S native -B native/build/cmake-debug -G Ninja `
  -DCMAKE_BUILD_TYPE=Release -DGODOTCPP_TARGET=template_debug `
  -DPython3_EXECUTABLE=(Get-Command python).Source
cmake --build native/build/cmake-debug --target weather_vis_zarr --parallel 4
dotnet build
& $GODOT --headless --editor --path . --import
& $GODOT --path .
```

출력: `native/build/windows/x86_64/template_debug/weather_vis_zarr.dll`.
MSVC로 빌드한 라이브러리를 사용한다. MinGW와 MSVC 산출물을 혼합하지 않는다.

## 빌드 검증 및 실제 데이터 실행

플랫폼별 빌드 후 다음을 실행한다 (PowerShell에서는 `"$GODOT"` 대신 `& $GODOT`).

```sh
dotnet run --project tests/RegressionChecks
"$GODOT" --headless --path . res://scenes/NativeSmoke.tscn
"$GODOT" --path . res://scenes/NativeSmoke.tscn
```

회귀 검사는 코어 로직을 검사하며 네이티브 검증을 대체하지 않는다.
`NativeSmoke`는 GDExtension 클래스 등록과 합성 픽스처 값, 실제 압축된 WB2 샘플 Import/Load,
화면 분할과 5종 투영 전환을 검사하고 성공 시 `NATIVE SMOKE PASS`와 종료 코드 0을 출력한다.
첫 실행은 headless IO 검사, 두 번째는 GPU 렌더러를 포함한 검사다.

검증 후 WB2 샘플을 미리 로드한 창을 유지하려면 다음을 실행한다.

```sh
"$GODOT" --path . res://scenes/NativeSmoke.tscn -- --native-preview
```

직접 조작하려면 일반 앱을 실행하고:

1. Import Dataset에서 `data/samples/wb2_era5_64x32_sample.zarr` 디렉터리를 선택한다.
   netCDF 파일(`wb2_era5_64x32_sample.nc` 등)도 같은 방법으로 고를 수 있다(디렉터리는 zarr, 파일은 netCDF로 연다).
2. Load 범위를 샘플의 6스텝(0~30시간)에 맞추고 Load한다. 시간 기준은 `hours since 1959-01-01`이다.
3. 데이터 선택에서 GT / NoLevel / `2m_temperature` / raw를 고른다.
   Data Selector 맨 위의 "Same color scale per variable & level (raw / mean)"을 켜면, 같은 변수·같은 레벨을 raw·mean으로
   보여 주는 모든 셀(데이터셋 무관, 앙상블 멤버 포함)이 그 셀들의 최소~최댓값을 합친 하나의 컬러 스케일을 쓴다.
   두 번째 체크박스("... (squared_error / variance / crps)")는 유도값을 같은 변수·레벨·종류끼리(CRPS는 CRPS끼리 등) 맞춘다.
4. 행×열 분할과 5종 EarthModel을 바꾸고, 재생·프레임 이동·호버 값을 확인한다.

사이드바는 Data Import / Data Load / Screen Split / Data Selector 카드로 구분된다.
Rows/Columns는 직접 입력하거나 증감 버튼으로 변경한다. Cell별 설정 제목은 각 설정의 왼쪽에 있다.
변수에 레벨 축이 없으면 Level은 `NoLevel`로 자동 지정되고 비활성화된다.
Sphere에서 왼쪽 드래그로 모든 셀을 함께 회전하고, 휠로 확대·축소하며, 더블클릭으로 초기화한다.
평면 투영에서도 휠로 마우스 위치를 중심으로 확대·축소(1~32배)하고, 확대 상태에서 왼쪽 드래그로 이동하며, 더블클릭으로 초기화한다.
모든 셀이 함께 움직이고, 이동은 지도 끝에서 멈추며, 투영을 바꾸면 전체 지도로 돌아간다.
터치패드에서는 두 손가락 상하 스크롤과 핀치가 확대·축소이고(평면·구면 공통), 이동·회전은 클릭-드래그다.

WB2 샘플의 `2m_temperature`와 `temperature`(13레벨)는 모두 6스텝(0~30시간)이다.
Forecast/Ensemble 예제는 `mini_forecast.zarr`, `mini_ensemble.zarr`이며 Import에서 시간 컨벤션과 앙상블 차원을 지정한다.

## WB2 실데이터 받기

앱 빌드·실행과 무관한 데이터 준비 절차다. 의존성은 앱 구현용이 아니므로
[ALLOWED_LIBRARIES.md](ALLOWED_LIBRARIES.md) 대상이 아니며,
[data/scripts/requirements-data.txt](data/scripts/requirements-data.txt)로 관리한다.

```sh
./setup_venv.sh
data/scripts/download_samples.sh            # 아래 4종 전부 (이미 있으면 건너뜀)
data/scripts/download_samples.sh era5_1p5 ngcm_det   # 일부만
```

변수는 `temperature`, `geopotential`(ERA5 13레벨), 기준시각은 2020-01-01 00Z이다.
NeuralGCM은 WB2에 2020년만 있고 지상 변수가 없다.

| 대상 | 출력 (`data/samples/`) | 내용 |
|---|---|---|
| `era5_1p5` | `wb2_era5_240x121_2020010100_372h.zarr` | ERA5 1.5° GT, +372h, 6h |
| `ngcm_ens` | `wb2_neuralgcm_ens_240x121_2020010100_372h.zarr` | NeuralGCM 앙상블(50, `realization`), 0–372h, 12h |
| `ngcm_det` | `wb2_neuralgcm_deterministic_240x121_2020010100_360h.zarr` | NeuralGCM 결정론, 0–360h, 12h |
| `era5_0p25` | `wb2_era5_1440x721_2020010100_360h.zarr` | ERA5 0.25° GT, +360h, 6h |

GT와 예보를 비교(Squared Error, CRPS)할 때는 격자가 같아야 한다. 앱은 리그리딩을 하지 않으므로
NeuralGCM 1.5°는 ERA5 1.5°와 함께 로드한다. NeuralGCM은 Import에서 Init-time 컨벤션을 고른다.

다른 원본·구간은 [data/scripts/download_wb2.py](data/scripts/download_wb2.py)를 직접 쓴다.
원본에 `prediction_timedelta`가 있으면 예보로 보고 `--base-time` 초기시각 1개를,
없으면 GT로 보고 `--base-time`부터 `--lead-hours`까지를 받는다.

```sh
.venv/bin/python data/scripts/download_wb2.py --variables 2m_temperature \
    --base-time 1979-01-01 --lead-hours 720 --step-hours 6
```

## netCDF 샘플 만들기

`data/samples`의 zarr 샘플을 같은 이름의 `.nc`(netCDF4, zlib 압축)로 변환한다. zarr는 그대로 둔다.
`NativeSmoke`는 mini 3종과 `wb2_era5_64x32_sample`의 `.nc`가 zarr와 같은지 검사하므로 먼저 만들어 둔다.

```sh
./setup_venv.sh                                             # netCDF4 포함
.venv/bin/python data/scripts/zarr_to_netcdf.py data/samples/*.zarr   # 이미 있으면 건너뜀, --overwrite로 다시
```

xarray를 거치지 않고 배열 단위로 그대로 옮긴다(이름·차원·속성·dtype·값 동일).
zarr는 같은 차원이라도 배열마다 길이가 다를 수 있지만 netCDF는 차원 하나에 길이가 하나다. 그런 스토어를 만나면
그 차원을 netCDF unlimited 차원으로 만들고, 짧은 배열의 나머지 칸은 NaN(결측)으로 읽힌다(현재 샘플에는 해당 없음).

## Release 및 문제 해결

Release 네이티브 빌드는 별도 디렉터리를 쓴다.

```sh
cmake -S native -B native/build/cmake-release -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DGODOTCPP_TARGET=template_release
cmake --build native/build/cmake-release --target weather_vis_zarr --parallel 4
dotnet build -c Release
```

Python 경로는 위 플랫폼별 옵션을 동일하게 추가한다. 에디터/개발 실행에는 `template_debug`가 필요하다.
Release export에는 해당 플랫폼의 Godot .NET export template과 release 네이티브 파일이 필요하다.
위 절차는 소스에서 실행하는 개발 빌드이며 설치 프로그램·서명·공증은 포함하지 않는다.

- `Native reader unavailable, using mock` 경고가 있으면 실제 Zarr 실행이 아니다. 라이브러리 경로/CPU/빌드 target을 확인하고 NativeSmoke를 통과시킨다.
- `WEATHER_VIS_ZARR_LIB` 환경변수로 C#이 읽을 라이브러리 절대 경로를 재지정할 수 있다. Godot도 `.gdextension` 경로에서 라이브러리를 읽으므로 정상 빌드 경로를 우선 사용한다.
- `.NETCore.App 8.0` 누락은 .NET 8 런타임/SDK를 설치해 해결한다. 개발 검증에서만 `DOTNET_ROLL_FORWARD=Major`로 설치된 상위 런타임을 사용할 수 있다.
- 메모리 부족 시 `--parallel 2`로 줄인다. 컴파일러/CPU/의존성 버전 변경 시 새 CMake build 디렉터리를 사용한다.
- CMake 첫 구성에는 인터넷이 필요하다. 다운로드 실패 시 네트워크를 확인하고 같은 명령을 다시 실행한다.
- 기존 `cd native; scons target=template_debug -j4`도 CMake/Ninja를 호출한다. 플랫폼/arch는 실행 중인 네이티브 툴체인으로 결정된다. cross compile은 이 절차의 범위에 포함하지 않는다.

빌드 구조 참고: [TensorStore 설치](https://google.github.io/tensorstore/installation.html),
[godot-cpp](https://github.com/godotengine/godot-cpp),
[Godot GDExtension 설정](https://docs.godotengine.org/en/stable/engine_details/engine_api/gdextension/gdextension_file.html).

## 이 환경의 검증 결과

2026-11-12, macOS arm64 / Apple M4 / Godot 4.7.2 .NET에서 확인:

- CMake/Ninja GDExtension 컴파일 성공 (`template_debug`, 약 6.2MB dylib).
- C# 빌드 오류 0, 회귀 **159/159** 통과.
- Godot editor import 및 headless NativeSmoke 통과.
- Metal 4.0 / Forward+ GPU NativeSmoke 통과, 실제 WB2 기온의 2×2 분할 렌더링을 화면에서 확인.
- 설치된 SDK는 .NET 10.0.401이며 검증 실행에는 `DOTNET_ROLL_FORWARD=Major`를 사용했다. .NET 8 SDK/런타임 설치 환경에서는 이 우회가 필요 없다.
- 샌드박스 내 C# 빌드에서 NuGet 취약점 조회/캐시 접근 경고(NU1900)가 발생했지만 컴파일과 실행은 통과했다.

실제 실행에서 발견한 Load 시 리더 Open 누락과 변수별 시간 길이 차이의 범위 초과도 수정했다.
`temperature`의 미포함 시간은 NaN으로 유지한다.
Linux와 Intel Mac은 직접 실행하지 않았으며 별도 검증이 필요하다.

2026-12-18, Windows 11 x86_64 / VS 2026 (MSVC 14.51) / AMD Radeon(Vulkan) / Godot 4.7.2 .NET에서 debug·release DLL 빌드,
회귀 ALL PASS, NativeSmoke(WB2 1.5° 실데이터가 필요한 재생 모드 검사 전까지), `Windows Desktop` 내보내기와 내보낸 exe의 DLL 로드를 확인했다
([Plan 30 개발 로그](agents-logs/20261218-1734-plan-30-windows-build-export-1.md)).
자세한 결과는 [Plan 8 개발 로그](agents-logs/20261112-1659-plan-8-native-build-platforms-1.md)에 있다.
