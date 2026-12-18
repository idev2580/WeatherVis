# 2026-12-08 15:48 — Plan 13~20 개선 요청 가능 여부 검토 및 계획 수립

## 요청
사용자 개선 요청 9개 항목: 필요할 때 로드 + 중복 로드 금지, 백그라운드 로딩 팝업, 컨벤션 자동 판별,
선택 전 표시 금지, Word식 분할 UI, 좌측 섹션 접기, 플레이어 UI, Compute Shader(스레드당 4×4), Derived/Member 분리.
먼저 가능 여부를 확인하고, 그 다음 계획을 세운다.

## 조사한 코드
- `AppState.Load`: Load 시 모든 데이터셋의 모든 변수를 동기 적재 → `DerivedStore.Precompute`(CPU)로 모든 조합을 미리 계산.
- `AppState.SyncCellsToSplit` / `ChannelOptions.DefaultSelection`: 셀을 기본 채널로 자동 채움 → 항목 4의 원인.
- `ChannelOptions.BuildDerivedItems`: 멤버마다 raw/squared_error 항목을 펼쳐서 만듦 → 항목 9의 원인.
- `ImportDialog`: 컨벤션 수동 선택. 네이티브 브리지는 time의 `units`만 C#에 전달.
- 샘플 attrs: NeuralGCM time에는 `units`·`calendar`만 있음 → 자동 판별 단서 없음(기본값 Init 적용 대상).
- `zarr_bridge.cpp`: 전역 mutex로 호출이 직렬화됨 → 워커 스레드에서 호출 가능.
- `project.godot`: forward_plus → RenderingDevice compute 사용 가능. headless에서는 사용 불가.
- 이 장비에는 .NET Godot이 없음. Linux 네이티브 `.so`는 빌드되어 있음.

## 사용자 결정 (ADDITIONAL_SPEC A-13~A-22로 기록)
- 적재 단위: (데이터셋, 변수, 레벨). 앙상블은 선택한 멤버만 올리고, 집계값은 계산하는 동안만 전체 멤버를 올린 뒤 결과만 남긴다.
- 해제: LRU, 기본 한도는 시스템 RAM 25%.
- 판별 실패 시: Init-time 기본값 + 변경 가능("추정"으로 표시).
- 유도값: 선택 시 GPU 계산 + 디스크 캐시 유지.
- 로딩 팝업: 모달 + 취소.
- 분할 최대 4×4 유지.
- 플레이어 추가 기능: 재생 속도, 단축키, 타임라인 호버 시각.

## 결과
- `Plan.md`에 가능 여부 표와 Plan 13~20을 추가했다.
- `docs/ADDITIONAL_SPEC.md`에 A-13~A-22를 추가했다.
- 코드 변경 없음.
