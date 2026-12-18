# Plan 18 — 좌측 패널 섹션 접기 (항목 6)

## 무엇을 바꿨나
- `scenes/SidebarSection.tscn`: 루트를 `PanelContainer`에서 `FoldableContainer`로 바꿨다.
  - 패널 스타일은 본문(아래쪽 둥근 모서리), 제목(위쪽 둥근 모서리), hover, 접힘(네 모서리 둥금) 네 가지로 나눴다.
  - 제목 색과 크기(18)는 기존 HeaderLabel과 같다.
  - 자식 경로 `Padding/Content`는 그대로라서 `Main.cs`의 노드 경로를 바꿀 필요가 없다.
- `Main.tscn`: 각 섹션 인스턴스에 `title`을 지정했다("01  Data Import" … "04  Data Selector").
- `DatasetListPanel`, `DatasetLoadPanel`, `ScreenSplitController`, `DataSelectorPanel` 씬의 `HeaderLabel`을 삭제했다. 코드에서 참조하는 곳은 없었다.
- 접힘 상태는 노드 속성이라 세션 동안 유지된다. 셀 블록의 A-11 레이아웃은 그대로다.

## 검증
- NativeSmoke `CheckSectionFolding`:
  - 제목 4개와 초기 펼침 상태를 확인한다.
  - 섹션마다 접으면 Padding이 숨겨지고 높이가 56px 이하(제목 줄)로 줄어든다.
  - LeftContent 최소 높이가 1030px에서 210px로 줄어든다(ScrollContainer 갱신).
  - 다시 펴면 원래 높이로 돌아온다.
  - headless와 GPU 모두 FOLDING PASS.
- GPU 스크린샷 `-folded.png`: Import와 Load는 제목 줄만 보이고, Split과 Selector는 펼쳐진 상태로 정상 렌더링됐다.
