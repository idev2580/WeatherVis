# Plan 19 — 화면 분할 컨트롤 개선 (항목 5, A-18)

## 무엇을 바꿨나
- `scenes/ScreenSplitController.tscn`:
  - Rows/Columns 두 줄을 `Split [rows] × [cols] [▦]` 한 줄(`SplitRow`)로 합쳤다. Projection 행은 그대로다.
- 신규 `scenes/SplitGridPicker.tscn` + `scripts/UI/SplitGridPicker.cs`(PopupPanel):
  - 4×4 격자를 `_Draw`로 그린다. 셀은 26px, 간격 4px다.
  - hover하면 좌상단부터 해당 칸까지 강조하고, 아래에 "r × c"를 표시한다. 클릭하면 `Picked(r, c)`를 발생시키고 닫힌다.
  - 현재 분할은 다른 색으로 채우고 외곽선을 그린다. hover가 없으면 라벨에 "r × c (current)"를 표시한다.
  - 키보드: 방향키로 이동, Enter/Space로 선택.
  - 상태는 갖지 않는다. `ScreenSplitController`가 `AppState.SetSplit`을 호출하고, `SplitChanged`로 SpinBox를 다시 그린다(양방향 동기화).
  - 불투명 패널 스타일(테두리, 그림자)을 넣었다. 첫 스크린샷에서 배경이 비쳐 라벨이 colorbar와 겹치는 문제를 발견해 고쳤다.

## 검증
- `dotnet build`: 오류 0.
- NativeSmoke `CheckSplitPicker`(headless/GPU 모두 PASS):
  - Rows와 Cols가 한 줄에 있다.
  - 버튼을 누르면 현재 분할을 표시한 채 열린다.
  - (2,3) hover: 라벨 "2 × 3", 분할은 바뀌지 않는다.
  - 클릭: 분할이 2×3이 되고 SpinBox가 2/3이 되며 팝업이 닫힌다.
  - SpinBox Rows를 4로 바꾸면 분할이 4×3이 되고, 다시 열 때 current가 4×3이다.
  - 키보드 ←, Enter: 분할 4×2.
- GPU 스크린샷 `-picker.png`: 2×3 강조와 라벨이 정상 렌더링됐다.
