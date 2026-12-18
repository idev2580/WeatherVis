# Plan 17 — 유도값 Compute Shader + 디스크 캐시 (항목 8, A-21)

## 무엇을 바꿨나
- **`shaders/derived_metrics.glsl`**:
  - `local_size 8×8`이고, invocation 하나가 4×4 픽셀을 처리한다(그룹당 32×32). `gl_GlobalInvocationID.z`가 grid 인덱스다.
  - push constant: `h, w, members, grids, kind`(+ 패딩, 32바이트).
  - squared_error, mean, variance(모분산, 2-pass), CRPS(쌍별 경험식)를 계산한다. 입력 중 하나라도 NaN이면 결과도 NaN이다.
- **`Core/DerivedCompute.cs`**:
  - `IDerivedCompute.Reduce(kind, grids, members, h, w, input[G,M,H,W], truth[G,H,W]?, output[G,H,W])`.
  - `CpuDerivedCompute`: 행 단위 `Parallel.For` 참조 구현. headless 폴백이기도 하다.
  - `DerivedMetrics.MeanOf/VarianceOf`가 span을 받게 해서 셀마다 배열을 할당하지 않는다.
- **`Viz/GpuDerivedCompute.cs`**:
  - `RenderingServer.CreateLocalRenderingDevice()`를 쓴다. RD가 없으면(headless) null을 돌려주고 CPU로 동작한다.
  - 셰이더: import된 `RDShaderFile`을 우선 쓰고, import되지 않았으면 소스를 바로 컴파일한다.
  - 버퍼 한도(기본 2^27 B, Vulkan 보장 최솟값)를 넘으면 grid 단위로 나눈다. grid 하나도 넘으면 위도 행 단위로 나눠 dispatch한다.
  - lock으로 직렬화하므로 워커 스레드에서 호출해도 안전하다.
- **`Core/DerivedDiskCache.cs`**:
  - 키: SHA-256(데이터셋 절대 경로, 변수, 레벨 값, kind, 멤버 id, convention, Load 시간 값 범위, 리드 시간 범위, 그리고 squared_error/CRPS면 사용한 GT 경로와 범위).
  - 형식: `WVD2` 헤더 + float, 파일명 `<hash>.bin`. 임시 파일에 쓴 뒤 rename한다.
  - 적중하면 읽기와 계산을 모두 건너뛴다.
- `ChannelLoader`:
  - squared_error는 전체 범위를 한 번에 Reduce한다.
  - mean/variance/CRPS는 lead 블록마다 Reduce한다. 블록 `[1,lb,M,H,W]`가 곧 입력 레이아웃이라 복사가 없다.
  - truth는 valid time으로 맞춰 모으고, 없으면 NaN이다.
- `AppState`:
  - `Compute`: 기본 CPU이고, Main이 GPU로 교체한다.
  - `DiskCacheEnabled`: `ApplyCacheSettings` 이후에만 켜진다. headless 하네스는 디스크를 쓰지 않는다.
- `Main`: GPU 백엔드를 생성하고 `Derived compute: …`를 로그로 남긴다. `_ExitTree`에서 해제한다.

## 검증
- `dotnet build`: 경고 0, 오류 0.
- 회귀: ALL PASS. §31 신규:
  - CPU 백엔드 = 셀별 DerivedMetrics(NaN 포함).
  - truth 없는 CRPS 거부.
  - 첫 CRPS는 계산 후 파일 1개를 만든다.
  - 새 AppState에서 같은 조합: 계산 0회, 읽기 0회, 값 동일.
  - Load 범위가 다르면 다른 캐시 항목이다.
  - 캐시는 적용 전까지 꺼져 있다.
- headless NativeSmoke: `GPU DERIVED SKIP`(CPU)과 나머지 전부 PASS.
- GPU(Forward+/Vulkan, RTX 4060) NativeSmoke: **GPU DERIVED PASS**.
  - 4개 kind, NaN 포함, 37×70(4의 배수가 아님), 기본 분할·2-grid 분할·5-row 분할에서 CPU와 상대오차 최대 5.7e-7(< 1e-5).
  - import 전(소스 컴파일)과 `--import` 후(RDShaderFile) 모두 확인했다.

## 참고
- `data/cache/`에 예전 형식(WVD1, `<id>__var__…bin`) 파일이 남아 있다. 새 코드는 이 파일을 읽지 않는다. Settings의 Clear cache로 지울 수 있다(사용자 캐시라서 임의로 삭제하지 않음).
