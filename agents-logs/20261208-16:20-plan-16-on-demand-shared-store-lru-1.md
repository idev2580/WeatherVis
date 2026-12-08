# Plan 16 — 필요할 때 로드 + 공유 저장소 + LRU (항목 1, A-13/A-14)

## 무엇을 바꿨나
- **Load 버튼의 의미 변경**: `AppState.PrepareLoad`는 시간 범위(`LoadPlanner.Plan`)만 확정하고, 셀이 이미 보여 주던 채널만 새 범위로 다시 읽는다. 전 변수 일괄 적재는 없다.
- **`Core/SliceReader.cs`**: 변수 하나에서 (time 범위, lead 범위, 레벨 1개, member 범위)를 고정 레이아웃 `[T,L,M,H,W]`로 읽는다.
  - 축 순서는 이름으로 매핑한다(U-2).
  - 저장 범위 밖은 NaN이다.
- **`Core/ChannelStore.cs`**: `SliceKey` → `Slice`(float[] + 범위 + time 좌표).
  - lock 기반이다.
  - 셀이 보여 주는 키는 pin되고, 그 외는 LRU로 `BudgetBytes`까지 유지한다.
- **`Core/ChannelLoader.cs`**:
  - `DisplayKeys`: 선택 → 표시 슬라이스 키.
  - `Prepare`: 워커에서 실행하며 store를 수정하지 않는다.
    - raw는 선택 멤버만 읽는다.
    - squared_error는 멤버 raw + GT raw(일반 LRU 항목, raw 셀과 공유)로 계산한다.
    - mean/variance/CRPS는 lead 블록(≤256MB) 단위로 전체 멤버를 읽어 줄이고 결과만 남긴다.
- **`Core/ChannelView.cs`**: 재생 프레임 → (슬라이스, 오프셋) 참조다. 복사하지 않는다.
- **`Viz/ChannelTextureCache.cs`**: (선택, 리드, DataGeneration)마다 `Texture2DArray` 하나를 두고 셀 간에 공유하며 refcount로 해제한다.
- **`UI/ChannelLoadCoordinator.cs`**:
  - 셀 선택이 바뀌면 빠진 채널을 JobRunner(팝업)로 읽는다.
  - 취소나 오류가 나면 데이터가 없는 셀을 마지막으로 완전히 로드됐던 선택으로 되돌린다.
- `Visualization`: 데이터가 올 때까지 "Loading…"을 표시한다. 범위 안에 데이터가 없으면 "No data in the loaded range."를 표시한다.
- `HoverProbe`는 `ReadOnlySpan<float>`을 받는다.
- `Main`: LRU 한도는 기본 25% RAM(`OS.GetMemoryInfo()["physical"]`)이다.
- `SettingsDialog`: 한도 SpinBox(GB)와 메모리 사용량 표시를 추가했다.
- `DerivedMetrics`:
  - CRPS를 정렬 기반 O(M log M)으로 바꿨다. 수학적으로 같은 값이며, 회귀에서 쌍별 정의와 200회 비교한다.
  - `MeanSquaredError` kind를 제거했다(선택기에 없던 항목).
- 삭제: `DataCache.cs`, `DerivedStore`(Load 시 전체 사전계산 경로).
  - 디스크 캐시 연결은 Plan 17에서 채널 단위로 복구한다.

## 발견·수정한 문제
- **JobRunner 취소가 무시될 수 있었다**: 토큰을 다시 확인하지 않고 끝나는 작업(raw 읽기 1회)은 Cancel 후에도 결과를 돌려줬다.
  - 이제 await 뒤에 `ThrowIfCancellationRequested`를 호출한다.
  - `ChannelLoader.Prepare` 끝에서도 토큰을 확인한다.
  - 결과적으로 "취소 = 이전 상태 유지"가 항상 성립한다.

## 검증
- `dotnet build`: 경고 0, 오류 0.
- 회귀(`DOTNET_ROLL_FORWARD=Major dotnet run`): 196개 ALL PASS.
  - 1–3, 5, 7, 14–17, 20, 27, 28, partial/open, §30을 새 API로 옮겼다.
  - 신규 검사:
    - 같은 채널 두 셀 → 읽기 1회, 블록 1개.
    - 멤버 raw → member 축 shape 1.
    - CRPS 후 앙상블 raw 블록이 남지 않는다.
    - CRPS 값이 직접 계산과 일치한다.
    - pin/unpin과 축출 규칙.
    - Load가 보이는 채널을 새 범위로 다시 읽는다.
    - 채널 로드를 취소해도 store가 그대로다.
- headless NativeSmoke: CONVENTION / SPHERE / UI / LOADING POPUP / **SHARED CHANNEL** / NATIVE PASS.
  - SHARED CHANNEL: 실제 앱 경로에서 두 셀이 텍스처 1개를 공유하고 읽기는 1회다. 느린 채널 로드를 취소하면 이전 채널로 복원된다.
- GPU 스크린샷(Forward+/Vulkan): 멤버 raw 셀이 정상 렌더링됐다. 멤버를 고르지 않은 셀은 빈 칸이다.
