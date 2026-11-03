# agents-log: Plan 4 재생 상태 + TopBar

- 일시: 2026-11-03
- 범위: Plan.md "Plan 4. 재생 상태 + TopBar"
- 결과: 완료. 회귀검사 44/44 통과(기존 13 + 신규 31), 메인 빌드 오류 0.

## 작업 내용

- `scripts/Core/PlaybackState.cs` 신규 (순수 C#, Godot 의존 없음):
  로드된 valid-time 합집합 타임라인, 프레임 이동(First/Prev/Next/Last, 클램프),
  Play/Pause, Repeat(끝에서 정지 vs 랩어라운드), 리드타임 선택(로드 범위 내),
  `_Process`용 `Update(delta)` 시간 누적 전진. 모든 상태 변화는 단일
  `Changed` 이벤트로 브로드캐스트(다중 Visualization 동기 원천).
- `scripts/Core/AppState.cs` 신규 (순수 C#): `Registry`/`Cache`/`Playback` 단일
  소유, `Load(readerFactory, request)` 일괄 적재 + 합집합 프레임·리드옵션 재구성,
  `DatasetsChanged`/`LoadChanged` 이벤트, `FormatCurrentTime()` 표시.
  프레임별 슬라이스 조회(`DataCache.slice`)는 Plan 5 VisualizationHost에서 연결.
- 시간 units 플러밍 (Plan 3 후속 예고 이행, A-1 실표시 연결):
  `ZarrStoreSchema`에 `TimeUnits` 추가(기본값 있어 기존 생성식 호환),
  Mock은 `"hours since 1959-01-01"` 반환, C# 파서는 `time_units` 읽기,
  네이티브(`native/src/zarr_bridge.cpp`)는 `time/.zattrs`의 `units`를
  `time_units`로 방출, `DatasetRegistry`가 `TimeUnit`에 저장.
  units 없으면 기존처럼 원시값 폴백 (U-3 잠정 유지).
- `scenes/TopBar.tscn` + `scripts/UI/TopBar.cs` 신규 (골격은 .tscn, 로직은 C#):
  First/Prev/Play-Pause/Next/Last/Repeat, 리드 셀렉터(예보 있을 때만 표시),
  프레임 인덱스·시각 라벨, TimeSlider↔프레임번호 텍스트 동기화.
  Settings/Help는 Plan 7 스텁 다이얼로그. `FrameSelected` 시그널은 Plan 5용.
- 기존 패널 중앙화(하위 호환): `DatasetListPanel`/`DatasetLoadPanel`에
  `Bind(AppState)` 추가. 미바인드 시 기존 로컬 동작 그대로.
  바인드 시 Import/Remove→`NotifyDatasetsChanged`, Load→`AppState.Load` 경유.
- `scenes/Main.tscn` + `scripts/Main.cs`: TopBar/좌측패널/우측 플레이스홀더
  (Plan 5) 전체 레이아웃 조립, 단일 AppState 바인딩.
- `tests/RegressionChecks` 확장: units 전달, 합집합 프레임·리드옵션·기본리드,
  이동/클램프/반복랩/정지, `Update` 시간전진, 다중 구독자 동기,
  빈 구간 안전, GT-only 무리드, 이벤트 1회성. 기존 축 순서 테스트는 그대로 통과.

## 검증

- 회귀검사 44/44 ALL PASS (합성 픽스처 기준).
- `dotnet build WeatherVisGodot.csproj` 오류 0 (NU1900 경고는 NuGet 캐시 권한
  환경 이슈로 기존과 동일).
- TopBar 실렌더링은 미검증: `godot` 바이너리 미설치 환경이라 headless import
  불가. tscn 노드 경로와 C# `GetNode` 경로 일치, ASCII 버튼명으로 tofu 회피.

## 실엔진 검증 (2026-11-03 19:05, Godot 4.7.2 mono headless)

- `/Users/idev/Program/Godot_mono.app` 실엔진으로 `--headless --import` +
  임시 하네스(`drive/Drive.tscn`, 검증 후 삭제)가 실제 `Main.tscn`을 띄워
  버튼 pressed·슬라이더 값·옵션 선택·텍스트 submit 공개 인터페이스로 전구간
  구동: First/Prev/Next/Last, 리드 6h 선택, Repeat on/off 랩어라운드,
  TimeSlider 스크럽, Play 1.6초 실재생(3프레임 전진, 알림 4건), Pause 정지.
- 결과: 27/27 DRIVE PASS. 재생 중 Play 버튼 문구 Pause 전환, 일시정지 후
  인덱스 고정 확인.
- 실엔진이 찾아낸 결함 1건 수정: `scenes/DatasetLoadPanel.tscn` 루트 노드의
  `parent="."` (Invalid scene, 인스턴싱 불가) 제거. `DatasetListPanel.tscn`
  루트는 이미 정상이었음.
- 남은 엔진 출력 오류는 환경성: 미빌드 네이티브 dylib 부재(Plan 1 스파이크
  예정, mock 폴백 정상), `~/Library`·`user://` 쓰기 샌드박스 차단(게임 저장
  없음), import 중 소켓 1건(디버거/LSP 계열, 실행 무관).
- `Main.State` 공개 접근자 추가 (하네스·Plan 5 호스트용).

## 미확정/후속 (결정 없이 보고만)

- 리드 기본값은 최소 리드(0h/분석장)로 잠정. SPEC에 명시 없어 되돌릴 수 있는
  기본값으로 처리하고 사용자에게 질문하지 않음.
- U-3 (units 없는 스토어 표시) 여전히 원시값 폴백 잠정.
- Plan 5에서 필요: `PlaybackState.CurrentIndex` → 데이터셋별 슬라이스 매핑
  (init-time 예보는 valid = init + lead 역산) + `FrameSelected` 구독 호스트.
