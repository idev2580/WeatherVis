# Plan 9 — 입력·카메라·변수 레벨·사이드바 수정

요청한 다섯 문제를 수정하고 네이티브 샘플과 실제 Godot 입력으로 검증한다.
구면 조작은 사용자 답변에 따라 모든 셀에 공유하며 A-10에 기록했다.
Cell 설정의 왼쪽 제목 및 네 작업 영역 분리는 사용자 직접 요청 A-11에 기록했다.

진행 중.

## 수정 내용

1. Rows/Columns: SpinBox의 update_on_text_changed 활성화, 값 반영 시 SetValueNoSignal 사용. 셀 제목과 호버 라벨의 긴 텍스트가 최소 너비를 강제해 분할이 화면 밖으로 밀리지 않도록 clip_text 적용.
2. 구면 카메라: AppState에 yaw/pitch/distance와 변경 이벤트를 공유. 왼쪽 드래그 회전, 휠 줌, 더블클릭 초기화. 회전은 pitch→yaw 순서로 shader와 CPU SphereInverse/HoverProbe에 동일하게 적용. 폴/거리 제한 및 경도 wrap 적용. 카메라 이동은 uniform만 변경하며 텍스처를 재업로드하지 않음.
3. 레벨: ChannelOptions를 변수별 레벨 옵션으로 확장. 기본 선택과 GT 레벨 해석도 변수 기준으로 통일. DataSelector에서 변수를 먼저 선택한 뒤 레벨 옵션을 구성하며, 무레벨 변수는 NoLevel만 제공하고 비활성화.
4. DataSelectorRow.tscn: 왼쪽 Cell 버튼 + 오른쪽 설정 필드의 HBox 레이아웃. 기존 클릭 선택/테두리 강조 유지.
5. SidebarSection.tscn: 패딩·배경·테두리·제목·섹션 간격을 가진 4개 카드. Data Import / Data Load / Screen Split / Data Selector로 구분. Main의 노드 경로 갱신.
6. DataSelector는 표시 갱신 중 상태를 다시 push하지 않으며, 변경 이벤트에 의한 재구성을 deferred/coalesced 처리. 예전 row는 컨테이너에서 먼저 제거한 뒤 QueueFree하여 입력 도중의 위젯 파괴와 중복 레이아웃을 방지.
7. DatasetListPanel이 공유 registry 변경도 구독해 preview/외부 import 시 목록이 비어 보이지 않도록 수정. Help와 README 조작법 갱신.

## 검증 결과

- dotnet build --no-restore: 오류 0. 기존 sandbox NuGet audit 캐시 접근 경고 NU1900 1개.
- DOTNET_ROLL_FORWARD=Major dotnet run --no-restore --project tests/RegressionChecks: PASS 165개, ALL PASS.
  - 무레벨/레벨 변수 옵션 분리, 유효한 기본 표면 변수 선택.
  - 구면 중심점의 yaw/pitch 좌표, 경도 wrap/극점·줌 제한, 공유 초기화 이벤트.
- NativeSmoke headless: UI SMOKE PASS 및 NATIVE SMOKE PASS, 종료 코드 0.
  - SpinBox 실제 LineEdit.TextChanged 경로로 3×2 입력 후 6개 셀 개수와 실제 위치/너비 검사.
  - pressure temperature 선택 시 13개 레벨 활성화, 2m_temperature 복귀 시 NoLevel 비활성화.
  - GuiInput 드래그·휠·더블클릭 경로와 모든 셀 ShaderMaterial의 yaw/distance 동기화 검사.
  - 기존 TensorStore GT/Forecast/Ensemble 값 비교와 실제 WB2 load/재생/5투영 유지.
- GPU: Metal 4.0 / Forward+ Apple M4, UI SMOKE PASS / NATIVE SMOKE PASS.
- CUA 실제 입력 확인:
  - Rows 증감 버튼으로 3×2 배치, 직접 입력으로 1×3 배치 확인.
  - Sphere 선택 후 마우스 드래그·휠로 모든 구면의 동기 회전·확대 확인.
  - 스크롤하여 왼쪽 Cell 1/2/3 제목과 disabled NoLevel 확인.
  - 최종 재실행 창에서 4개 구분 카드, 데이터셋 목록, NoLevel 채널과 2×2 실제 WB2 기온 렌더링 확인.
- git diff --check 통과. docs/SPEC.md 변경 없음, 추가 라이브러리 없음.
- 사용자 창 이동으로 CUA 좌표가 변경된 적 있으나 새 창 상태를 읽어 계속 검증함. 사용자가 창을 옮겨도 프로그램 동작에는 영향 없음.

Plan 9 완료. 최종 빌드의 샘플 실행 창을 열어둠.
