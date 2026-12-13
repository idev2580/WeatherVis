# Plan 27 — 내보낸 앱이 외부 파일 대신 엉뚱한 데이터를 읽는 문제 (3)

## 요청
내보낸 앱으로 외부 파일을 열면 이상한 것을 읽는다.

## 원인
- `NativeZarrReader.ResolveLibraryPath()`가 `res://native/build/macos/arm64/template_release/libweather_vis_zarr.dylib`만 찾았다.
  내보낸 앱에는 그 경로가 없고, Godot가 dylib을 `Contents/Frameworks/weather_vis_zarr.dylib`(접두사 `lib` 없음)로 넣는다.
- `DatasetListPanel.CreateDefaultReader()`는 네이티브 로드가 실패하면 경고만 남기고 `ZarrBridgeMock`으로 넘어간다.
  그래서 어떤 파일을 골라도 mock의 합성 데이터가 보였다.

## 변경
- `scripts/Core/NativeZarrReader.cs`: 후보 경로를 순서대로 찾는다 — 프로젝트 빌드 경로 → (macOS) `<실행 파일>/../Frameworks/` → 실행 파일 폴더.
  각 폴더에서 `weather_vis_zarr.*`와 `libweather_vis_zarr.*` 둘 다 본다. `WEATHER_VIS_ZARR_LIB` 우선은 그대로. 못 찾으면 예전처럼 프로젝트 빌드 경로를 돌려준다.
- `scripts/Main.cs`: 시작할 때 찾은 라이브러리 경로를 출력하고, 없으면 "imports will use mock data" 경고.
- `Plan.md`(Plan 27 갱신).

## 검증
- `dotnet build` 오류 0. 헤드리스 내보내기 종료 코드 0, ERROR/WARNING 0건.
- 내보낸 앱을 작업 폴더 `/`에서 실행: `Native reader library: .../WeatherVisGodot.app/Contents/Frameworks/weather_vis_zarr.dylib` 출력, ERROR 0건.
- 번들 안 dylib으로 `data/samples/wb2_era5_64x32_sample.nc`의 스키마 읽기 성공(별도 프로세스에서 직접 호출).
- 결과물을 `../WeatherVisGodot.dmg`에 다시 두었다.
- 미실행: 내보낸 앱 UI에서 실제 Import → Load. zarr 읽기는 별도 프로세스 호출로는 확인 못 함(Godot 밖에서 부르면 디버그·릴리스 dylib 모두 비정상 종료해서 판단 불가).

## 남은 것
- 네이티브 로드 실패 시 조용히 mock으로 넘어가는 동작은 그대로다(내보낸 앱에서는 오류로 알리는 편이 안전).
- 기본 캐시 폴더 `data/cache`는 작업 폴더 기준 상대 경로다. Finder에서 실행하면 작업 폴더가 `/`라 캐시 쓰기가 실패한다(예외는 잡혀서 캐시 없이 동작). 기본값을 바꿀지는 사용자 결정 필요.
