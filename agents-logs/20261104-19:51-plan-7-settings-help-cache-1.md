# Plan 7 완료 기록 — 설정/도움말, 캐시, 마무리

- 일시: 2026-11-04 19:51
- 상태: 완료. 회귀 156/156 ALL PASS, 엔진 스모크 15/15,
  게임 빌드 0 오류, `godot --headless --import` 정상.

## 구현

- `scripts/Core/CacheStore.cs` (신규, 순수 C#): 캐시 디렉토리 소유.
  기본 `data/cache/`(`.gitignore` 등재済), `TrySetDir`/`Ensure`/
  `Stats(*.bin만 집계)`/`Clear(*.bin만 삭제, 타 파일 보존)` +
  `DirChanged` 이벤트.
- `scripts/Core/AppState.cs`: `CacheStore` 소유 + 생성자에서
  `DirChanged → Derived.CacheDir` 자동 연결 +
  `ApplyCacheSettings()`(Ensure 후 연결). 생성자에서는 연결하지 않아
  headless 하네스가 디스크를 건드리지 않음.
- `scenes/SettingsDialog.tscn` + `scripts/UI/SettingsDialog.cs`:
  캐시 경로(LineEdit+Browse/FileDialog) + 적용, 통계/지우기,
  최근접 고정 표시(비활성 체크박스, SPEC 최적화 정책 1).
  미바인드 버튼 조작은 에러라벨 가드(크래시 없음).
- `scenes/HelpDialog.tscn` + `scripts/UI/HelpDialog.cs`:
  조작법(Import→Load→분할→DataSelector→재생/리드→호버/투영→캐시).
- `scripts/UI/TopBar.cs`: Settings/Help 스텁 다이얼로그를 실제
  다이얼로그 오픈으로 교체. `scripts/Main.cs`: 부트스트랩에서
  `ApplyCacheSettings()` 1회 호출(SPEC: 로드 확정 시 캐시 파일 저장).
- `tests/`: csproj에 `CacheStore.cs` 링크, `Program.cs`에 §23~28 추가.
  §23 Import 판별(GT/DET/ENS + 앙상블 dim 요구/거부),
  §24 GT 중복 거부·비겹침 허용(TimeShiftReader)·Forecast 중복 허용,
  §25 후보/제안 규칙, §26 부분겹침 허용·빈구간 경고·리드 클램프,
  §27 CRPS=2/9 해석값·MeanSquaredError=(mean-gt)^2 대조,
  §28 캐시 통계/지우기/디렉토리 전환/Derived 연결.

## 검증

- `dotnet build WeatherVisGodot.csproj` → 0 Error
  (NU1900 2건은 샌드박스 읽기전용 캐시 노이즈).
- `dotnet run --project tests/RegressionChecks` → 156 PASS, ALL PASS.
- Godot 4.7.2 mono(Flatpak Godots 관리 바이너리):
  `--headless --import` EXIT 0, `--build-solutions` CS 오류 0.
  잔여 ERROR는 `weather_vis_zarr.so` 미빌드(Plan 1 스파이크 잔여, 기존).
- 임시 GDScript 스모크(`tools/plan7_smoke.gd`, 실행 후 삭제):
  다이얼로그 인스턴스화·노드 배선·미바인드 가드·Main 부트스트랩·
  TopBar 버튼 오픈·바인드 통계줄까지 15/15. `data/cache/` 생성 확인
  (빈 디렉토리, git 무시).

## 잡은 버그

1. SceneTree `_initialize`에서 `add_child`해도 `_Ready`는 다음 프레임에
   연기됨 → 스모크 체크를 `_process` 3프레임째로 이동.
   (게임 코드 문제가 아니라 하네스 타이밍 문제. bootstrap 메시지가
   SMOKE 라인 뒤에 찍힌 것으로 확인.)
2. tscn `pressed = true`가 런타임 `ButtonPressed`에 반영되지 않음
   (프로브로 확인: disabled=true, pressed=false) → `_Ready`에서
   `ButtonPressed = true`로 강제.

## 비고 (툴체인)

- 샌드박스가 `$HOME` 쓰기를 막아 dotnet 실행 시
  `DOTNET_CLI_HOME=/tmp/wvd-home`(shadow 바이너리 직접 호출 +
  `NUGET_PACKAGES=$HOME/.wvd/nuget` 읽기 전용 재사용)로 우회.
- Godot 실행 시 `XDG_*_HOME`도 `/tmp/wvd-home`으로 리다이렉트,
  `PATH`에 shadow dotnet을 넣어 `--build-solutions` 성공.
- `scripts/Core/CacheStore.cs.uid` 등 `.uid`는 Godot import가 생성.
