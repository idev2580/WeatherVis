# Plan 21 — 예보 재생 2모드 + 시간 바 2개 (A-23)

## 배경
- 사용자 질문: "예보는 한 초기화 시각의 예보를 쭉 재생할 수도 있고, 관측 기준 -12h, -24h처럼 볼 수도 있는데 둘 다 되냐?"
- 기존 구현은 리드 고정(Lead 드롭다운)만 지원했다. 그래서 초기화 시각이 하나뿐인 NeuralGCM은 리드 0h에서 1프레임만 보였다.
- 결정 사항은 사용자 답변대로 `docs/ADDITIONAL_SPEC.md` A-23에 기록했다:
  - 토글 버튼으로 모드를 바꾼다.
  - 시간 바는 현재 바와 관측 바 두 개이고, 같은 시간축을 쓴다.
  - Lead 드롭다운은 없애고 리드는 라벨로만 보여 준다.
  - 관측 바 드래그는 모드에 따라 다르게 동작한다.
  - 초기화 고정의 프레임은 리드 상한까지 전부다.
  - 초기화 시각 목록은 합집합이다.
  - 기본 모드는 초기화 고정이고, 시작 지점은 Load 범위의 첫 초기화 시각이다.

## 변경
- `PlaybackState`
  - `PlaybackMode`(LeadFixed / InitFixed)와 `PlaybackTimeline`(ValidFrames, InitTimes, Leads)을 도입했다.
  - 상태 값:
    - `ObsTime`: 관측 바.
    - `CurrentLeadHours`, `LeadAt(i)`, `FrameLeads`: 프레임별 리드.
    - `ViewKey`: 텍스처 키. 고정 리드 또는 고정 초기화 시각이다.
    - `AxisMin`/`AxisMax`: 두 바의 공통 축.
  - 조작:
    - `SetMode`/`ToggleMode`: 모드를 바꿀 때 현재·관측 시각은 유지하고 무엇을 고정할지만 바꾼다.
    - `SetObsTime`: 초기화 시각에 스냅한다. 리드 고정이면 현재 바가 따라가고, 초기화 고정이면 리드 0h로 돌아간다.
    - `SetCurrentTime`.
  - 옛 `LeadOptions`/`SelectLead`/`SetLeadOptions`는 삭제했다.
- `LoadPlanner`
  - 예보가 있으면 데이터 범위를 Load 끝 + (예보가 실제로 가진 최대 리드)까지 넓힌다. 초기화 고정 재생 구간의 GT가 회색이 되지 않게 하기 위해서다. 프레임은 그대로 Load 범위다.
  - `LoadOutcome`에 `Request`와 `ForecastLeadCapHours`를 추가했다.
- `AppState.BuildTimeline`
  - Load 결과로 유효시각 합집합, Load 범위 안의 초기화 시각 합집합, 리드 합집합을 만든다.
  - Valid-time 예보는 초기화 시각을 유효시각 − 리드로 역산한다.
- `ChannelView.Build(…, frameLeads)`: 프레임마다 다른 리드로 (init, lead) 축을 찾는다.
- `ChannelTextureCache` 키를 (채널, ViewKey, 세대)로 바꿨다. `Visualization`은 ViewKey가 바뀔 때만 텍스처를 다시 만들고, 프레임 이동은 레이어만 바꾼다.
- TopBar
  - Lead 드롭다운을 `ModeButton`(토글, 눌림 = Lead fixed)과 `LeadValueLabel`("+Nh")로 바꿨다. 초기화 시각 라벨 `InitTimeLabel`을 추가했다.
  - `TimelineSlider`를 새 `TimeAxisBar`로 바꿨다. 시각 기반이고, 눈금 스냅, 툴팁, 같은 축 공유를 지원한다. 현재 바는 `ValidRow/ValidBar`, 관측 바는 `InitRow/InitBar`다.
  - 예보가 없으면 관측 바, 토글, 리드 라벨을 숨긴다.
- `HelpDialog`에 두 바와 두 모드 설명을 넣었다.

## 검증
- 빌드: 경고 0, 오류 0.
- 회귀 `tests/RegressionChecks`: ALL PASS.
  - §7·9·10·11은 새 API로 바꿨다.
  - §27·§32의 프레임 수 검사는 리드 고정 프레임(`Timeline.ValidFrames`) 기준으로 바꿨다. 예보를 Load하면 기본 모드가 초기화 고정이 되었기 때문이다.
  - §33을 새로 추가했다:
    - 기본 모드와 첫 초기화 시각.
    - 초기화 고정에서 관측 바는 멈추고 리드만 늘어난다.
    - 관측 바 이동 시 스냅되고 리드 0h로 돌아간다.
    - 토글 시 리드나 초기화 시각을 유지한다.
    - 리드 고정에서 두 바가 함께 이동하고, 관측 바를 끌면 현재 바도 따라간다.
    - 두 바가 같은 축을 쓴다.
    - (init 6, lead 12) 값이 일치한다.
    - Load 끝 이후 GT가 회색이 아니다.
- 헤드리스/GPU NativeSmoke: 모두 PASS.
  - 새 `CheckPlaybackModes`는 실제 ERA5 240×121과 NeuralGCM deterministic을 쓴다. 이 둘은 epoch가 다르다.
  - 결과: 초기화 고정 7프레임(+0h…+72h), 회색 프레임 0개. 토글, 리드 라벨, 공통 축도 확인했다. 검사 뒤에는 원래 데이터로 되돌린다.
- 스크린샷에서 Valid/Init 두 바, "Init fixed" 토글, "+0h", 주황색 init 라벨을 확인했다.

## 남은 점
- NeuralGCM 샘플은 초기화 시각이 하나라서 실데이터로는 관측 바 드래그를 확인하지 못했다. 이 동작은 회귀 §33(목 데이터, 초기화 시각 6개)이 검사한다.
