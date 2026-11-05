# Plan 5 완료 기록 — DataSelector + 파생값 마무리

- 일시: 2026-11-04 19:37 (어제 WIP 커밋 `e0fa76d`의 잔여분 마저 구현)
- 상태: 완료. 회귀 116+ PASS (`dotnet run` 정식 경로), 게임 빌드 0 오류.

## 한 일

1. 회귀 하네스 경로 수정: `tests/RegressionChecks/Program.cs`의 하드코딩된
   macOS 경로(`/Users/idev/...`)를 체크아웃 위치 탐색(`FindSamples`)으로 교체.
2. `LoadCache` 버그 수정 (`scripts/Core/DerivedMetrics.cs`):
   `count != fs.Length - 8`이 셀 개수와 바이트 수를 직접 비교해 모든 캐시
   파일을 거부하던 것을 `(long)count * 4 != fs.Length - 8`로 수정.
   캐시 roundtrip 288/288 일치 확인.
3. 컴파일러 호환 수정 (테스트 코드): `long[].Reverse()`가 `using System;`
   하에서 `MemoryExtensions.Reverse(Span)`(void)에 바인딩되어 깨지던 4곳을
   `Enumerable.Reverse(...)`로 명시.
4. Plan 5 검증 항목 보강 (§18): 고정 시드 가우시안 20000샘플의
   mean≈10·variance≈4 통계 대조 + 대칭 5점셋 해석값(mean=10, var=8) 대조.
5. 하네스 TFM을 net10.0 → net8.0으로 변경 (게임 프로젝트와 통일).

## 검증

- `dotnet run --project tests/RegressionChecks` → ALL PASS (116개).
- `dotnet build WeatherVisGodot.csproj` → 0 Warning / 0 Error.
- 엔진 내 DataSelector 렌더링은 Plan 6 스테이지 스크린샷에서 육안 확인
  (셀별 GT/Deterministic/Ensemble 드롭다운 정상 표출).

## 비고 (툴체인)

- 시스템 dotnet(10.0.401)의 workload 매니페스트가 깨져 있어 모든 빌드가
  MSB4242로 실패했음. `~/.wvd/dotnet-root` 섀도우 루트(실제 SDK 복사본 +
  깨끗한 매니페스트 + workload import 무력화)로 우회, `~/.wvd/dotnet.sh`
  래퍼로 사용. 오프라인 복원(NuGet 캐시) + `DOTNET_ROLL_FORWARD=LatestMajor`
  (net8 타깃을 net10 런타임에서 실행). 상세는 Plan 6 로그 참조.
