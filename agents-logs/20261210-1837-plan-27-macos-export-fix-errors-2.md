# Plan 27 — macOS 내보내기 오류 수정 (2)

## 요청
에디터에서 macOS 내보내기가 오류로 실패한다. 직접 내보내 보고 고친다.

## 재현 (헤드리스)
`"$GODOT" --headless --path . --export-release "macOS" <경로>.dmg`

1. `This project contains C# files but no solution file was found ... WeatherVisGodot.sln` (C# 파일마다 발생).
2. 프리셋 `arm64`: `요청한 템플릿 바이너리 "godot_macos_release.arm64"을(를) 찾을 수 없습니다` — 공식 4.7.2 mono 템플릿(`macos.zip`)에는 `godot_macos_{debug,release}.universal`만 있다.
3. 프리셋 `universal`: `Failed to open .../native/build/macos/x86_64/template_release/weather_vis_zarr.dylib`. 내보내기는 "완료"되지만 `Contents/Frameworks`가 비어 네이티브 dylib이 앱에 없었다.
4. 내보낸 앱 실행: `Node not found: .../ImportSection/Padding/Content/DatasetList` 등 4건 + `Main._Ready` NullReferenceException. 프로젝트에서 바로 실행하면 안 나고 내보낸 앱에서만 난다.

## 변경
- `WeatherVisGodot.sln`(신규): `dotnet new sln --format sln` + `WeatherVisGodot.csproj`.
- `export_presets.cfg`: macOS 아키텍처를 `universal`로(1차 로그의 `arm64` 변경을 되돌림). 그 밖의 값은 건드리지 않았다.
- `native/zarr_bridge.gdextension`: `macos.{debug,release}.arm64` → `macos.{debug,release}`(같은 arm64 dylib), `macos.*.x86_64` 두 줄 삭제.
  universal 내보내기는 arm64·x86_64 태그 각각으로 라이브러리를 찾으므로, 태그 없는 항목 하나가 양쪽에 걸려 한 번만 복사된다.
- `scenes/Main.tscn`: `ImportSection`·`LoadSection`·`SplitSection`·`SelectorSection`에 `[editable path="..."]` 추가.
  인스턴스한 `SidebarSection` 내부 노드(`Padding/Content`) 아래에 자식을 둔 구조인데 표시가 없어, 내보내기용 변환을 거친 씬에서 자식이 빠졌다.
- `Plan.md`(Plan 27 갱신).

## 검증
- 헤드리스 내보내기: 종료 코드 0, ERROR/WARNING 0건.
- 내보낸 앱(`.dmg`에서 꺼낸 `.app`): `codesign --verify --deep --strict` 통과(ad-hoc), `Contents/Frameworks/weather_vis_zarr.dylib` 포함.
- 내보낸 앱 실행(`--quit-after`): ERROR 0건, `Derived compute: GPU`, `WeatherVisGodot bootstrap ready.` 출력, `vmmap`에서 dylib 매핑 확인.
- 결과물을 프리셋 경로 `../WeatherVisGodot.dmg`에 두었다.
- 미실행: 내보낸 앱에서 실제 데이터 Import/Load UI 조작(릴리스 템플릿은 씬 경로 지정 실행을 막아 NativeSmoke를 앱 안에서 못 돌림), 다른 맥에서의 Gatekeeper 동작.
- 프로젝트에서 `NativeSmoke` 헤드리스: 실패 — `CheckNetcdfParity`에서 `ImportRejectedException: Ensemble member dim required. Candidates: number.`
  (`NativeSmoke.cs:287`). 확장 로드 이후의 Import 로직 검사이며 이번 변경과 무관한 경로다. 이번 작업에서는 고치지 않았다.

## 참고
- 앱 본체는 universal이지만 네이티브 dylib이 arm64뿐이라 Intel 맥에서는 데이터 읽기가 동작하지 않는다.
- 에디터가 열려 있으면 메모리의 프리셋으로 `export_presets.cfg`를 다시 써 버린다(이번에 `application/icon`이 빈 값으로 바뀐 상태였다. 커밋된 값은 `res://assets/icons/app_icon.icns`). 사용자 요청으로 그 한 줄을 커밋된 값으로 되돌렸다.
