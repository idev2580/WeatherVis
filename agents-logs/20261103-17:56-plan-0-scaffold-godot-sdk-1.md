# agents-log: Plan 0 스캐폴드

- 일시: 2026-11-03 17:56 (KST 추정, `date` 기준 20261103-17:56)
- 범위: Plan.md "Plan 0. 프로젝트 스캐폴드"
- 결과: 완료

## 작업 내용

- `project.godot` 신규: Godot 4.7, Forward Plus, 1600x900, main scene `res://scenes/Main.tscn`.
- `WeatherVisGodot.csproj` 신규: `Godot.NET.Sdk/4.7.2`(NuGet에 4.7.0~4.7.2 존재 확인, 최신 패치 선택), `net8.0`.
- `.gitignore` 신규: `.godot/`, `bin/`, `obj/`, `native/build/`, `data/cache/` 등.
- `scenes/Main.tscn` + `scripts/Main.cs` 최소 부트스트랩(빈 Control + Ready 로그).
- 디렉토리 생성: `scripts/Core`, `scripts/UI`, `scripts/Viz`, `shaders`, `native/src`, `tests`, `data/samples`, `data/cache`.

## 검증

- `dotnet build WeatherVisGodot.csproj` → 오류 0, 경고 2(NU1900: 샌드박스 내 NuGet http-cache 쓰기 권한 문제로 취약성 데이터 조회 실패. 빌드 자체는 성공, 무해).
- `godot --headless --import` 미실행: 이 환경에 Godot 바이너리 없음(`command not found`). 개발機(Godot 4.7 .NET 설치 환경)에서 실행 필요.

## 결정/가정 (SPEC에 없음, 사용자 확인용)

- SDK 패치 버전 4.7.2 선택(SPEC은 "4.7"까지만 명시). 에디터도 4.7.x 사용 가정.
- `TargetFramework=net8.0` (Godot 4.x .NET 표준). 설치된 SDK는 10.0.401이지만 net8.0 타기팅 빌드 성공.
- 렌더러 Forward Plus(데스크탑 기본). 모바일 렌더러 미사용.

## 다음 단계

- Plan 1 Zarr 브리지. 최고위험 항목이므로 스파이크 우선.
