# Plan 20 — TopBar 플레이어 개선 (항목 7, A-20)

## 무엇을 바꿨나
- `assets/icons/{first,prev,play,pause,next,last,repeat}.svg`: 20×20 단색 아이콘을 직접 작성했다.
- `scenes/TopBar.tscn` 재구성:
  - MenuRow(제목, Settings, Help)는 그대로 뒀다.
  - Player 패널의 한 행:
    - ControlButtons: 아이콘 버튼 6개(flat, 툴팁에 단축키 표기)와 Lead("+6h" 형식).
    - ControlInfo: 프레임 입력 `n` + "/ N" + 시각(강조 색, 17pt).
    - 오른쪽 끝에 Speed.
  - 그 아래 전체 폭 Timeline. 트랙과 진행 부분 색을 지정해 어두운 배경에서도 보인다.
- 신규 `scripts/UI/TimelineSlider.cs`(HSlider):
  - step 1과 rounded로 프레임 단위 스냅.
  - 프레임 120개 이하일 때 프레임마다 눈금.
  - `_GetTooltip`: 마우스 x를 Slider 드래그와 같은 grabber 중심 매핑으로 프레임에 대응시키고, "Frame k: 시각"을 표시한다.
- `scripts/UI/TopBar.cs`:
  - 재생 중에는 Play 아이콘이 Pause로 바뀐다. Repeat는 토글 스타일이다.
  - Speed는 0.5/1/2/4/8 fps를 `StepIntervalSec = 1/fps`로 설정한다. 기본값은 2 fps(기존 0.5초와 같음).
  - `_UnhandledInput` 단축키: Space, ←/→, Home/End, R.
    - 수정 키(Ctrl/Alt/Shift)가 눌려 있거나 LineEdit/TextEdit에 포커스가 있으면 무시한다.
    - 버튼은 `FocusMode=None`이다.
  - 프레임 입력은 1-based로, 범위를 벗어나면 clamp한다. Enter 후 포커스를 해제하고, 잘못된 입력은 원래 값으로 되돌린다.
- `HelpDialog`: Plan 13–20 반영(분할 격자, 명시적 선택, 백그라운드 로드와 Cancel, 단축키, 섹션 접기, LRU, GPU와 디스크 캐시). 기존 "Load 시 사전계산" 문구는 사실과 달라서 고쳤다.

## 함께 고친 문제
- **로딩 팝업 단계 표시 누락**:
  - 증상: grace(150ms) 동안 들어온 진행 보고가 팝업 `Begin`에 의해 첫 단계("Planning load")로 덮였다.
  - 수정: JobRunner가 마지막 보고를 기억했다가 팝업을 연 직후 적용한다. 이제 스크린샷에 "Loading mini_ensemble.zarr · temperature · raw …"가 표시된다.
- 스크린샷용 로딩 지연을 400ms에서 2500ms로 늘렸다. Load는 이제 보이는 채널만 한 번 읽어서, 400ms로는 1초 캡처 전에 끝났다.

## 검증
- `dotnet build`: 경고 0, 오류 0. 회귀 202개 ALL PASS.
- NativeSmoke `CheckPlayer`(headless/GPU 모두 PASS):
  - 6개 버튼이 아이콘 전용이다.
  - →/←/End/Home/Space(아이콘 교체)/R이 동작한다.
  - 프레임 입력에 포커스가 있을 때 →를 무시한다.
  - "3" 입력 → index 2, "/ 6".
  - 8 fps에서 0.25초에 2프레임 진행한다.
  - 눈금 6개. Value 2.4 → 2로 스냅.
  - 툴팁 "Frame 5: 1959-01-02 00:00".
- GPU 스크린샷: 플레이어 행, 타임라인, 로딩 팝업 단계 문구를 육안으로 확인했다.
