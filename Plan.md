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

### Plan 0. 프로젝트 스캐폴드 — [x] 완료 (2026-11-03, 로그: `agents-logs/20261103-1756-plan-0-scaffold-godot-sdk-1.md`)

- `project.godot` (Godot 4.7 .NET, 렌더러 Forward+, 데스크탑 윈도우 크기 1600×900), `WeatherVisGodot.csproj` (.NET 8, Godot.NET.Sdk), `.gitignore`(Godot .NET 표준 + `native/build/`, `data/cache/`).
- 디렉토리: `scenes/`, `scripts/Core/`, `scripts/UI/`, `scripts/Viz/`, `shaders/`, `native/`, `tests/`, `data/samples/`, `agents-logs/`.
- 검증: `godot --headless --import` 성공, `dotnet build` 성공. (현재 환경: `godot` 미설치, `dotnet 10.0.401` 확인 — Godot 4.7 .NET 설치가 선행 조건)

### Plan 1. Zarr 브리지 (GDExtension + TensorStore) — [x] 완료 (2026-11-03, C# 검증됨. 네이티브 컴파일 및 실행은 Plan 8에서 검증 완료. 로그: `agents-logs/20261103-1830-plan-1-zarr-bridge-spike-pending-1.md`)

- 파일: `native/SConstruct`, `native/src/zarr_bridge.h/.cpp`, `native/zarr_bridge.gdextension`, `scripts/Core/ZarrBridge.cs`, `scripts/Core/ZarrSchema.cs`.
- 기능:
  - `open_store(path) → dims[], coords(time/lat/lon/prediction_timedelta/level/…), attrs`, 차원명 정규화(대소문자/`latitude` 대 `lat` 대응표).
  - `read_chunk(var, ranges) → 고정 버퍼에 직접 기록` P/Invoke 바인딩. 좌표계는 Equiangular 전제, 불일치 시 Import 거부 메시지.
  - TensorStore 사용은 [ALLOWED_LIBRARIES.md](ALLOWED_LIBRARIES.md)에 등재済. 추가 필요시 사용자에게 질의 후 추가.
- 검증: 합성 zarr 픽스처(`data/samples/mini_forecast.zarr`, `mini_gt.zarr`)를 브리지 경유로 읽어 차원/값 일치 확인. native 미빌드 환경에서는 `ZarrBridgeMock`(합성 사인파 생성) 폴백으로 UI 개발 병행.

### Plan 2. 데이터셋 모델 + Import — [x] 완료 (2026-11-03, 코어 15/15 검증, 빌드 0 오류. 로그: `agents-logs/20261103-1910-plan-2-dataset-import-core-verified-1.md`)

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

### Plan 5. DataSelector + 파생값 — [x] 완료 (2026-11-04, 회귀 ALL PASS·가우시안 대조·캐시 roundtrip, 빌드 0 오류. 로그: `agents-logs/20261104-1937-plan-5-dataselector-derived-done-1.md`)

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

### Plan 6. Visualization + 셰이더 (핵심) — [x] 완료 (2026-11-04, 엔진 스모크 21/21·5종 투영 스크린샷 육안 확인·회귀 §19~22. 로그: `agents-logs/20261104-1937-plan-6-visualization-shader-done-1.md`)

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

### Plan 7. 설정/도움말, 캐시, 마무리 — [x] 완료 (2026-11-04, 회귀 156/156·스모크 15/15·빌드 0 오류. 로그: `agents-logs/20261104-1951-plan-7-settings-help-cache-1.md`)

- 파일: `scenes/SettingsDialog.tscn`, `scenes/HelpDialog.tscn`, `scripts/UI/SettingsDialog.cs`, `scripts/UI/HelpDialog.cs`, `scripts/Core/CacheStore.cs`, `tests/` 확장(§23~28: Import 판별, GT 중복, Load 허용, 파생값 단위테스트, 캐시).
- 기능: Settings(캐시 경로·캐시 지우기·최근접 고정 표시), Help(조작법). 회귀는 기존 `RegressionChecks` 하네스(`dotnet run`) 확장으로 수행.
- 검증: 전체 SPEC 체크리스트(§Success Criteria) 대응 시나리오를 엔진 스모크로 1회 + 회귀 156개 전부 통과.

### Plan 8. 네이티브 통합 빌드 및 플랫폼별 실행 문서 — [x] 완료 (2026-11-12, macOS arm64 네이티브·GPU 실행 및 회귀 159/159. 로그: `agents-logs/20261112-1659-plan-8-native-build-platforms-1.md`)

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

### Plan 12. WB2 다운로드 스크립트 정리 + NeuralGCM 비교 샘플 — [x] 완료 (2026-12-08, 샘플 4종 다운로드·재오픈 검증. 앱 Import/Load는 .NET Godot 부재로 미확인. 로그: `agents-logs/20261208-1230-plan-12-wb2-download-neuralgcm-samples-1.md`)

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

---

## 2026-12-08 개선 계획 (Plan 13~20)

> 근거: 사용자 개선 요청 9개 항목 + [docs/ADDITIONAL_SPEC.md](docs/ADDITIONAL_SPEC.md) A-13~A-22.
> 의존 순서: 선택 상태 정리(13) → 컨벤션(14) → 비동기 기반(15) → 필요할 때 로드(16) → GPU 계산(17) → UI(18~20).
> 18~20은 13~17과 독립적이라 순서를 바꿔도 된다.

