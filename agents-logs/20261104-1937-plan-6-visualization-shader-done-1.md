# Plan 6 완료 기록 — Visualization + 셰이더 (핵심)

- 일시: 2026-11-04 19:37
- 상태: 완료. 회귀 ALL PASS, 게임 빌드 0 오류, 엔진 스모크 21/21,
  5종 투영 스크린샷 육안 확인.

## 사용자 결정 (docs/ADDITIONAL_SPEC.md 기록)

- A-7: 투영 선택은 전체 공유 (셀별 개별 아님).
- A-8: 셀 Label은 채널 자동 표시 (`GT · 2m_temperature @ NoLevel · raw` 형식).
- A-9: 컬러맵은 Viridis 계열 (1차 질문 None of the above → 재질문으로 확정).

## 구현

- 셰이더 6종 (`shaders/`): `earth_sphere/equiangular/mercator/robinson/
  mollweide.gdshader` + `colorbar.gdshader`. canvas_item + ColorRect 쿼드,
  픽셀별 위경도 역산 → `Texture2DArray`(R32F, nearest) 샘플링.
  Robinson 테이블·Mercator YMax는 C# 단일 출처를 uniform으로 전달.
  (Godot 셰이더는 fragment 내 `return` 금지 → if/else 구조.)
- `scripts/Viz/`: `Visualization.cs`(셀: Label+EarthModel+Colorbar, GPU 1회
  업로드 후 프레임은 레이어 인덱스만 변경, 리드 변경 시 재해석),
  `VisualizationPanel.cs`(분할 재배치), `ScreenSplitController.cs`(행×열
  1..4 + 공유 투영 선택), `Colorbar.cs`(범위 표시), `HoverProbe.cs`(순수 C#
  호버 수학), `EarthProjection.cs`(이분법 Mollweide 정방향, GLSL 일치
  반올림, 투영별 aspect 비).
- `AppState`: 공유 `Projection` + `SetProjection` + `ProjectionChanged`,
  `Load()` 순서 수정 (LoadChanged 발사 전에 셀 규칙 확정).
- `ChannelOptions.Describe`: 셀 라벨 생성 (순수 C#, 테스트 포함).
- `scenes/Main.tscn`: ScreenSplitController + VisualizationPanel 배선,
  왼쪽 패널 스크롤 래퍼, grow 수정 (아래 참조).

## 검증

- 회귀 §19~22: 4종 평면투영 정→역 왕복, 구 중심/배경 판정, aspect 비,
  호버-캐시 직접 대조, 라벨 4종, 공유 투영 기본/이벤트.
- 엔진 스모크(임시, 삭제됨): import→load→2x2→채널→프레임/리드→5종 투영→
  셀 선택 21/21 통과, 셰이더 오류 0.
- Xvfb 실렌더 스크린샷 8장 육안 확인: TopBar/좌패널/2x2 셀/라벨/컬러바/
  선택 테두리/5종 투영 형상 모두 정상.

## 잡은 버그

1. Mollweide 정방향 Newton이 고위도에서 발산 → 이분법 50회로 교체.
2. `Load()`가 셀 규칙 확정 전에 `LoadChanged`를 발사해 셀이 빈 목록을
   읽고 크래시 → 셀 확정 후 이벤트 발사 + 셀 빈 상태 가드.
3. Godot fragment `return` 금지 → 셰이더 5종 if/else 재작성.
4. **레이아웃 붕괴**: 왼쪽 패널이 길어지면 Layout 최소높이 > 뷰포트,
   `grow_vertical=both`가 오버플로를 중앙정렬 → TopBar 실종·셀 어긋남.
   수정: grow를 end로 + 왼쪽 패널 ScrollContainer 래퍼.

## 비고 (툴체인)

- 시스템 dotnet workload 리졸버 고장 → `~/.wvd/dotnet-root` 섀도우 +
  `~/.wvd/dotnet.sh` 래퍼로 빌드/실행. 렌더 검증은 Xvfb+llvmpipe.
- 기본 투영은 Equiangular (전체 필드 조망). Sphere 기본 선호 시 1줄 변경.
- 임시 검증 파일(Smoke/StageDriver/프로브/autoload)은 모두 삭제됨.
- CRPS 목업 범위가 g4 표시에서 min==max처럼 보이나 실제론 미세 차이로
  전체 viridis 구간을 사용 (표시 자릿수 문제, 값은 정상).
