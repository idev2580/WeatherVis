# Plan 29 — 유도값 컬러 스케일 통일 + 같은 레벨 기준 (A-34)

## 요청
Heatmap 컬러 스케일 맞추기를 raw/mean뿐 아니라 CRPS끼리, uncertainty(variance)끼리, error metric끼리도 —
같은 채널(변수)·같은 고도(레벨)일 때 — 맞출 수 있게.

## 사용자 결정 (A-34, docs/ADDITIONAL_SPEC.md에 기록)
- raw/mean도 **같은 레벨만** 묶는다(A-33의 "레벨 무관"을 변경).
- squared_error·variance·CRPS는 **종류별로 따로** 묶는다(변수+레벨+종류).
- 체크박스는 **따로** 둔다(raw/mean용, 유도값용). 둘 다 기본 꺼짐.

## 변경
- `scripts/Core/ColorScale.cs`: `CellRange`에 `Level`(레벨 값 텍스트) 추가. `Resolve(cells, unifyRaw, unifyDerived)`;
  그룹 키 = raw/mean: 변수+레벨, 유도값: 종류+변수+레벨.
- `scripts/Core/ChannelOptions.cs`: `LevelLabel` 추출(데이터셋 간 같은 물리 레벨이면 같은 문자열, GT는 합집합 레벨 목록 기준). `Describe`가 이를 사용.
- `scripts/Core/AppState.cs`: `UnifyDerivedColorScale` + `SetUnifyDerivedColorScale`(같은 `UnifyColorScaleChanged` 이벤트).
- `scripts/Viz/Visualization.cs`, `VisualizationPanel.cs`: 레벨 포함 범위, 두 옵션 전달.
- `scenes/DataSelectorPanel.tscn`, `scripts/UI/DataSelectorPanel.cs`: `UnifyDerivedColorCheck` 추가, 문구 갱신.
- `scripts/UI/HelpDialog.cs`, `FROM_SOURCE.md`: 설명 갱신.
- `scripts/NativeSmoke.cs`: 공통 레벨 2셀 공유 + 다른 레벨 셀 분리 + 유도값 체크박스가 raw에 영향 없음 확인(필요 시 1×3 분할 후 복원).

## 검증
- `dotnet build`: 오류 0.
- RegressionChecks(`DOTNET_ROLL_FORWARD=Major`, .NET 8 런타임 부재): ALL PASS, 컬러 통일 16항목.
- NativeSmoke: Godot 4.7 .NET 부재로 미실행.
