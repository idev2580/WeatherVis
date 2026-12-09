# Plan 26 — 같은 변수 컬러 스케일 통일 옵션 (A-33)

## 요청
raw·mean 값에 대해, 같은 variable이면 모든 화면의 컬러맵 색상을 통일하는 옵션을 DataSelector에 둔다.
ERA5든 NeuralGCM이든, 고도와 상관없이 temperature면 같은 컬러맵(최소·최대 공유)을 쓴다.

## 확인 (변경 전)
- 셀마다 자기 채널의 로드된 모든 프레임 최소~최대(`ChannelView.Min/Max`)를 셰이더 `v_min/v_max`와 컬러바에 썼다.

## 사용자 결정 (A-33, 모두 추천안)
- DataSelector 패널에 체크박스 하나(모든 셀 적용, 기본 꺼짐).
- 공유 범위 = 화면에 띄운 해당 셀들의 범위 합(추가 읽기 없음, 셀 선택이 바뀌면 다시 계산).
- 앙상블 멤버 raw도 포함.

## 변경
- `scripts/Core/ColorScale.cs`(신규, Godot 비의존): `CellRange`, `ColorScale.Resolve(cells, unify)`.
  raw/mean만 변수 이름으로 묶고, squared_error/variance/CRPS·다른 변수·데이터 없는 셀은 따로.
- `scripts/Core/AppState.cs`: `UnifyColorScale`, `UnifyColorScaleChanged`, `SetUnifyColorScale`.
- `scripts/Viz/Visualization.cs`: 자기 범위(`OwnRange`)와 표시 범위(`DisplayRange`)를 나눴다.
  `ApplyColorRange`가 컬러바와 셰이더를 함께 바꾼다. 텍스처를 다시 잡을 때마다 `OwnRangeChanged`.
  `SetGridUniforms`에서 v_min/v_max 설정을 뺐다(표시 범위는 `ApplyColorRange` 한 곳에서만).
- `scripts/Viz/VisualizationPanel.cs`: `ApplyColorScales()` — 셀 범위 변경·옵션 변경·분할 재구성 때 모든 셀 표시 범위 결정.
- `scenes/DataSelectorPanel.tscn` + `scripts/UI/DataSelectorPanel.cs`: `UnifyColorCheck` 체크박스(툴팁 포함), 상태 동기화.
- `scripts/UI/HelpDialog.cs`, `README.md`, `docs/ADDITIONAL_SPEC.md`(A-33), `Plan.md`(Plan 26).
- 테스트: 회귀 8항목, `NativeSmoke.CheckUnifiedColorScale`(ERA5 1.5° 50hPa(레벨 0) + NeuralGCM 1000hPa(레벨 12) temperature raw,
  꺼짐 = 자기 범위, 켬 = 합친 범위, 다시 끔 = 복원).

## 검증
- `dotnet build` 오류 0, 회귀 ALL PASS.
- 미실행: NativeSmoke·실제 UI 조작 — 이 머신에 Godot 4.7 .NET 없음.
