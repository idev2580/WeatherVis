# agents-log: Plan 3 Load 범위 + 메모리 적재

- 일시: 2026-11-03
- 범위: Plan.md "Plan 3. Load 범위 + 메모리 적재"
- 결과: 완료. 회귀검사 13/13 통과, 프로젝트 빌드 오류 0.

## 작업 내용

- `scripts/Core/TimeUtils.cs` 신규: units 문자열 파싱 후 날짜시각 표시 (A-1 이행).
  파싱 불가 시 원시값 폴백 — U-3(단위 없는 스토어 표시 방식) 미확정이므로 잠정 처리임을 명시.
- `scripts/Core/WeatherDataset.cs`에 `InitTimes` 추가, `DatasetRegistry`에서 원시 time 좌표로 설정.
- `scripts/Core/LoadPlanner.cs` 신규: 요청 범위↔인덱스 변환, init-time 프레임 전개,
  720h 클램프, "어느 하나라도 커버하면 로드, 전무하면 경고" (SPEC 59행).
- `scripts/Core/DataCache.cs` 재작성: 외부는 이름 기반 읽기(순서 무관),
  내부는 정형 `[Time, Lead, Level, Member, Lat, Lon]`(존재 축만, lat/lon 인접).
  로드 시 transpose 1회. 범위 밖 읽기는 NaN.
- `tests/RegressionChecks/` 신규 (프레임워크 없이 콘솔 하네스, Core 소스 링크):
  축 순서 뒤집기 리더(PermutingReader)로 GT/Ensemble 값 일치, 정형 축 순서·인접성,
  플래너 경고/프레임/클램프, NaN, 시간 표시 검증.
- `scenes/DatasetLoadPanel.tscn` + `scripts/UI/DatasetLoadPanel.cs` 신규:
  Start/Duration/LeadCap 슬라이더+텍스트 동기화, 커버리지 표시, 경고 다이얼로그 후 로드 강행.
- `WeatherVisGodot.csproj`에 `DefaultItemExcludes` 추가 (아래 빌드 장애 참조).

## 검증

- 회귀검사 13/13 ALL PASS (합성 픽스처 + 실데이터 샘플 경로 모두 사용 아님 — 합성만 사용).
- `dotnet build` 오류 0 (증분 빌드 포함).

## 빌드 장애와 원인 (기록용)

- 증상: 메인 빌드가 CS0579 8개로 실패. `.godot/mono/temp` 문제로 오인해 제외 설정을 넣었으나 무효.
- 실제 원인: `tests/RegressionChecks/`를 만든 뒤부터 실패. 메인 csproj의 기본 glob이
  테스트 하네스의 `Program.cs`와 `obj/` 생성 AssemblyInfo를 컴파일에 포함시켜
  어셈블리 특성 중복. Plan 0~2가 녹색이었던 이유와 일치 (당시 tests/ 없음).
- 해결: `DefaultItemExcludes`에 `tests/**/*` 추가 (`.godot/**/*` 포함 유지).
- 교훈: CSC 명령행의 Sources를 먼저 확인할 것. 추정으로 수정하지 말 것.

## 미확정/후속 (결정 없이 보고만)

- U-3 잠정: units 없는 스토어의 시간 표시는 원시값 폴백 (TimeUtils). U-3 결정 시 교체.
- Plan 4에서 필요: 스키마에 좌표 units 노출 (현재 IZarrReader 스키마에 attrs 없음).
  units 파싱 표시(A-1)를 실데이터에 적용하려면 스키마 경로 수정이 필요 — Plan 4에서 다룸.
- Registry/Cache 소유권은 각 패널에 분산 (Plan 4 AppState로 중앙화 예정).
