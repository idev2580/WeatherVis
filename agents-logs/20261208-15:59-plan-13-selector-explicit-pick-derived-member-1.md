# 2026-12-08 15:59 — Plan 13: Data Selector 명시적 선택 + Derived/Member 분리

## 목표
- 항목 4 (A-17): 사용자가 직접 고르기 전까지 셀에 아무 채널도 넣지 않는다.
- 항목 9 (A-22): Derived와 Member를 분리한다.

## 변경
- `scripts/Core/AppState.cs`: `CellSelections`를 `IReadOnlyList<ChannelSelection?>`로 바꿨다.
  - 초기·분할 확장 셀은 null이다.
  - `SyncCellsToSplit`은 무효 선택을 null로 비우기만 한다.
  - `NotifyDatasetsChanged`에서도 동기화해서, 데이터셋이 제거되면 해당 셀을 비운다.
  - `TrySetCellSelection(cell, null)`로 셀을 비울 수 있다.
- `scripts/Core/ChannelOptions.cs`:
  - `DerivedItem(Kind, Label)`로 바꾸고 `MemberItem`, `BuildMemberItems`, `RequiresMember`, `Label(kind)`를 추가했다.
  - `DefaultSelection`을 삭제했다.
- `scripts/Core/ChannelDraft.cs`(신규): 부분 선택 상태.
  - 선택지가 하나인 항목만 자동으로 채운다.
  - 상위 항목을 바꿀 때 유효한 하위 선택을 유지한다(레벨은 위치가 아니라 값으로 비교).
  - `Build()`는 완성되고 검증된 선택만 반환한다.
- `scenes/DataSelectorRow.tscn`: 순서를 Dataset/Variable/Level/Derived/Member로 바꾸고 MemberRow를 추가했다.
- `scripts/UI/DataSelectorPanel.cs`: 셀별 draft를 기반으로 다시 작성했다.
  - 모든 드롭다운 앞에 "— select —"를 둔다.
  - 메타데이터는 문자열 키를 쓴다(Godot Variant 비교의 불확실성을 피하기 위해).
  - draft가 미완성이면 셀을 비운다.
- `scripts/Viz/Visualization.cs`: 셀이 null이면 텍스처를 만들지 않고 안내 문구를 표시한다.
- `scripts/NativeSmoke.cs`:
  - 기본 선택 가정을 제거하고, 드롭다운을 사용자처럼 골라서 검증한다.
  - `--screenshot=<path>` 옵션을 추가했다(GPU 실행 시 앙상블 픽스처를 고른 화면을 저장).
- `tests/RegressionChecks`: Derived/Member 분기, draft 단계, 빈 셀 검증을 추가하고 `ChannelDraft.cs`를 링크했다.

## 검증
- `dotnet build`: 경고 0, 오류 0.
- 회귀 `DOTNET_ROLL_FORWARD=Major dotnet run`: ALL PASS.
- Godot 4.7.2 .NET(Godots flatpak 설치본) headless NativeSmoke: SPHERE/UI/NATIVE PASS.
- GPU(Vulkan, RTX 4060) NativeSmoke + 스크린샷:
  - 셀 1(member 1 raw)은 표시되고, 셀 2(부분 선택)는 비어 있다.
  - Member 행이 보이며, Derived를 고르기 전에는 "— select —"로 표시된다(스크린샷을 보고 문구를 수정함).

## 남은 것
- 채널을 고르지 않아도 Load 시점에 전체 적재와 파생값 사전계산은 아직 그대로 일어난다 → Plan 16/17에서 제거한다.
