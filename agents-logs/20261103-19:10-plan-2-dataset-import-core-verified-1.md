# agents-log: Plan 2 데이터셋 모델 + Import

- 일시: 2026-11-03 18:30~19:10
- 범위: Plan.md "Plan 2. 데이터셋 모델 + Import"
- 결과: 완료 (C# 코어 검증 15/15 통과, 프로젝트 빌드 오류 0. UI 런타임 검증은 Godot 에디터 필요)

## 작업 내용

- `scripts/Core/DatasetTypes.cs` 신규: `TimeConvention`, `DatasetKind`, `VariableInfo`.
- `scripts/Core/WeatherDataset.cs` 신규: valid 커버리지, 좌표 캐시, 변수 목록.
- `scripts/Core/DatasetRegistry.cs` 신규 (Godot 의존성 없음):
  Forecast/GT 판별(`prediction_timedelta` 유무), 앙상블 후보 탐색(예약 차원 제외),
  자동 제안(number/realization/member 우선), GT 시간겹침 거부(ImportRejectedException).
- `scenes/ImportDialog.tscn` + `scripts/UI/ImportDialog.cs` 신규: 경로 선택(FileDialog),
  규약 OptionButton, 앙상블 차원 OptionButton(후보 있을 때만 표시, 자동 제안 선택),
  경로 변경 시 스토어 프로브, 커스텀 Import/Cancel 버튼.
- `scenes/DatasetListPanel.tscn` + `scripts/UI/DatasetListPanel.cs` 신규: 목록+Import/Remove,
  실패 시 다이얼로그에 에러 표시 후 유지, 성공 시 닫고 갱신. 네이티브 없으면 Mock 폴백.
- `docs/ADDITIONAL_SPEC.md`에 D-2.1~D-2.3 추가.

## 검증

- /tmp/plan2check 하네스 (Mock + 실 픽스처 경로, 15개 체크) 전부 통과:
  GT 판별/범위[0,30], Init-time 범위[0,42], Valid-time 범위[0,30],
  앙상블 dim 미지정 거부/지정 성공/멤버[0,1,2], GT 중복 거부, 삭제.
- `dotnet build` 오류 0. 수정 2건: 시그널 enum 인자→int 전달 후 캐스팅,
  `AcceptDialog.GetCancelButton()` 미존재→기본 Cancel 미사용(커스텀 버튼만).
- 미실시: 다이얼로그 실제 조작 (Godot 4.7 에디터 필요).

## 결정/가정

- Registry는 당분간 DatasetListPanel이 소유. Plan 4에서 AppState로 중앙화 예정.
- 시간 단위 문자열은 비워둠 (D-2.1). 실데이터 스파이크 때 확정.

## 다음 단계

- Plan 3 Load 범위 + 메모리 적재.
