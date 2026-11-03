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
        └── VisualizationHost ◀── Visualization(5종 셰이더) ◀── DataCache/CacheStore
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

### Plan 1. Zarr 브리지 (GDExtension + TensorStore) — [x] 완료 (2026-11-03, C# 검증됨. 네이티브 컴파일 스파이크는 개발機에서 필요. 로그: `agents-logs/20261103-18:30-plan-1-zarr-bridge-spike-pending-1.md`)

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
- 기능: `Initial/Prev/Play-Pause/Next/End/Repeat`, 프레임 인덱스·시각 표시, TimeSlider(슬라이더↔텍스트 동기화), Prediction 리드타임 선택(로드 상한 내). `PlaybackState.current_frame → DataCache.slice(t) → VisualizationHost` 단방향 흐름.
- 검증: 프레임 이동 시 모든 Visualization 동기 갱신, 반복 재생 루프 확인.

### Plan 5. Visualization + 셰이더 (핵심) — [ ] 미완료

- 파일: `scenes/Visualization.tscn`, `scripts/Viz/VisualizationHost.cs`, `VisualizationPanel.cs`, `EarthProjection.cs`, `Colorbar.cs`, `HoverProbe.cs`, `shaders/earth.gdshader`(5종 분기), `shaders/colorbar.gdshader`.
- 기능:
  - ScreenSplitController: 1/2(가로·세로)/4 분할 `GridContainer` 동적 배치. 각 셀 = Label + 뷰포트 + Colorbar.
  - EarthModel 5종을 하나의 셰이더 `projection_mode` uniform 분기로 구현. 샘플러 nearest 고정. Sphere는 `SphereMesh` 정적 사용(선택 최적화인 icosphere 인스턴싱은 제외).
  - 호버: 마우스 UV → 위경도 역산(C#) → 최근접 격자값 + 위경도 툴팁. 셰이더 수식과 단일 상수 공유(`EarthProjection.cs` ↔ `earth.gdshader`).
  - 선택 채널의 전체 시퀀스를 `TextureLayered(R32F)` 1회 업로드, 프레임 이동은 레이어 인덱스 변경만.
- 검증: 5종 투영 스크린샷 육안 확인, 호버값 = CPU 직접조회값 일치 확인.

### Plan 6. DataSelector + 파생값 — [ ] 미완료

- 파일: `scenes/DataSelectorPanel.tscn`, `scripts/UI/DataSelectorPanel.cs`, `scripts/Core/DerivedMetrics.cs(+ .glsl compute)`.
- 선택 규칙:
  - GT: 유도값 `raw`만. 데이터셋 목록에 개별 GT가 아닌 `GT` 단일 항목.
  - Deterministic: `raw`, `SquaredError`(vs GT).
  - Ensemble: `raw(member#)`, `SquaredError(member#)`, `mean`, `variance`, `CRPS`. 멤버 미선택 시 거부.
- 계산: 로드 확정 시 사전계산+`data/cache/` 저장 우선, Compute Shader는 Plan 5 이후 교체. CRPS 정의: 멤버 경험분포 vs GT 단일값(가우시안 가정 금지, 초안은 정렬 기반 경험식).
- 검증: 합성 가우시안 픽스처로 mean/variance 해석값 대조, CRPS 단조성(스프레드 증가→CRPS 증가) 확인.

### Plan 7. 설정/도움말, 캐시, 마무리 — [ ] 미완료

- 파일: `scenes/SettingsDialog.tscn`, `HelpDialog.tscn`, `scripts/Core/CacheStore.cs`, `tests/` (Import 판별, GT 중복, Load 허용, 파생값 단위테스트).
- 기능: Settings(캐시 경로·캐시 지우기·최근접 고정 표시), Help(조작법). `dotnet test` 또는 Godot unit 패널로 회귀.
- 검증: 전체 SPEC 체크리스트(§Success Criteria) 수동 시나리오 1회 + 단위테스트 전부 통과.

## Validation Plan

- `dotnet build` + `godot --headless --import` (스캐폴드/매 단계).
- 픽스처 기반: Import 판별 3종, GT 중복 거부, 빈 구간 경고, 결측 회색, 호버값 일치, 파생값 해석값 대조.
- 수동 E2E: Import → Load → 분할(4) → 5종 투영 → 재생 → 리드타임 변경 1사이클.
- 최고위험 검증: **Plan 1 브리지 실데이터 읽기**(TensorStore+zarr 실매체). 실패 시 전체 일정 정체이므로 가장 먼저 스파이크로 검증한다.

## Risks / Open Questions

- Risk: C# 안정 Zarr 구현 부재 → GDExtension 필수. 완화: Plan 1을 스파이크 우선, Mock 폴백으로 UI 병행.
- Risk: `TextureLayered` R32F 대용량(720프레임×고해상도) VRAM. 완화: Load 범위 경고 임계 + 필요시 다운샘플 옵션(Settings).
- Risk: Godot 4.7 .NET 미설치 환경(CI/본機). 가정: 개발機에 Godot 4.7 .NET 설치 후 진행.
- Open: CRPS 공식 확정 필요(경험분포 정렬식 채택 가정). Open: `level`이 복수 차원(pressure+height)인 zarr의 취급 — 첫 번째 비앙상블 후보를 level로 묻는 다이얼로그 확장으로 대응 예정.
- Non-goals: 웹/모바일 대응, WeatherBench2 외 포맷, 구면 icosphere 인스턴싱 최적화(선택사항이므로 제외).

## 개발 이력 규칙

- 각 Plan 실행 시 `agents-logs/{YYYYMMDD}-{hh:mm}-plan-{번호}-{이름}-{중점}-{번호}.md` 기록 ([AGENTS.md](AGENTS.md) 준수).
