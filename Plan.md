# WeatherVisGodot 구현 계획 (Plan)

> 근거: [docs/SPEC.md](docs/SPEC.md), [AGENTS.md](AGENTS.md), [ALLOWED_LIBRARIES.md](ALLOWED_LIBRARIES.md)
> 타겟: Desktop 전용(Windows/macOS/Linux), Godot Engine 4.7 .NET(C#), Zarr는 C++ GDExtension + TensorStore 경유

## Goal

SPEC의 Dataset Import/Load, 상단 재생 컨트롤러, 좌측 설정 패널, 우측 다중 Visualization, 파생값(CRPS/분산/오차) 계산, 최적화 정책(그리드-메시 분리 셰이머, 로드 시점 일괄 로딩)을 모두 만족하는 데스크탑 앱을 구축한다.

## Success Criteria

- [ ] WeatherBench2 형식 zarr 경로 Import 시 Forecast/GT 자동 판별(`prediction_timedelta` 유무), Init/Valid-time 컨벤션 선택, 앙상블 차원 지정 다이얼로그가 동작한다.
- [ ] GT 시간범위 중복 Import 거부, 허용 범위(어느 하나라도 값이 있는 구간) Load, 무데이터 구간 경고, 결측 회색 표시가 동작한다.
- [ ] 기준시각/기간/리드타임(최대 720h)을 슬라이더+텍스트 입력으로 설정하고 메모리에 로드할 수 있다.
- [ ] 재생 컨트롤러(처음/이전/재생-일시정지/다음/끝/반복, 리드타임 선택, 프레임 인덱스·시각, TimeSlider)가 동작한다.
- [ ] DataSelector 4단 선택(데이터셋/레벨/변수/유도값)이 드롭다운으로 동작하고, GT 단일 항목 취급 규칙을 지킨다.
- [ ] EarthModel 5종(Sphere, EquiangularGrid, Mercator, Robinson, Mollweide) + Label + Colorbar + 호버 위경도/값 표시가 동작한다.
- [ ] 파생값(Ensemble Mean, Variance, SquaredError, CRPS)이 계산되어 표시된다.
- [ ] UI 골격은 `.tscn`, 로직은 C#으로 작성되고, GDExtension 경유 Zarr 로딩이 동작한다.

## Approach (아키텍처)

레이어 3분할: `UI(.tscn)` → `State/Logic(C#)` → `NativeIO(C++ GDExtension + TensorStore)`.

```text
scenes/*.tscn ──signal──▶ scripts/*.cs (AppState, DatasetRegistry, LoadPlanner, PlaybackState)
        ▲                                                    │ TextureLayered 업로드
        └── VisualizationPanel ◀── Visualization(Label + EarthModel 5종 + Colorbar) ◀── DataCache/CacheStore
                                                          ▲
                                              native/zarr_bridge (GDExtension, TensorStore)
```

- 상태 단일 소유: `AppState`가 Dataset 목록, Load 범위, 재생 프레임, 분할 수, 각 Visualization의 DataSelector 선택을 보유. 패널은 구독만 한다.
- IO 경계: C#이 `GCHandle` 고정 버퍼를 제공하고 native가 직접 기록(메모리 복사 최소화, SPEC Implementation Detail 준수).
- 렌더링: 메시(구/평면)는 정적, Fragment Shader가 픽셀별 위경도 역산 → `TextureLayered` nearest 샘플링. 호버 읽기 CPU식은 셰이더와 동일 수식을 C#으로 이중 구현.
- 파생값: 로드 확정 시 C# Compute Shader(또는 CPU 폴백)로 사전 계산 + 캐시. 소규모 검증 후 Compute Shader 확정.

## Steps

### Plan 0. 프로젝트 스캐폴드 — [x] 완료 (2026-11-03, 로그: `agents-logs/20261103-17:56-plan-0-scaffold-godot-sdk-1.md`)

- `project.godot` (Godot 4.7 .NET, 렌더러 Forward+, 데스크탑 윈도우 크기 1600×900), `WeatherVisGodot.csproj` (.NET 8, Godot.NET.Sdk), `.gitignore`(Godot .NET 표준 + `native/build/`, `data/cache/`).
- 디렉토리: `scenes/`, `scripts/Core/`, `scripts/UI/`, `scripts/Viz/`, `shaders/`, `native/`, `tests/`, `data/samples/`, `agents-logs/`.
- 검증: `godot --headless --import` 성공, `dotnet build` 성공. (현재 환경: `godot` 미설치, `dotnet 10.0.401` 확인 — Godot 4.7 .NET 설치가 선행 조건)

### Plan 1. Zarr 브리지 (GDExtension + TensorStore) — [x] 완료 (2026-11-03, C# 검증됨. 네이티브 컴파일 및 실행은 Plan 8에서 검증 완료. 로그: `agents-logs/20261103-18:30-plan-1-zarr-bridge-spike-pending-1.md`)

- 파일: `native/SConstruct`, `native/src/zarr_bridge.h/.cpp`, `native/zarr_bridge.gdextension`, `scripts/Core/ZarrBridge.cs`, `scripts/Core/ZarrSchema.cs`.
- 기능:
  - `open_store(path) → dims[], coords(time/lat/lon/prediction_timedelta/level/…), attrs`, 차원명 정규화(대소문자/`latitude` 대 `lat` 대응표).
  - `read_chunk(var, ranges) → 고정 버퍼에 직접 기록` P/Invoke 바인딩. 좌표계는 Equiangular 전제, 불일치 시 Import 거부 메시지.
  - TensorStore 사용은 [ALLOWED_LIBRARIES.md](ALLOWED_LIBRARIES.md)에 등재済. 추가 필요시 사용자에게 질의 후 추가.
- 검증: 합성 zarr 픽스처(`data/samples/mini_forecast.zarr`, `mini_gt.zarr`)를 브리지 경유로 읽어 차원/값 일치 확인. native 미빌드 환경에서는 `ZarrBridgeMock`(합성 사인파 생성) 폴백으로 UI 개발 병행.

### Plan 2. 데이터셋 모델 + Import — [x] 완료 (2026-11-03, 코어 15/15 검증, 빌드 0 오류. 로그: `agents-logs/20261103-19:10-plan-2-dataset-import-core-verified-1.md`)

- 파일: `scripts/Core/WeatherDataset.cs`, `DatasetRegistry.cs`, `TimeConvention.cs`, `scenes/ImportDialog.tscn`, `scripts/UI/ImportDialog.cs`.
- 기능:
  - `prediction_timedelta` 유무로 Forecast/GT 판별. Init-time convention(`time`=init, valid=`time+prediction_timedelta`) vs Valid-time convention(`time`=valid, init=`time-prediction_timedelta`) 라디오 선택.
  - Forecast 하위 구분: 앙상블 후보 차원 = {time, latitude/lat, longitude/lon, prediction_timedelta/leadtime, level} 제외 나머지. 후보 중 `number`/`realization`/`member` 자동 선택. 없으면 Deterministic.
  - GT 중복 규칙: 기존 GT 커버리지와 겹치는 시간범위 Import 거부(겹치지 않으면 복수 허용). Forecast는 중복 허용.
- 검증: Forecast/GT/Ensemble 픽스처 3종 Import → 타입·앙상블 차원 자동선택 확인, 겹치는 GT 거부 케이스 확인.

### Plan 3. Load 범위 + 메모리 적재 — [x] 완료 (2026-11-03, 회귀 13/13, 빌드 0 오류. 로그: `agents-logs/20261103-1930-plan-3-load-cache-canonical-tests-1.md`)

- 파일: `scripts/Core/LoadPlanner.cs`, `DataCache.cs`, `scenes/DatasetLoadPanel.tscn`, `scripts/UI/DatasetLoadPanel.cs`.
- 기능:
  - GT만 있을 때: 기준시각 + 기간(슬라이더+텍스트 입력 동기화). Forecast 있을 때: + 리드타임 상한(0~720h 클램프).
  - 허용 규칙: "어느 데이터셋 하나라도 값이 있는 구간"이면 Load 가능, 전무 구간은 경고 다이얼로그. 결측 셀은 NaN → 셰이더에서 회색.
  - 적재: 확정 순간 해당 범위의 모든 채널을 CPU 메모리에 일괄 로드(인터랙션 중 분할 로딩 금지, SPEC §3 준수).
- 검증: 부분 결측 구간 Load → 회색 셀 표시, 빈 구간 Load → 경고 확인.

### Plan 4. 재생 상태 + TopBar — [x] 완료 (2026-11-03, 로그: `agents-logs/20261103-1847-plan-4-playback-topbar-core-1.md`)

- 파일: `scripts/Core/PlaybackState.cs`, `AppState.cs`, `scenes/TopBar.tscn`, `scripts/UI/TopBar.cs`.
- 기능: `Initial/Prev/Play-Pause/Next/End/Repeat`, 프레임 인덱스·시각 표시, TimeSlider(슬라이더↔텍스트 동기화), Prediction 리드타임 선택(로드 상한 내). `PlaybackState.current_frame → DataCache.slice(t) → VisualizationPanel` 단방향 흐름.
- 검증: 프레임 이동 시 모든 Visualization 동기 갱신, 반복 재생 루프 확인.

### Plan 5. DataSelector + 파생값 — [x] 완료 (2026-11-04, 회귀 ALL PASS·가우시안 대조·캐시 roundtrip, 빌드 0 오류. 로그: `agents-logs/20261104-19:37-plan-5-dataselector-derived-done-1.md`)

- SPEC 근거: 데이터 선택자는 Dataset Load 이후에 활성화되며 데이터셋 선택, 레벨 선택, 변수 선택, 유도값 선택을 드롭다운으로 제공한다. GT만큼은 개별 데이터셋이 아니라 `GT` 단일 항목으로 선택한다. Deterministic은 `raw`·`SquaredError`를, Ensemble은 `raw(member#)`·`SquaredError(member#)`·`mean`·`variance`·`CRPS`를 제공한다. 유도값은 표출 선택 시 Compute Shader로 계산하거나, 로드 확정 시점에 미리 계산해 캐싱한다(캐시 파일에 저장).
- 순서 사유: SPEC의 GPU 업로드 주체가 DataSelector의 채널 선택이므로(최적화 정책 3), 채널 선택 상태와 파생값 계산을 Visualization보다 먼저 구현한다(사용자 결정 A-5). DataSelectorPanel이 제어할 "선택한 Visualization" 셀은 다음 계획에서 생기므로, Plan 5에서는 셀별 선택 상태를 `AppState`가 기본값으로 보유하고 DataSelectorPanel이 이를 편집한다(프로젝트 Approach의 상태 단일 소유 원칙).
- 파일:
  - `scenes/DataSelectorPanel.tscn`, `scripts/UI/DataSelectorPanel.cs` — 4단 드롭다운(데이터셋/레벨/변수/유도값). 타입별 유도값 옵션 분기, GT 단일 항목 규칙, Ensemble 멤버 미선택 시 거부.
  - `scripts/Core/DerivedMetrics.cs(+ .glsl compute)` — `mean`·`variance`·`SquaredError`·`CRPS` 계산. CRPS 정의: 멤버 경험분포 vs GT 단일값(가우시안 가정 금지, 초안은 정렬 기반 경험식).
  - `AppState`에 셀별 선택 상태(데이터셋·레벨·변수·유도값) 보유 추가.
- 기능·흐름:
  - 로드 확정 시 파생값을 사전계산하고 `data/cache/`에 저장한다. Compute Shader 도입은 후속 최적화 단계에서 교체한다.
  - 타입별 유도값 옵션 분기(GT raw만 / Deterministic raw·SquaredError / Ensemble raw·SquaredError·mean·variance·CRPS).
- 검증:
  - 타입별 드롭다운 옵션 구성을 headless 패널 상태로 확인한다(GT 단일 항목, Deterministic/Ensemble 옵션 분기, 멤버 미선택 거부).
  - 합성 가우시안 픽스처로 mean/variance 해석값 대조, CRPS 단조성(스프레드 증가→CRPS 증가) 확인.

### Plan 6. Visualization + 셰이더 (핵심) — [x] 완료 (2026-11-04, 엔진 스모크 21/21·5종 투영 스크린샷 육안 확인·회귀 §19~22. 로그: `agents-logs/20261104-19:37-plan-6-visualization-shader-done-1.md`)

- SPEC 근거: 오른쪽 패널은 왼쪽 패널 설정에 따라 여러 Visualization을 표출한다. `VisualizationPanel`은 여러 Visualization을 담는 Container이고, 셀인 `Visualization`의 구성은 Label(if set) + EarthModel(Sphere | EquiangularGrid | Mercator | Robinson | Mollweide) + Colorbar이다. `ScreenSplitController`는 LeftPanel > VisualizationConfigurationPanel 소속으로 VisualizationPanel을 얼마나·어떻게 나눌지 정의한다. 최적화 정책상 Fragment Shader가 픽셀의 위경도를 구해 텍스쳐 샘플링하고(샘플러 기본 nearest), 호버도 셰이더와 동일하게 위경도+격자값을 읽는다. GPU 업로드는 DataSelector(Plan 5)의 채널 선택 시 해당 채널 전체 Sequence를 `Texture2DArray`로 1회만 올리고 애니메이션 중 실시간 로딩을 하지 않는다. UI 골격은 `.tscn`, 로직은 C#이다.
- 순서 사유: 표시 채널이 Plan 5의 DataSelector에서 나오므로 Visualization을 뒤에 구현한다(사용자 결정 A-5). 구 Plan 5의 임시 채널 규칙안은 폐기한다.
- 파일:
  - `scenes/VisualizationPanel.tscn`, `scripts/Viz/VisualizationPanel.cs` — 컨테이너. 분할 지정에 따라 셀을 동적 배치한다.
  - `scenes/Visualization.tscn`, `scripts/Viz/Visualization.cs` — 셀. 구성은 Label(if set) + EarthModel + Colorbar.
  - `scenes/ScreenSplitController.tscn`, `scripts/Viz/ScreenSplitController.cs` — 분할 정의 UI. 분할 구성은 행×열 직접 지정이다(사용자 결정 A-3).
  - `scripts/Viz/EarthProjection.cs` — 투영 정/역변환 + 격자 매핑의 C# 이중 구현. 셰이더들과 수식·상수를 공유한다. (기작성분 유지)
  - `scripts/Viz/HoverProbe.cs` — 호버 위치 → 위경도 → 최근접 격자값 계산. 표시 내용은 위경도 값과 그 격자의 값이다.
  - `scripts/Viz/Colorbar.cs` — 값 범위 표시.
  - `shaders/earth_sphere.gdshader`, `earth_equiangular.gdshader`, `earth_mercator.gdshader`, `earth_robinson.gdshader`, `earth_mollweide.gdshader` — 투영별 분리(사용자 결정 A-4). icosphere 인스턴싱 최적화는 생략한다(SPEC에서 선택사항으로 명시).
  - `shaders/colorbar.gdshader` — Colorbar 표시.
  - `AppState`가 분할 지정과 선택된 Visualization을 보유한다(프로젝트 Approach의 상태 단일 소유 원칙).
- 기능·흐름:
  - 분할 변경(ScreenSplitController) → VisualizationPanel이 셀을 재배치한다.
  - 셀의 EarthModel 전환 → 해당 투영 셰이더로 전환된다.
  - GPU 업로드: Plan 5가 정한 채널의 전체 시퀀스를 `Texture2DArray`로 1회 업로드하고, 프레임 이동은 레이어 인덱스 변경만으로 처리한다.
  - 재생 프레임 이동 시 모든 셀은 `PlaybackState` 구독으로 동기 갱신된다.
  - 결측 셀은 회색으로 표시한다.
- 검증:
  - 5종 투영을 에디터 실행 스크린샷으로 육안 확인한다.
  - 호버 표시값과 `DataCache` 직접 조회값이 일치함을 확인한다.
  - 분할 지정(행×열) 변경 시 셀 재배치와 Label·Colorbar 구성을 확인한다.
  - 프레임 이동 시 전체 셀 동기 갱신을 확인한다.
- 선택된 셀 표시는 테두리 강조로 한다(사용자 결정 A-6).

### Plan 7. 설정/도움말, 캐시, 마무리 — [x] 완료 (2026-11-04, 회귀 156/156·스모크 15/15·빌드 0 오류. 로그: `agents-logs/20261104-19:51-plan-7-settings-help-cache-1.md`)

- 파일: `scenes/SettingsDialog.tscn`, `scenes/HelpDialog.tscn`, `scripts/UI/SettingsDialog.cs`, `scripts/UI/HelpDialog.cs`, `scripts/Core/CacheStore.cs`, `tests/` 확장(§23~28: Import 판별, GT 중복, Load 허용, 파생값 단위테스트, 캐시).
- 기능: Settings(캐시 경로·캐시 지우기·최근접 고정 표시), Help(조작법). 회귀는 기존 `RegressionChecks` 하네스(`dotnet run`) 확장으로 수행.
- 검증: 전체 SPEC 체크리스트(§Success Criteria) 대응 시나리오를 엔진 스모크로 1회 + 회귀 156개 전부 통과.

### Plan 8. 네이티브 통합 빌드 및 플랫폼별 실행 문서 — [x] 완료 (2026-11-12, macOS arm64 네이티브·GPU 실행 및 회귀 159/159. 로그: `agents-logs/20261112-16:59-plan-8-native-build-platforms-1.md`)

- TensorStore와 godot-cpp의 재현 가능한 빌드를 구성하고 현재 macOS arm64에서 GDExtension을 컴파일한다.
- 실제 Zarr 샘플의 네이티브 읽기, C# 회귀, Godot 통합 실행을 검증하고 발견한 빌드/연동 오류를 수정한다.
- `README.md`에 Windows/macOS/Linux별 준비, 빌드, 실행, 검증 절차와 실제 검증 범위를 기록한다.
- 실행 이력은 `agents-logs/`에 기록한다.

### Plan 9. 분할·구면 카메라·레벨 선택 및 사이드바 수정 — [x] 완료 (2026-11-12, 회귀 165/165·네이티브/UI 스모크·GPU 및 실제 마우스 입력 검증)

- [x] Rows/Columns 입력 및 실제 셀 배치, 입력 도중 재생성 문제 수정.
- [x] 모든 셀에 동기화되는 구면 회전·줌·초기화와 동일한 호버 좌표 계산 구현.
- [x] 변수별 Level/NoLevel 옵션과 기본값·검증·GT 해석 일치.
- [x] Cell별 설정의 제목을 왼쪽에 배치하고 사이드바 4개 작업 영역을 구분.
- [x] 코어 회귀와 Godot 입력/레이아웃/GPU 실행 검증.

### Plan 10. 구면 뷰를 셀 전체 영역으로 확장 — [x] 완료 (2026-11-12, 가로/세로 셀의 전체 뷰·aspect 검증, headless·GPU 스모크 통과)

- 구면의 1:1 뷰 제한을 해제하고 셀의 실제 가로세로 비율을 사용한다.
- 가로·세로로 긴 셀에서 뷰 크기와 셰이더 aspect를 검증한다.

### Plan 11. Import/Load 리더 연결 수정 — [x] 완료 (2026-11-12, 빌드 오류/경고 0·기존 회귀 ALL PASS; UI 실행 검증은 .NET Godot 부재로 미확인)

- [x] 사용자 승인한 `Main._Ready()` 한 줄로 Load에 Import와 같은 리더 팩토리를 전달한다.
- [x] 빌드 및 기존 회귀 검증 결과를 개발 이력에 기록한다.
- 실제 UI Import/Load 버튼 검증은 시도했으나, PATH의 Godot이 C# 미지원 일반판이므로 실행하지 못했다. `wb2_era5_1440x721_48h.zarr`의 버튼 로드 성공 여부는 .NET Godot에서 추가 확인이 필요하다.

### Plan 12. WB2 다운로드 스크립트 정리 + NeuralGCM 비교 샘플 — [x] 완료 (2026-12-08, 샘플 4종 다운로드·재오픈 검증. 앱 Import/Load는 .NET Godot 부재로 미확인. 로그: `agents-logs/20261208-12:30-plan-12-wb2-download-neuralgcm-samples-1.md`)

- 사용자 결정(2026-12-08): 비교는 NeuralGCM 1.5°(240×121 등각)와 ERA5 1.5°(240×121 등각)로 한다.
  샘플은 초기시각 2020-01-01 00Z 1개, 앙상블+결정론, `temperature`·`geopotential` 13레벨,
  예보 최대 리드타임까지 받는다. ERA5 0.25°는 같은 시각부터 +360h를 6h 간격으로 받는다.
- [x] `data/scripts/download_wb2_48h.py` → `download_wb2.py`로 이름 변경, 예보/GT 자동 판별
  (`prediction_timedelta` 유무), `--base-time`/`--lead-hours`/`--levels`/`--step-hours`,
  시간(리드) 블록 단위 이어쓰기로 RAM 사용 제한, 리드타임 hours 단위 고정 출력,
  블록 타임아웃(`--block-timeout`) + 이어받기(`--resume`).
- [x] `data/scripts/download_samples.sh`: 위 4개 샘플 일괄 다운로드.
- [x] 로컬 픽스처로 스모크 검증, 실제 샘플 다운로드 및 재오픈 검증.
- [x] README의 데이터 받기 절차 갱신, 개발 이력 기록.

## Validation Plan

- `dotnet build` + `godot --headless --import` (스캐폴드/매 단계).
- 픽스처 기반: Import 판별 3종, GT 중복 거부, 빈 구간 경고, 결측 회색, 호버값 일치, 파생값 해석값 대조.
- 수동 E2E: Import → Load → 분할 지정 → 5종 투영 → 재생 → 리드타임 변경 1사이클.
- 최고위험 검증: **Plan 1 브리지 실데이터 읽기**(TensorStore+zarr 실매체). 실패 시 전체 일정 정체이므로 가장 먼저 스파이크로 검증한다.

## Risks / Open Questions

- Risk: C# 안정 Zarr 구현 부재 → GDExtension 필수. 완화: Plan 1을 스파이크 우선, Mock 폴백으로 UI 병행.
- Risk: `Texture2DArray` 대용량(720프레임×고해상도) VRAM. 완화: Load 범위 경고 임계 + 필요시 다운샘플 옵션(Settings).
- Risk: Godot 4.7 .NET 미설치 환경(CI/본機). 가정: 개발機에 Godot 4.7 .NET 설치 후 진행.
- Open: CRPS 공식 확정 필요(경험분포 정렬식 채택 가정). Open: `level`이 복수 차원(pressure+height)인 zarr의 취급 — 첫 번째 비앙상블 후보를 level로 묻는 다이얼로그 확장으로 대응 예정.
- Non-goals: 웹/모바일 대응, WeatherBench2 외 포맷, 구면 icosphere 인스턴싱 최적화(선택사항이므로 제외).

## 개발 이력 규칙

- 각 Plan 실행 시 `agents-logs/{YYYYMMDD}-{hh:mm}-plan-{번호}-{이름}-{중점}-{번호}.md` 기록 ([AGENTS.md](AGENTS.md) 준수).