### 가능 여부 검토 요약

| # | 항목 | 가능 여부 | 근거·제약 |
|---|---|---|---|
| 1 | 필요할 때 로드 + 중복 로드 금지 | 가능 | `IZarrReader.ReadF32`가 원점·크기 지정 읽기를 지원하므로 (변수, 레벨, 멤버) 단위로 읽을 수 있다. SPEC §3과 다르므로 A-13으로 기록했다. |
| 2 | 백그라운드 로딩 + 로딩 팝업 | 가능 | 네이티브 브리지가 전역 mutex로 직렬화되어 있어 워커 스레드에서 호출해도 된다. `AppState`는 스레드 안전하지 않으므로, 결과 반영은 메인 스레드에서 한다. TensorStore 호출 한 번은 도중에 멈출 수 없어서 취소는 블록 경계에서 적용된다. 큰 `Texture2DArray` 업로드는 메인 스레드에서 잠깐 끊김이 생길 수 있다. |
| 3 | Init/Valid-time 자동 판별 | 부분 가능 | 단서가 있으면 판별된다(차원명 `init_time`/`valid_time`, CF `standard_name`, 2D `valid_time` 좌표). 현재 받은 NeuralGCM 샘플에는 `units`·`calendar`뿐이라 판별되지 않고, 기본값 Init-time으로 설정된다(A-16, WB2에서는 맞는 값). time 속성을 C#에 넘기려면 네이티브 브리지를 수정하고 다시 빌드해야 한다. |
| 4 | 직접 고르기 전엔 표시 안 함 | 가능 | `ChannelOptions.DefaultSelection`과 `SyncCellsToSplit`의 자동 채움을 없애고, 셀 선택을 nullable로 바꾼다. |
| 5 | Word식 분할 선택기 | 가능 | 4×4 격자 Popup을 `.tscn`으로 만들고 호버로 강조, 클릭으로 적용한다. |
| 6 | 좌측 섹션 접기 | 가능 | Godot 4.5+의 `FoldableContainer`(4.7 포함)로 `SidebarSection.tscn`을 바꾼다. |
| 7 | 영상 플레이어식 TopBar | 가능 | 아이콘 SVG는 저장소에 직접 만든다. `PlaybackState.StepIntervalSec`가 이미 있어서 속도 선택을 바로 연결할 수 있다. |
| 8 | Compute Shader(스레드당 4×4) | 가능 (조건부) | `RenderingDevice`는 Forward+/Mobile에서만 쓸 수 있다(현재 forward_plus). `--headless`에는 RD가 없으므로 회귀 테스트와 headless 실행용으로 CPU 경로를 남긴다. GPU의 SSBO 최대 크기(장비에 따라 128MB 수준)를 넘을 수 있으므로 위도 행 단위로 나눠 dispatch한다. |
| 9 | Derived/Member 분리 | 가능 | `DataSelectorRow.tscn`에 Member 드롭다운을 추가하고 `BuildDerivedItems`를 종류 목록과 멤버 목록으로 나눈다. |

공통 제약: 지금 이 장비에는 .NET 판 Godot이 없다(Plan 11/12와 같은 상황). 그래서 UI·GPU 검증(5~8, 팝업, compute)은 .NET Godot 4.7을 설치하거나 사용자가 직접 실행해야 한다. 코어 로직은 `tests/RegressionChecks`로 검증한다.

### Plan 13. Data Selector 선택 상태 정리 (항목 4, 9) — [x] 완료 (2026-12-08, 회귀 ALL PASS·headless/GPU 스모크 통과·스크린샷 확인. 로그: `agents-logs/20261208-1559-plan-13-selector-explicit-pick-derived-member-1.md`)

