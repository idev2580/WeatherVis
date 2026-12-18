# Plan 27 — macOS 내보내기 준비 (arm64, ad-hoc 서명)

## 요청
macOS로 내보낼 때 서명을 어떻게 할지 정하고, 프리셋을 arm64로 바꾸고 릴리스 dylib을 빌드한다.

## 확인 (변경 전)
- `export_presets.cfg` macOS 프리셋: `binary_format/architecture="universal"`, `codesign/codesign=3`, identity 비어 있음, 공증 꺼짐.
- `native/build/macos/`에는 `arm64/template_debug`만 있었다. `zarr_bridge.gdextension`이 가리키는 x86_64·release 경로에는 파일이 없었다.
- 키체인의 서명 인증서는 Apple Development 하나뿐(Developer ID Application 없음 → 공증 불가).

## 사용자 결정
- 학기 프로젝트용이고 팀원 한 명만 열면 되므로 ad-hoc 서명으로 간다(받는 쪽에서 "그래도 열기").
- 프리셋은 arm64 전용.

## 변경
- `export_presets.cfg`: macOS 프리셋 `binary_format/architecture` `universal` → `arm64`.
- 릴리스 dylib 빌드(소스 변경 없음):
  ```
  cmake -S native -B native/build/cmake-release -G Ninja -DCMAKE_BUILD_TYPE=Release \
    -DGODOTCPP_TARGET=template_release -DPython3_EXECUTABLE="$(brew --prefix)/bin/python3"
  cmake --build native/build/cmake-release --target weather_vis_zarr --parallel
  ```
  (`TARGET=template_release ./setup_all.sh`의 네이티브 빌드 부분과 같다.)
- `Plan.md`(Plan 27).

## 검증
- 빌드 종료 코드 0. 결과물 `native/build/macos/arm64/template_release/weather_vis_zarr.dylib`:
  arm64, 진입 심볼 `weathervis_zarr_init` 있음, 시스템 라이브러리만 참조, 링커 ad-hoc 서명.
- 미실행: Godot에서의 실제 macOS 내보내기와 내보낸 앱 실행, 다른 맥에서의 Gatekeeper 동작.

## 참고
- 팀원 맥이 Intel이면 x86_64 dylib 빌드와 프리셋 변경이 추가로 필요하다.
- 다른 맥에서 "손상되었기 때문에 열 수 없습니다"가 뜨면 `xattr -dr com.apple.quarantine <앱>.app`.
