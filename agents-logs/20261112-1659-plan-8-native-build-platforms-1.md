# Plan 8 — 네이티브 통합 빌드 및 플랫폼별 실행

- 요청: GDExtension까지 컴파일하여 실제 실행하고 플랫폼별 절차를 README.md에 기록.
- 환경: macOS arm64, Godot 4.7.2 stable mono, .NET SDK 10.0.401.
- 기존 SConstruct: GNU linker 옵션을 macOS에도 적용하고 Windows에 GCC 플래그를 섞어 사용. TensorStore 전체 archive 나열 방식 대신 CMake target 의존성으로 연결하도록 변경 중.
- 소스: godot-cpp ed79ed472127e86f619d0ecc1274a943278d5257, TensorStore 5f3b76b9ec4e8c20ab2eae723d1a8bb5dbe87b8c.
- dotnet build: 오류 0, sandbox NuGet 캐시 접근 경고. 회귀: DOTNET_ROLL_FORWARD=Major 사용하여 ALL PASS (.NET 8 런타임은 현재 미설치).
- 빌드에 Python >=3.10 필요: 시스템 Python 3.9 대신 Homebrew Python 사용.
- 상태: 진행 중. 최종 검증 결과를 아래에 추가.

## 구현 및 중간 검증

- `native/CMakeLists.txt`: TensorStore public CMake targets 및 godot-cpp 연결. GNU/macOS/MSVC 링크 차이는 의존성 타깃이 처리. 최소 Godot class build profile 적용.
- `native/SConstruct`: 기존 진입점을 CMake/Ninja wrapper로 전환.
- `.gdextension`에 Intel macOS 및 Linux arm64 경로 추가, C# 라이브러리 경로는 ProcessArchitecture 사용.
- TensorStore Result 처리와 nonzero-origin 슬라이스를 수정하고 C# pinned 버퍼를 Array/UnownedToShared로 감싸 직접 읽기. 동기 Future 완료까지 버퍼 pin 유지.
- `WeatherVisGodot.csproj`에서 native 하위 C# 파일 제외. 미적용 상태에서는 다운로드한 protobuf 테스트 코드가 앱 컴파일에 포함되었음. 수정 후 빌드 오류 0.
- CMake가 thirdparty/build에 `.gdignore`를 생성해 Godot가 의존성 소스를 스캔하지 않도록 처리.
- TensorStore 하위 구성에서 FetchContent 기본 경로와 생성기가 기대하는 경로가 달라 실패하여 `${build}/tensorstore/_deps`로 일치시킴.
- CMake 첫 정상 구성 463.4초 + 생성 16.7초. 하위 의존성은 TensorStore가 고정한 버전 사용.
- 회귀 실행: PASS 행 155개 + ALL PASS (기존 Plan 7의 156 표기는 ALL PASS 행을 포함한 집계).

## 네이티브 실행에서 발견하여 수정한 문제

1. `AppState.Load`가 새 reader에 Open을 호출하지 않아 실제 NativeZarrReader에서 실패. 각 데이터셋 plan마다 Open 후 모든 변수를 읽도록 수정. 리더 Open을 요구하고 데이터셋 전환 순서를 확인하는 회귀 추가.
2. WB2 실제 샘플의 공통 time 좌표는 6개, temperature 변수는 2개라 범위 초과. DataCache가 실제 변수 shape와 요청 영역의 교집합만 읽고 나머지 canonical 버퍼 영역에 NaN을 채우도록 수정. 부분 시간 데이터의 유효값 보존과 NaN 패딩 회귀 추가. 기존 결측 회색 명세를 따름.
3. godot-cpp 최소 profile에 내부 print_string.cpp에서 사용하는 OS 추가.
4. TensorStore cast, index_space_dim_expression public target을 명시하여 링크 누락 해결.

## 최종 검증

- `cmake --build native/build/cmake-debug --target weather_vis_zarr --parallel 4`: 성공.
- 산출물: `native/build/macos/arm64/template_debug/weather_vis_zarr.dylib` (약 6.2MB), C# 경로용 symlink 생성.
- `otool -L`: CoreFoundation, libSystem, libc++만 외부 참조. TensorStore/압축 라이브러리 별도 동적 배포 불필요.
- `dotnet build --no-restore`: 오류 0, sandbox NuGet audit cache 경고 NU1900 1개.
- `DOTNET_ROLL_FORWARD=Major dotnet run --no-restore --project tests/RegressionChecks`: PASS 159개, ALL PASS.
- Godot `--headless --editor --path . --import`: 성공. 사용자 디렉터리 editor settings 기록을 위해 sandbox 외부 실행 승인 사용.
- `DOTNET_ROLL_FORWARD=Major Godot --headless --path . res://scenes/NativeSmoke.tscn`: 종료 0, NATIVE SMOKE PASS.
- GPU 실행: `DOTNET_ROLL_FORWARD=Major Godot --path . res://scenes/NativeSmoke.tscn -- --native-preview`.
  - `Metal 4.0 - Forward+ - Using Device #0: Apple - Apple M4 (Apple9)`.
  - `NATIVE SMOKE PASS: GDExtension, fixture values, WB2 import/load, split, five projections.`
  - 실제 창에서 1959-01-01 첫 프레임 WB2 2m_temperature가 2×2로 표시됨을 CUA 스크린샷으로 확인. Viridis 값 범위 약 215.1~313.3K.
  - 검증 후 실제 데이터가 로드된 창을 유지함.
- `git diff --check`: 통과.
- Windows/Linux/Intel macOS 및 Release export는 해당 환경이 없어 미검증. README에 명시.
- docs/SPEC.md, docs/ADDITIONAL_SPEC.md, ALLOWED_LIBRARIES.md 변경 없음. 새 제품 정책 결정이 필요하지 않았음. godot-cpp는 엔진 필수 바인딩이며 나머지는 허용된 TensorStore의 하위 빌드 의존성.

Plan 8 완료.
