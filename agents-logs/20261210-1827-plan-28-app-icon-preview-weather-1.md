# Plan 28 — macOS 미리보기 스타일 기상 앱 아이콘 제작 및 적용

## 요청
WeatherVis 앱을 위해 macOS의 '미리보기(Preview)' 아이콘과 유사한 스타일이면서 보고 있는 대상이 기상 정보임을 드러내는 SVG 아이콘을 제작하고 앱 아이콘으로 설정한다.

## 디자인 및 구현 결정
- **스타일 (macOS Preview 오마주)**:
  - 1024×1024 캔버스에 표준 macOS squircle(824×824, `rx=185`) 흰 테두리 사진 카드 프레임과 우하단에 걸쳐 놓인 크롬 베젤·다크 핸들 확대경(loupe) 구성.
- **기상 정보 표현 (WeatherVis 정체성)**:
  - `shaders/colorbar.gdshader`와 동일한 Viridis 컬러맵(`#440154` → `#3B528B` → `#21918C` → `#5DC863` → `#FDE725`) 기반 기상장, 곡선 위경도 격자, 등압선, 좌하단 미니 Viridis 컬러바 배치.
  - 작은 Dock 크기(32px·64px)에서도 기상 앱임이 즉시 식별되도록 좌상단에 해와 구름 모티프 배치.
  - 확대경 렌즈 내부에는 WeatherVis의 등각 격자(nearest 샘플링) 시각화를 표현하는 확대된 Viridis 격자 셀과 반시계 방향 저기압 바람 유선을 배치.
- **Godot SVG(ThorVG) 호환성**:
  - `<filter>`, `<text>`, CSS `<style>`을 사용하지 않고 순수 기본 도형·그라디언트·`clipPath`·다중 반투명 레이어 그림자로만 작성해 Godot과 macOS 렌더러 간 일관된 출력을 보장.
- **macOS `.icns` 병행 생성**:
  - Godot 4의 `project.godot`(`config/icon`)은 SVG를 직접 사용하지만, macOS `.app` 번들 내보내기 및 네이티브 Dock 아이콘은 `.icns`가 필요하므로 `app_icon.svg`로부터 10개 해상도(`16×16` ~ `512×512@2x`)를 `rsvg-convert`로 직접 래스터화해 `assets/icons/app_icon.icns`로 패키징.

## 변경 파일
- `assets/icons/app_icon.svg`: 1024×1024 벡터 앱 아이콘 원본.
- `assets/icons/app_icon.icns`: `app_icon.svg` 기반 10종 해상도 macOS 아이콘 번들.
- `project.godot`: `[application]`에 `config/icon="res://assets/icons/app_icon.svg"`, `config/macos_native_icon="res://assets/icons/app_icon.icns"` 추가.
- `export_presets.cfg`: macOS 프리셋(`preset.1.options`)의 `application/icon="res://assets/icons/app_icon.icns"` 설정.
- `Plan.md`: Plan 28 기록 및 완료 체크.

## 검증
- `rsvg-convert`로 1024px, 256px(다크 배경), 128px, 64px, 32px PNG를 렌더링해 시인성·그림자·유선 정렬·구름/해 비율을 육안 확인 후 1차 수정 및 재검증.
- `file assets/icons/app_icon.icns` 및 `sips -g all` / `sips -s format png` 라운드트립으로 macOS ImageIO 디코딩(1024×1024 RGBA, `com.apple.icns`) 정상 확인.
- 미실행: 로컬 PATH에 Godot 4.7 .NET 바이너리가 없어 에디터 임포트(`.svg.import` 생성) 및 macOS `.app` 최종 내보내기 실행은 Godot 에디터에서 확인 필요.
