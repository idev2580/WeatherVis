# Plan 25 — 평면 확대·축소·이동 (A-31)

## 요청
"평면이건 구면이건 확대랑 축소가 있고, 평면에서도 확대한 상태면 이동이 가능해야 해."

## 확인 (변경 전)
- 구면: 이미 왼쪽 드래그 회전, 휠 확대·축소, 더블클릭 초기화가 있고 모든 셀이 함께 움직였다(A-10).
- 평면 4종: 확대·축소·이동이 없었다. 셰이더는 사각 영역의 UV(0~1)를 그대로 위경도로 역변환했다.

## 사용자 결정 (A-31, 모두 추천안)
- 모든 셀이 함께 확대·이동한다.
- 조작은 구면과 같다: 휠 = 마우스 위치 중심 확대·축소, 왼쪽 드래그 = 이동, 더블클릭 = 초기화. 1~32배.
- 이동은 지도 끝에서 멈춘다(상하좌우, Robinson/Mollweide도 사각 영역 기준).

## 변경
- `scripts/Core/MapView.cs` (신규, Godot 비의존): `ToMap`, `ZoomAt`(마우스 아래 지도 지점 고정), `Pan`, `Clamped`(배율 1~32, 중심은 [0.5/z, 1−0.5/z]).
- `scripts/Core/AppState.cs`: `MapView`, `MapViewChanged`, `SetMapView`/`ZoomMapAt`/`PanMap`/`ResetMapView`. `SetProjection`에서 전체 지도로 초기화(투영마다 지도 UV가 가리키는 위치가 달라서).
- `shaders/earth_{equiangular,mercator,robinson,mollweide}.gdshader`: `map_zoom`, `map_center`, `map_uv()`를 추가하고 역투영 입력을 `UV` → `map_uv(UV)`로 바꿨다.
- `scripts/Viz/Visualization.cs`: `MapViewChanged` 구독 → 유니폼 갱신. 평면 휠/드래그/더블클릭 처리. 호버는 `MapView.ToMap`으로 셰이더와 같은 지도 UV를 써서 위경도·값을 구한다. 안내 문구 "Scroll to zoom · Drag to pan · Double-click to reset".
- `scripts/UI/HelpDialog.cs`, `README.md`, `docs/ADDITIONAL_SPEC.md`(A-31), `Plan.md`(Plan 25).
- 테스트: `tests/RegressionChecks`(MapView.cs 링크 + 13항목), `scripts/NativeSmoke.cs`(Robinson에서 확대·이동 후 모든 셀 머티리얼의 `map_zoom`/`map_center` 일치).

## 검증
- `dotnet build` 오류 0. 회귀 ALL PASS(신규 13항목 포함).
- 미실행: NativeSmoke와 실제 마우스 조작 — 이 머신에 Godot 4.7 .NET이 없다(4.5.3 커스텀 빌드만 있음).

## 후속 (A-32): 터치패드 확대·축소
- 사용자 질문: "터치패드 스크롤은 왜 안 먹어?"
- 원인: 입력 처리가 `MouseButton.WheelUp/WheelDown`만 봤다. Godot에서 터치패드 두 손가락 스크롤은
  `InputEventPanGesture`(macOS는 항상, 그 밖은 드라이버에 따라), 핀치는 `InputEventMagnifyGesture`로 온다. 구면도 같은 문제였다.
- 사용자 결정: 스크롤 = 확대·축소, 핀치 = 확대·축소(평면·구면 공통). 이동·회전은 클릭-드래그.
- 변경: `scripts/Core/ZoomSteps.cs`(휠/팬/핀치 → 확대 단계, 1단계 = 기존 휠 한 칸), `Visualization.OnEarthGuiInput`에서
  세 입력을 한 경로로 처리(평면 = 마우스 위치 중심 확대, 구면 = 카메라 거리). 부드러운 휠의 `Factor`도 반영.
- 검증: 빌드 오류 0, 회귀 ALL PASS(신규 6항목). 실제 터치패드 조작은 Godot 4.7 .NET 부재로 미확인.
  팬 제스처 방향(+Y = 축소)은 Godot 스크롤 컨테이너 관례를 따랐다. 실기에서 반대로 느껴지면 `ZoomSteps.FromPan` 부호만 바꾸면 된다.
