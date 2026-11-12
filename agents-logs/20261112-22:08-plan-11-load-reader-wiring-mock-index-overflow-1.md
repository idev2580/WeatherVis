# Plan 11 — Import/Load 리더 연결 수정

## 승인 및 원인

- 사용자가 사전 제시된 `Main._Ready()`의 리더 팩토리 연결 한 줄을 승인했다.
- Import 패널은 NativeZarrReader를 우선 생성하지만 Load 패널의 기본 ReaderFactory는 ZarrBridgeMock이었다. Main에서 두 팩토리를 연결하지 않아 실제 스토어의 메타데이터를 Mock에 전달했다.
- `wb2_era5_1440x721_48h.zarr/2m_temperature`의 shape는 `[8, 721, 1440]`, 차원은 `[time, latitude, longitude]`이다. Mock의 경도 배열은 16개뿐이므로 실제 격자 크기로 읽으면 경도 인덱스 16에서 IndexOutOfRangeException이 발생하는 코드 경로다.
- 기존 NativeSmoke는 `state.Load(() => new NativeZarrReader(), ...)`를 직접 호출하여 Load 패널의 기본 팩토리 문제를 검증하지 않았다.

## 변경

- `scripts/Main.cs`: `_loadPanel.Bind(_state)` 다음에 `_loadPanel.ReaderFactory = _listPanel.ReaderFactory;` 추가.
- `Plan.md`: Plan 11 및 검증 범위 기록.
- 추가 라이브러리와 SPEC 변경 없음.

## 검증

- `dotnet build --no-restore`: 성공, 경고 0, 오류 0.
- `dotnet run --project tests/RegressionChecks --no-restore`: 컴파일 후 .NET 8 런타임 부재로 실행 실패. 설치된 런타임은 .NET 10.0.14였다.
- README에 이미 안내된 개발 검증용 roll-forward로 실행: `DOTNET_ROLL_FORWARD=Major dotnet run --project tests/RegressionChecks --no-build --no-restore` → ALL PASS.
- 실제 Import/Load 버튼 경로를 구동하는 임시 GDScript를 `/tmp/weather-load-check.gd`에 작성해 실행을 시도했다. `/usr/bin/godot`은 `4.7.2.stable.openSUSE.ed1daf0bf` 일반판으로 C# 스크립트 로더가 없어 검증 실패했다. 또한 샌드박스의 사용자 데이터 디렉터리 쓰기 제한 메시지가 있었다. 이 실행은 데이터 로드 성공 검증으로 간주하지 않는다.
- 실제 1440×721 데이터의 UI 로드 성공 여부는 .NET Godot 실행 환경에서 추가 확인이 필요하다.
- 프로젝트 코드 변경은 승인된 한 줄에 한정했다.
