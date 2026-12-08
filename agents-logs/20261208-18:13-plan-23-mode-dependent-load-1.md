# Plan 23 — 재생 모드별 Load (A-27)

## 배경
- 사용자는 "Load가 지금 뭘 하는지 모르겠다", "Lead cap이 왜 있냐"고 거듭 지적했다.
- 원인: 기존 구현은 화면 시각을 기준으로 삼고 예보를 거꾸로(시각 − 리드) 찾았다. 사용자는 예보를 "언제 시작한 예보에서 리드가 늘어나는 것"으로 본다. 두 방식이 서로 반대였다.
- 사용자 결정(A-27):
  - Load는 재생 모드에 따라 다르고, 모드를 바꾸면 다시 올린다.
  - Load 입력은 Start와 Duration 두 개이며, Lead cap은 없앤다.
  - 예보 고정: 예보 하나(Start = 어느 예보, Duration = 몇 시간까지 재생). GT는 같은 구간만 올린다.
  - 리드 고정: 예보 여러 개에서 한 장씩. [Start, Start + Duration]의 각 시각을 N시간 전에 시작한 예보로 본다.
  - 리드 0h는 예보가 아니므로 올리지도 재생하지도 않는다.

## 대화에서의 실수 (기록)
- Lead cap을 그대로 둔 채 "바꿨다"고 보고했다.
- 읽는 양을 "수십 GB"로 잘못 계산했다. 채널·멤버 단위로 읽는다는 점을 빠뜨렸다.
- 사용자가 말한 "리드 12개"를 "예보(초기화) 12개"로 잘못 읽었다.
- 사용자가 하지 않은 "모드별 Load 입력"이라는 말을 질문에 넣었다.
- 앞으로는 사용자의 표현(예보 고정 / 리드 고정, 예보 시작 시각 + 리드)으로 설명한다.

## 변경
- `LoadRequest(Start, End, Mode, Init?, LeadHours, Focus)`: Lead cap을 없앴다.
- `LoadPlanner`를 모드별로 다시 썼다.
  - 예보 고정:
    - Init이 지정되면 가장 가까운 예보 시작 시각을 쓰고, 없으면 Start 직전(같은 시각 포함)에 시작한 예보, 그것도 없으면 가장 이른 예보를 쓴다.
    - 리드 범위: 0 < 리드 ≤ min(Duration, 720).
    - Init-time은 그 예보 한 칸, Valid-time은 그 예보의 결과 시각 구간을 읽는다.
    - GT는 [init, init + Duration]이다.
  - 리드 고정:
    - N은 0 이하이면 첫 리드가 되고, 720으로 자른다.
    - Init-time은 시작 시각 ∈ [Start − N, End − N], Valid-time은 [Start, End]이고, 둘 다 리드 칸은 하나다.
    - GT는 [Start, End]이다.
  - 프레임은 예보 결과 시각의 합집합이다(예보가 없으면 GT 시각).
  - 관측 바 후보: 예보 고정은 범위에 걸칠 수 있는 예보 시작 시각, 리드 고정은 프레임 − N이다.
  - `AllInits`, `PositiveLeads`, `DefaultInit` 공개 함수를 추가했다.
- `PlaybackState`
  - `PlaybackTimeline.From(outcome)`을 추가했다.
  - 모드 전환과 예보 고정의 관측 바 이동은 `ReloadRequested(PlaybackChange)`로 요청한다. 상태는 다시 올린 결과가 확정될 때 바뀐다.
  - 리드 고정의 관측 바 이동은 현재 바만 따라 움직인다(다시 올리지 않음).
  - 전환 규칙: 예보 고정 → 리드 고정이면 지금 리드를 고정한다. 리드 고정 → 예보 고정이면 지금 관측 바의 예보를 고정한다. 현재 시각은 유지한다(`Focus`).
- `AppState.RequestFor(change)`(마지막 Load의 Start·End를 유지)와 `ReloadPlayback`(동기, 하니스용)을 추가했다. 이전의 `BuildTimeline`은 없앴다.
- `Main.ReloadPlayback`
  - `ReloadRequested`를 받아 백그라운드 작업(로딩 팝업)으로 `PrepareLoad`와 `CommitLoad`를 실행한다.
  - 다른 작업(채널 읽기)이 돌고 있으면 끝날 때까지 기다린다.
  - 취소하거나 실패하면 `NotifyChanged`로 이전 상태를 다시 그린다.
  - 재생 중이었으면 다시 올린 뒤에도 재생을 이어 간다.
- TopBar: 토글 문구를 "Forecast fixed" / "Lead fixed"로 바꿨다. 툴팁에 "Switching reloads the data"를 넣었다.
- Load 패널
  - LeadRow를 없앴다.
  - 범위 라벨: 예보가 있으면 "Plays the forecast started … up to +Nh", GT만 있으면 "Plays A → B".
  - 도움말을 모드별 의미로 다시 썼다.
- HelpDialog의 Load와 모드 설명을 다시 썼다.

## 검증
- 빌드: 경고 0, 오류 0.
- 회귀: ALL PASS.
  - §4: 모드별 계획, 리드 0h 제외, 가까운 예보로 스냅, 리드 고정의 리드 0 → 첫 리드.
  - §26: 720h 상한, Valid-time 예보도 리드 0h 제외.
  - §7: 전환 요청은 상태를 바꾸지 않고, 다시 올린 뒤 현재 위치가 유지된다.
  - §33을 새로 썼다:
    - 예보 고정: 예보 하나, GT는 같은 구간.
    - 관측 바 이동 → 다시 올린 뒤 첫 리드.
    - 저장소 값이 일치한다.
    - 리드 고정: 예보 여러 개 × 리드 하나, 두 바가 함께 이동, 관측 바 이동 시 다시 올리지 않음.
    - 예보 고정으로 돌아와도 위치가 유지된다.
  - §34: Start가 3시여도 앙상블 mean·variance·CRPS가 모든 프레임에서 계산된다.
  - `GridOf` 헬퍼는 필요한 리드가 올라와 있지 않으면 리드 고정으로 다시 올린다.
- 실데이터(임시 스크립트, 실행 후 삭제), ERA5 240 / 1440 + NeuralGCM 앙상블, 850hPa:

  | 조건 | 결과 |
  |---|---|
  | Start 06h, Duration 48h, 예보 고정 | 00시 예보 +12·24·36·48h, mean·variance·CRPS 4/4 |
  | 리드 고정 +24h로 전환 | 1/1 |
  | Start 00h, Duration 400h | +12 ~ +372h, 31/31 |
  | ERA5 1440, CRPS | 면적 가중 안내 표시, 30/31(GT가 360h까지라 +372h는 NaN) |

- 헤드리스/GPU NativeSmoke: 모두 PASS.
  - `CheckPlaybackModes`: 실제 토글 버튼 → Main의 백그라운드 다시 올리기(DataGeneration 증가)를 거쳐 리드 고정 +24h가 되고, 다시 예보 고정으로 돌아온다. 회색 프레임이 없다.
  - `CheckLoadPanel`: Lead cap 행이 없고, 도움말에 두 모드가 설명되어 있다.

## 남은 점
- 화면 문구는 영어다.
- 샘플 NeuralGCM은 예보가 하나뿐이라, 리드 고정은 프레임 하나만 나온다. 예보가 여러 개인 데이터는 회귀 픽스처로만 검증했다.