- [x] `AppState` 셀 선택을 `ChannelSelection?`로 바꿨다. `SyncCellsToSplit`/`Load`의 기본값 자동 채움과 `ChannelOptions.DefaultSelection`을 삭제했다. 데이터셋이 제거되어 무효가 된 셀은 비운다(A-17).
- [x] 선택 중인 상태는 `Core/ChannelDraft.cs`(순수 C#)가 관리한다. 드롭다운 첫 항목은 "— select —"이고, 모든 항목을 골라야 셀에 채널이 들어간다. 선택지가 하나뿐인 항목(NoLevel, GT의 raw)만 자동으로 채워진다. 상위 항목을 바꾸면 여전히 유효한 하위 선택(같은 변수, 같은 레벨 값, 같은 유도값)은 유지된다.
- [x] UI 순서를 Dataset → Variable → Level → Derived → Member로 바꿨다(레벨 목록이 변수에 따라 달라지므로).
- [x] Member 행을 추가했다(A-22). `BuildDerivedItems`는 종류만, `BuildMemberItems`는 멤버만 반환하고, `RequiresMember`가 멤버 필요 여부를 판단한다. Member 행은 앙상블 데이터셋일 때만 보이고, raw·squared_error일 때만 활성화된다.
- [x] `Visualization`: 선택이 없으면 텍스처를 만들지 않고 "Select data in the Data Selector."를 표시한다.
- [x] 회귀: Load 후 셀이 비어 있음, 초안 단계별 미완성/완성, 집계값 선택 시 멤버 제거, 데이터셋 전환 시 선택 유지, Derived/Member 분기를 검증했다. NativeSmoke는 드롭다운을 사용자처럼 골라서 검증하고, `--screenshot=<path>` 옵션을 추가했다.

### Plan 14. Init/Valid-time 자동 판별 (항목 3) — [x] 완료 (2026-12-08, 회귀 ALL PASS·headless/GPU 스모크·스크린샷 확인. 로그: `agents-logs/20261208-1603-plan-14-convention-detection-dim-alias-1.md`)

- [x] 네이티브: schema JSON의 배열마다 문자열 attrs(`units`, `standard_name`, `long_name` 등)를 `attrs`로 내보낸다. 제어문자 JSON 이스케이프를 보강했고, Linux debug `.so`를 다시 빌드했다. `ZarrArraySchema`에 `Attrs`를 추가했다.
- [x] `Core/ConventionDetector.cs`. 규칙 순서:
  ① time 축 이름이 `init_time`/`forecast_reference_time`이면 Init, `valid_time`이면 Valid.
  ② time의 `standard_name`이 `forecast_reference_time`이면 Init.
  ③ (time, lead)에 걸친 `valid_time` 좌표가 있으면 Init.
  ④ `long_name`에 init/reference/issue가 있으면 Init, valid/verif가 있으면 Valid.
  ⑤ 해당 없으면 Init(추정).
- [x] 이름 매핑 수정:
  - `forecast_reference_time`을 리드타임 축에서 시간 축으로 옮겼다(CF 정의).
  - `forecast_period`를 리드타임 축으로 추가했다.
  - Import는 고정 이름(`time`, `prediction_timedelta`)이 아니라 역할로 좌표를 찾는다(`DimNames.FindCoord`).
  - 위경도가 없는 2D 좌표(`valid_time(time, lead)` 등)는 변수 목록에서 제외한다(`IsDataVariable`).
- [x] `ImportDialog`: "Time convention: Init-time (detected/estimated: 근거)" 라벨을 두고, 바꾸는 UI는 접힌 `FoldableContainer`에 넣었다. GT는 표시하지 않는다. 경로를 입력만 하고 Import를 누르면 그 자리에서 판별한다.
- [x] 합성 픽스처(`mini_forecast`/`mini_ensemble`)의 time에 `long_name: "valid time"`을 추가했다. 실제로 그렇게 만들어진 데이터이고, `tools/make_fixtures.py`와 Mock도 일치시켰다.
- [x] 회귀: 규칙별 합성 스키마, NeuralGCM과 같은 attrs → Init(추정), 별칭, 역할 기반 Import(`forecast_reference_time` 축 스토어). 스모크: 네이티브 attrs 전달, 실제 NeuralGCM → Init(추정), 다이얼로그 표시.

### Plan 15. 백그라운드 작업 기반 + 로딩 팝업 (항목 2) — [x] 완료 (2026-12-08, 회귀 ALL PASS·headless/GPU 스모크·스크린샷 확인. 로그: `agents-logs/20261208-1608-plan-15-background-jobs-loading-popup-1.md`)

- [x] `UI/JobRunner.cs`(Main.tscn의 노드). 동작 방식:
  - 작업은 `Task.Run`(스레드 풀)에서 실행한다. `await` 이후는 Godot 동기화 컨텍스트에 의해 메인 스레드에서 이어진다.
  - 진행률은 `Progress<JobProgress>`로 메인 스레드에 전달된다.
  - 한 번에 작업 하나만 실행한다.
  - 짧은 작업에서 팝업이 깜빡이지 않도록, 입력은 즉시 막고 팝업은 150ms 뒤에 띄운다.
  - 다이얼로그(Import)에서 시작한 작업은 그 다이얼로그 위에 팝업을 띄운다.
- [x] `Core/JobProgress.cs`(순수 C#): 진행률(0..1, 모르면 NaN → 스피너)과 단계 문구.
- [x] `scenes/LoadingPopup.tscn` + `UI/LoadingPopup.cs` + `UI/Spinner.cs`:
  - 모달 Window에 단계 라벨, 회전 표시, 진행 바, 취소 버튼을 둔다(A-15).
  - 창의 X 버튼도 취소로 동작한다.
  - 취소하면 "Cancelling…"을 표시하고, 현재 블록이 끝날 때까지 기다린다.
- [x] 적용 대상:
  - Import: 스토어 열기와 좌표 읽기는 `DatasetRegistry.Build`(워커)에서, 등록은 `Add`(메인)에서 한다.
  - Import 다이얼로그의 스키마 조사(probe).
  - Load: `AppState.PrepareLoad`(워커: 새 DataCache·DerivedStore 생성, 변수 단위 취소 확인)와 `CommitLoad`(메인: 교체 후 이벤트 발생)로 나눴다.
- [x] `DerivedStore.Precompute`를 (registry, cache, outcome, ct) 입력으로 바꿔 워커에서 실행한다. 덤으로 파생값이 LoadChanged 이벤트 전에 준비되도록 순서도 바뀌었다(이전에는 이벤트 뒤에 계산되어, 셀이 파생값을 처음 그릴 때 비어 있을 수 있었다).
- [x] 회귀:
  - 취소된 Load가 OperationCanceledException을 던지고 상태가 그대로인지.
  - 워커 스레드의 Prepare가 실제 상태를 건드리지 않는지.
  - Commit 1회에 LoadChanged가 1회 발생하는지.
  - 진행률 보고, Build/Add 분리와 Add의 GT 중복 재검사.
- [x] 스모크: 느린 리더로 Load 버튼을 누르면 팝업이 표시되고, 취소 시 이전 로드가 유지되며, 정상 Load는 커밋된다.

### Plan 16. 필요할 때 로드 + 공유 저장소 + LRU (항목 1) — [x] 완료

- [x] Load 버튼은 `LoadPlanner.Plan` + 타임라인 재구성만 하고 데이터는 읽지 않는다(A-13). 이전 Load의 데이터는 범위가 바뀌므로 모두 비운다.
- [x] `Core/ChannelStore.cs`(`DataCache` 대체):
  - 키 `SliceKey(datasetId|GT, var, levelValue, member|Aggregate(kind))`.
  - 값: 표준 축 `[Time, Lead, Lat, Lon]`의 float 배열, 참조 카운트(사용 중인 셀 수), 마지막 사용 시각.
  - 키가 같으면 셀 여러 개가 하나를 공유한다.
- [x] 적재 규칙(A-13):
  - raw는 (변수, 레벨, 선택한 멤버)만 읽는다.
  - squared_error는 해당 멤버 + GT 슬라이스를 쓰며, GT 슬라이스는 GT raw 셀과 공유한다.
  - mean/variance/CRPS는 시간 블록마다 전체 멤버를 읽어 계산하고 버린 뒤 결과만 남긴다. 피크 메모리를 블록 크기로 제한하기 위해서다.
- [x] GPU도 같은 키(+리드)로 `Texture2DArray`를 공유한다. 셀은 참조만 들고, 마지막 참조가 풀리면 텍스처를 해제한다.
- [x] LRU(A-14): 참조 0인 항목만 내린다. 한도는 시스템 RAM 25%(`OS.GetMemoryInfo()["physical"]`)로 하고, `SettingsDialog`에 한도 입력을 추가한다.
- [x] `DataCache`·`DerivedStore.Precompute`의 Load 시 전체 적재 경로를 삭제하고, 이에 기대는 테스트를 옮긴다.
- [x] 회귀:
  - 같은 채널 두 셀 → 읽기 1회, 저장 항목 1개.
  - 멤버 raw → 그 멤버만 읽음.
  - CRPS 후 멤버 배열이 남지 않음.
  - 한도를 넘으면 참조 0 항목만 축출됨.
- 구현 메모:
  - 키는 `SliceKey(datasetId, var, 데이터셋 레벨 위치, kind, member)`이다. GT 선택은 GT 데이터셋마다 키 하나로 펼친다.
  - 값 레이아웃은 `[T, L, H, W]`다. 참조 카운트 대신 셀이 보여 주는 키를 고정(pin)한다.
  - 읽기는 `SliceReader`, 계획·계산은 `ChannelLoader`, 프레임→슬라이스 매핑은 `ChannelView`, GPU 공유는 `ChannelTextureCache`, 셀 선택 시 로드는 `ChannelLoadCoordinator`가 맡는다.
  - 디스크 캐시는 Plan 17에서 채널 단위로 다시 붙인다.

### Plan 17. 유도값 Compute Shader + 디스크 캐시 (항목 8) — [x] 완료

- [x] `shaders/derived_metrics.glsl`(GLSL compute):
  - `local_size_x=8, local_size_y=8`이고, 각 invocation이 4×4 픽셀 블록을 처리한다(그룹당 32×32픽셀).
  - push constant로 `H, W, M, row_offset, kind`를 넘긴다.
  - 커널: mean, variance(모분산), squared_error, CRPS(경험식 `mean|x-y| - 0.5·mean|xi-xj|`, 기존 `DerivedMetrics`와 같은 식). NaN은 전파한다.
- [x] `Core/GpuDerived.cs`: 워커 스레드에서 `RenderingServer.CreateLocalRenderingDevice()`를 사용한다. 입력이 `maxStorageBufferRange`를 넘으면 위도 행 단위로 나눠 dispatch하고 결과를 읽어 온다. RD가 없으면(headless/Compatibility) 기존 CPU `DerivedMetrics`로 대체한다.
- [x] 디스크 캐시(A-21): 키는 (데이터셋 경로, 변수, 레벨, kind, 멤버, Load 시간 범위, 리드 범위) 해시다. 기존 `CacheStore`/`WVD1` 형식을 채널 단위 파일로 바꾸고, 캐시가 있으면 계산을 생략한다.
- [x] 검증:
  - CPU 결과와 GPU 결과가 1e-5 상대오차 이내로 일치(GPU 환경).
  - 위도 행 분할 경계(H가 4의 배수가 아닌 경우)에서도 일치.
  - 캐시 적중 시 계산 0회.
- 구현 메모:
  - GPU 백엔드는 Godot API가 필요해서 `Core`가 아니라 `scripts/Viz/GpuDerivedCompute.cs`에 뒀다.
  - Core에는 인터페이스 `IDerivedCompute`와 CPU 참조 구현(`Core/DerivedCompute.cs`)을 뒀다.
  - Godot에 `maxStorageBufferRange` 조회 API가 없어서, 분할 기준은 Vulkan이 보장하는 최솟값 2^27 바이트로 고정했다. 행 분할 시 위도 행 묶음을 연속 버퍼로 다시 포장한다.
  - 디스크 캐시는 `Core/DerivedDiskCache.cs`(WVD2, `<hash>.bin`, 임시 파일 후 rename)다.

### Plan 18. 좌측 패널 섹션 접기 (항목 6) — [x] 완료

- [x] `SidebarSection.tscn`을 `FoldableContainer` 기반으로 바꾸고, 섹션 제목(Data Import / Data Load / Screen Split / Data Selector)을 container title로 옮긴다. 각 패널 안의 `HeaderLabel`은 없앤다.
- [x] 접힘 상태는 세션 동안 유지한다. Data Selector의 셀별 블록은 A-11(제목을 왼쪽에)을 유지하고, 접기는 섹션 단위로 한다.
- [x] 검증: 각 섹션을 접으면 제목 줄만 보이고, ScrollContainer 높이가 갱신되는지 확인한다.

### Plan 19. 화면 분할 컨트롤 개선 (항목 5) — [x] 완료

- [x] `ScreenSplitController.tscn`: 한 행에 `Rows [n] × Cols [n]` SpinBox 두 개 + 격자 버튼을 둔다. Projection 행은 그대로 둔다.
- [x] `scenes/SplitGridPicker.tscn`(PopupPanel): 4×4 셀 격자(A-18)를 둔다. 호버하면 좌상단부터 해당 칸까지 강조하고, 하단에 "2 × 3" 라벨을 표시한다. 클릭하면 `AppState.SetSplit` 후 닫는다. 현재 분할은 다른 색으로 표시한다.
- [x] 검증: 호버·클릭으로 분할이 바뀌는지, SpinBox와 양방향으로 동기화되는지 확인한다.
- 구현 메모: 키보드 조작(방향키로 이동, Enter/Space로 선택)도 넣었다. 격자 그리기와 입력은 `scripts/UI/SplitGridPicker.cs` 한 클래스에서 처리한다.

### Plan 20. TopBar 플레이어 개선 (항목 7) — [x] 완료

- [x] `assets/icons/*.svg`(직접 작성): first/prev/play/pause/next/last/repeat.
- [x] `TopBar.tscn` 재구성:
  - [메뉴] 행.
  - [아이콘 버튼들 | 프레임 `12 / 61` | 시각 | 리드 | 속도] 한 행.
  - 아래에 전체 폭 타임라인. 프레임마다 눈금이 있고 드래그 시 프레임 단위로 스냅된다.
- [x] 속도 선택(0.5/1/2/4/8 fps → `StepIntervalSec`).
- [x] 단축키(`_UnhandledInput`, LineEdit 포커스 중에는 무시): Space 재생/일시정지, ←/→ 한 프레임 이동, Home/End.
- [x] 타임라인 호버 툴팁: 마우스 x를 프레임으로 바꿔 시각을 표시한다.
- [x] 검증: 버튼·단축키·스냅·툴팁 동작과 재생 속도를 확인한다.
- 구현 메모:
  - SPEC 구조(ControlButtons에 리드 포함 / ControlInfo / TimeSlider)는 노드 그룹으로 유지했다.
  - 프레임 번호 입력은 1-based로 통일했다(표시 "n / N"과 같게).
  - R 키로 Repeat를 토글하는 기능을 추가했다.
  - 버튼은 포커스를 받지 않게 해서 Space가 마지막에 누른 버튼을 다시 누르지 않는다.

### Plan 21. 예보 재생 2모드 + 시간 바 2개 (A-23) — [x] 완료

- [x] `PlaybackState` 재설계:
  - 모드(리드 고정 / 초기화 고정), 현재 시각(현재 바), 관측 시각(= 초기화 시각, 관측 바), 리드(= 현재 − 관측).
  - 리드 고정이면 현재 바 프레임은 Load 범위의 유효시각 합집합이고, 관측 = 현재 − 고정 리드다.
  - 초기화 고정이면 현재 바 프레임은 [초기화, 초기화 + Lead cap] 안의 모든 시각이다.
  - 관측 바를 드래그하면: 리드 고정은 현재 바가 같은 간격으로 이동하고, 초기화 고정은 현재 바가 리드 0h로 돌아간다.
  - Load 직후에는 초기화 고정 + Load 범위의 첫 초기화 시각이다. GT만 있으면 모드 없이 단순 재생한다.
  - Lead 선택 API(`LeadOptions`, `SelectLead`)를 없앤다.
- [x] `LoadPlanner`: 예보가 있으면 GT와 Valid-time 예보의 데이터 범위를 Load 끝 + Lead cap까지 넓힌다. 초기화 고정 재생 구간의 GT가 회색이 되지 않게 하기 위해서다. 프레임(리드 고정)은 그대로 Load 범위다.
- [x] `ChannelView`·`ChannelTextureCache`·`Visualization`:
  - 프레임마다 리드를 받는다.
  - 텍스처 키는 (채널, 모드 키 = 고정 리드 또는 고정 초기화 시각, 데이터 세대)다.
  - 같은 모드 안에서 프레임을 이동하면 레이어만 바꾼다.
- [x] TopBar:
  - Lead 드롭다운을 없애고 모드 토글 버튼과 리드 라벨("+36h")을 둔다.
  - 같은 시간축을 쓰는 바 두 개(현재 바와 관측 바)를 둔다. 각각 자기 눈금(프레임 시각 / 초기화 시각)이 있고, 드래그하면 눈금에 스냅되며, hover하면 시각 툴팁을 보여 준다.
- [x] 검증:
  - 회귀: 모드별 프레임, 관측과 리드 계산, 토글, 관측 바 이동 규칙, GT 확장 범위.
  - 스모크: 실제 ERA5 + NeuralGCM에서 초기화 고정 재생 시 모든 프레임에 데이터가 있는지 확인한다.
  - 스크린샷.

### Plan 22. Load 범위 재정의 + GT 격자 맞춤 + Load 패널 날짜·도움말 (A-24, A-25, A-26) — [x] 완료

- [x] LoadPlanner: Load 범위 = 화면의 유효시각 범위(A-26). Plan 21의 GT·Valid-time 예보 범위 확장을 되돌린다.
- [x] 재생:
  - 현재 바 프레임은 두 모드 모두 Load 범위의 유효시각이다.
  - 초기화 후보는 Load 범위에 결과가 하나라도 있는 예보다.
  - Load 직후 관측 바는 Start 직전의 예보에 놓는다.
  - 초기화 고정에서 관측 바를 옮기면 현재 바는 그 예보 결과가 있는 첫 프레임으로 간다.
- [x] CRPS·squared_error: GT 격자가 다르면 면적 가중 평균으로 예보 격자에 맞추고, 셀 라벨로 안내한다(A-24). 디스크 캐시 버전을 올려 예전의 NaN 결과를 버린다.
- [x] Load 패널(A-25):
  - Coverage·Start·끝 시각을 날짜로 표시하고, Start는 날짜로 입력받는다.
  - 범위의 뜻을 설명하는 도움말 토글을 둔다.
- [x] 검증:
  - 회귀 테스트.
  - 실제 ERA5(240, 1440) + NeuralGCM 앙상블에서 Start를 06시로 둔 경우와 격자가 다른 경우의 mean·variance·CRPS.
  - 헤드리스·GPU 스모크와 스크린샷.

### Plan 23. 재생 모드별 Load (A-27) — [x] 완료

- [x] `LoadRequest`: Start·End(= Start + Duration)와 모드(예보 고정 / 리드 고정), 고정할 예보 시작 시각, 고정할 리드, 재생 위치. Lead cap은 없앤다.
- [x] `LoadPlanner`: 모드별로 계획한다.
  - 예보 고정: Start 직전(같은 시각 포함)에 시작한 예보 하나를 고른다(없으면 가장 이른 예보). 리드는 첫 리드(> 0)부터 Duration까지이고(720h 상한), GT는 같은 구간이다.
  - 리드 고정: 리드 N(> 0)을 고정하고, 각 시각 t ∈ [Start, End]에 대해 t − N에 시작한 예보의 결과를 쓴다. GT는 [Start, End]다.
  - 프레임은 예보 결과 시각의 합집합이다(예보가 없으면 GT 시각).
  - 리드 0h는 올리지 않는다.
- [x] `PlaybackState`
  - 모드 전환이나 예보 고정에서 관측 바 이동처럼 다시 올려야 하는 변경은 `ReloadRequested`로 요청한다. 상태는 다시 올린 결과를 확정할 때 바뀐다.
  - 리드 고정에서 관측 바를 옮기면 현재 바만 따라 움직인다.
- [x] `AppState.RequestFor(change)`, 동기 `ReloadPlayback`(하니스용). Main은 `ReloadRequested`를 받아 백그라운드 작업(로딩 팝업)으로 다시 올린다. 취소하면 이전 상태를 유지한다.
- [x] Load 패널: Lead cap 행을 없애고, 도움말을 모드별 의미로 다시 쓴다. HelpDialog도 고친다.
- [x] 검증: 회귀, 실데이터 재현(ERA5 + NeuralGCM 앙상블), 헤드리스·GPU 스모크, 스크린샷.

### Plan 24. netCDF 읽기 + 샘플 netCDF 변환 (A-28, A-29) — [x] 완료 (2026-12-09, 네이티브 parity 8/8·C# Import 8/8·회귀 ALL PASS. NativeSmoke는 Godot 4.7 .NET 부재로 미실행. 로그: `agents-logs/20261209-1232-plan-24-netcdf-static-link-convert-1.md`)

- [x] 네이티브: `native/cmake/netcdf_static.cmake`에서 HDF5 1.14.6·netcdf-c 4.9.3을 ExternalProject로 정적 빌드(zlib은 TensorStore가 빌드한 것을 공유)하고 `weather_vis_zarr`에 링크한다.
- [x] 네이티브: `wz_open`이 경로가 파일이면 netCDF(`nc_open`)로 연다. `wz_schema_json`/`wz_read_f32`/`wz_read_f64`는 같은 C ABI로 netCDF 변수(차원 이름·dtype·문자열 속성·`time` units)를 내보낸다(`native/src/netcdf_backend.cpp`).
- [x] C#: Import 다이얼로그가 디렉터리(zarr)와 `.nc` 파일을 모두 고를 수 있게 한다(FileDialog OPEN_ANY). Dataset 이름은 기존처럼 파일 이름 그대로다.
- [x] 변환: `data/scripts/zarr_to_netcdf.py`(zarr 배열 단위 복사 + netCDF4, zlib 압축, zarr 청크 유지) 추가, `requirements-data.txt`에 `netCDF4` 추가. `data/samples`의 zarr 8종을 전부 `.nc`로 변환했다(zarr 유지).
- [x] 검증: 네이티브 빌드, zarr/netCDF 값 일치(네이티브 ctypes), C# `DatasetRegistry.Build` Import, 기존 회귀. `NativeSmoke`에 netCDF parity 검사 추가.

### Plan 25. 평면 확대·축소·이동 (A-31) — [x] 완료 (2026-12-09, 회귀 ALL PASS(확대·이동 13항목)·빌드 오류 0. NativeSmoke/실제 마우스 조작은 Godot 4.7 .NET 부재로 미실행. 로그: `agents-logs/20261209-1320-plan-25-flat-zoom-pan-shared-1.md`)

- [x] `scripts/Core/MapView.cs`: 화면 UV → 지도 UV(`중심 + (UV − 0.5) / 배율`), 마우스 위치 고정 확대, 드래그 이동, 1~32배·지도 끝 제한.
- [x] `AppState`: 공유 `MapView` + `MapViewChanged`, `ZoomMapAt`/`PanMap`/`ResetMapView`. 투영을 바꾸면 전체 지도로 초기화.
- [x] 평면 셰이더 4종: `map_zoom`/`map_center` 유니폼과 `map_uv()`로 같은 변환. 구면 셰이더는 그대로.
- [x] `Visualization`: 평면에서 휠 확대·드래그 이동·더블클릭 초기화, 호버 위경도도 같은 변환으로 계산. 안내 문구, HelpDialog, README.
- [x] 검증: 회귀(MapView 수식·AppState 공유·호버 역변환), NativeSmoke에 셀별 셰이더 파라미터 공유 검사 추가.
- [x] 후속(A-32): 터치패드 두 손가락 스크롤·핀치도 확대·축소(평면·구면). `scripts/Core/ZoomSteps.cs`.

### Plan 26. 같은 변수 컬러 스케일 통일 옵션 (A-33) — [x] 완료 (2026-12-09, 회귀 ALL PASS(신규 8항목)·빌드 오류 0. NativeSmoke는 Godot 4.7 .NET 부재로 미실행. 로그: `agents-logs/20261209-1350-plan-26-unified-color-scale-1.md`)

- [x] `scripts/Core/ColorScale.cs`: 셀별 자기 범위 → 표시 범위. 켜면 raw/mean을 변수 이름으로 묶어 합친 범위.
- [x] `AppState.UnifyColorScale` + `UnifyColorScaleChanged`(기본 꺼짐).
- [x] `Visualization`: `OwnRange`, `DisplayRange`, `ApplyColorRange`(컬러바 + 셰이더 v_min/v_max), `OwnRangeChanged`.
- [x] `VisualizationPanel.ApplyColorScales`: 셀 범위가 바뀌거나 옵션이 바뀌면 모든 셀의 표시 범위를 다시 정한다.
- [x] `DataSelectorPanel`: 맨 위 체크박스 `UnifyColorCheck`. HelpDialog, README.
- [x] 검증: 회귀(묶는 규칙·제외 대상·멤버 포함·기본값), NativeSmoke(ERA5 50hPa + NeuralGCM 1000hPa temperature를 체크박스로 켜고 끄기).

### Plan 27. macOS 내보내기 준비 (universal 템플릿 + arm64 dylib, ad-hoc 서명) — [x] 완료 (2026-12-10, 헤드리스 내보내기 오류 0·내보낸 앱 실행 오류 0·dylib 로드 확인. 로그: `agents-logs/20261210-1135-plan-27-macos-export-arm64-release-1.md`, `agents-logs/20261210-1837-plan-27-macos-export-fix-errors-2.md`, `agents-logs/20261210-1850-plan-27-macos-export-native-lib-path-3.md`)

- [x] ~~`export_presets.cfg` macOS 프리셋 아키텍처 `universal` → `arm64`~~ → 공식 템플릿에 `godot_macos_release.arm64`가 없어 `universal`로 되돌림.
- [x] `native/build/macos/arm64/template_release/weather_vis_zarr.dylib` 빌드(`cmake-release`).
- [x] 서명: ad-hoc(프리셋 identity 비움, 공증 꺼짐). 팀원 1명에게만 전달하는 학기 프로젝트용.
- [x] `WeatherVisGodot.sln` 추가(없으면 C# 내보내기 실패).
- [x] `native/zarr_bridge.gdextension`: macOS 항목에서 아키텍처 태그 제거(`macos.debug`/`macos.release` → arm64 dylib). x86_64 항목이 없는 파일을 가리켜 dylib이 앱에 전혀 안 들어갔다.
- [x] `scripts/Core/NativeZarrReader.cs`: 내보낸 앱에서 번들 안 dylib(`Contents/Frameworks`, Linux/Windows는 실행 파일 옆)을 찾도록 수정. 못 찾아서 조용히 mock 데이터로 넘어가고 있었다. `Main`이 시작 시 찾은 경로를 출력.
- [x] `scenes/Main.tscn`: SidebarSection 인스턴스 4곳에 `[editable path=...]` 추가(내보낸 앱에서 자식 패널이 사라져 `Main._Ready`가 실패).

### Plan 28. macOS 미리보기 스타일 기상 앱 아이콘 제작 및 적용 — [x] 완료 (2026-12-10, SVG/ICNS 생성 및 32~1024px 렌더링·ImageIO 디코딩 검증. 로그: `agents-logs/20261210-1827-plan-28-app-icon-preview-weather-1.md`)

- [x] `assets/icons/app_icon.svg` 제작: macOS 미리보기(Preview) 스타일(흰 테두리 squircle 카드 + 우하단 금속 베젤·다크 핸들 확대경)에 기상 정보 시각화(WeatherVis Viridis 컬러맵 기반 기상장, 위경도 격자, 등압선, 해·구름, 미니 컬러바, 렌즈 내부 확대된 등각 격자 셀과 저기압 바람 유선) 결합. Godot ThorVG 호환을 위해 `<filter>`/`<text>` 미사용.
- [x] `assets/icons/app_icon.icns` 생성: `app_icon.svg`를 `rsvg-convert`로 10개 해상도(16×16 ~ 512×512@2x) 벡터 래스터화 후 Apple 표준 ICNS 컨테이너로 패키징.
- [x] `project.godot`(`config/icon`, `config/macos_native_icon`) 및 `export_presets.cfg`(macOS 프리셋 `application/icon`)에 앱 아이콘 설정 반영.

### Plan 29. 유도값 컬러 스케일 통일 + 같은 레벨 기준 (A-34) — [x] 완료 (2026-12-18, 회귀 ALL PASS(컬러 통일 16항목)·빌드 오류 0. NativeSmoke는 Godot 4.7 .NET 부재로 미실행. 로그: `agents-logs/20261218-1524-plan-29-derived-color-scale-per-level-1.md`)

- [x] `ColorScale`: 그룹 키에 레벨 추가. raw/mean 그룹(변수+레벨), 유도값 그룹(변수+레벨+종류).
- [x] `ChannelOptions.LevelLabel`: 셀 선택의 레벨 값을 데이터셋 간 비교 가능한 문자열로.
- [x] `AppState.UnifyDerivedColorScale` + 이벤트(기본 꺼짐), `Visualization.OwnRange`에 레벨 포함.
- [x] `DataSelectorPanel`: 두 번째 체크박스 `UnifyDerivedColorCheck`. 문구·HelpDialog·FROM_SOURCE 갱신.
- [x] 검증: 회귀(레벨 분리·종류 분리·체크박스 독립), 빌드.

### Plan 30. Linux 내보내기 (x86_64, release) — [x] 완료 (2026-12-18, 헤드리스 내보내기 종료 코드 0·ERROR 0, 내보낸 앱 실행 ERROR 0·네이티브 .so 로드 확인. 로그: `agents-logs/20261218-15:31-plan-30-linux-export-debug-so-1.md`)

- [x] ~~네이티브 `template_release` 빌드~~ → 사용자 지시로 중단. C++ 변경이 없어 기존 `template_debug` .so를 `native/build/linux/x86_64/template_release/`에 복사해 사용.
- [x] 헤드리스 내보내기: Godot 4.7.2 .NET(Godots flatpak 설치본, `XDG_DATA_HOME`으로 템플릿 위치 지정) + `linux_release.x86_64`, 프리셋 `Linux`.
- [x] 내보낸 앱 실행 확인: ERROR 0, `Native reader library: .../weather_vis_zarr.so`(mock 폴백 아님), `Derived compute: GPU`.

### Plan 30. Windows x86_64 네이티브 빌드 및 내보내기 — [x] 완료 (2026-12-18, debug/release DLL 빌드·회귀 ALL PASS·NativeSmoke는 WB2 실데이터 필요 구간 직전까지 통과·내보낸 exe 실행 및 DLL 로드 확인. 로그: `agents-logs/20261218-1734-plan-30-windows-build-export-1.md`)

- [x] `native/CMakeLists.txt`: MSVC 런타임을 전부 정적(/MT)으로 통일(`CMAKE_MSVC_RUNTIME_LIBRARY`, `ABSL_MSVC_STATIC_RUNTIME`). godot-cpp만 /MT라 링크 실패했다.
- [x] `native/cmake/netcdf_static.cmake`: MSVC에서 `/D_STATIC_INLINE_UCRT_FUNCTIONS=1`(netcdf-c의 `fstat`→`_fstat64` 치환이 정적 CRT와 중복 정의).
- [x] `export_presets.cfg`: Windows Desktop 프리셋(x86_64, 출력 `../WeatherVisGodot-windows/`).
- [x] `scripts/NativeSmoke.cs`: netCDF parity의 `mini_ensemble` Import에 앙상블 차원 `number` 지정(Plan 24 이후 한 번도 실행되지 않아 실패하던 검사).
- [x] FROM_SOURCE.md Windows 절차에 NASM, `PYTHONUTF8=1` 추가.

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
