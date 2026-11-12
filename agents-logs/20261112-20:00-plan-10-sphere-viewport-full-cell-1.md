# Plan 10 — 구면 뷰 전체 셀 영역 사용

사용자 요청: 구면 카메라 뷰의 1:1 제한을 해제하고 셀 영역을 채운다. A-12 기록.

- 원인: ApplyProjection이 Sphere에도 고정 Ratio=1을 적용하여 AspectRatioContainer가 정사각형 quad를 만들었음.
- 수정: 구면에서는 컨테이너의 실제 가로/세로로 Ratio를 설정하고 컨테이너 Resized에도 갱신. 평면 투영의 고정 비율 유지.
- 셰이더 aspect는 기존 EarthRect.Resized 경로, 호버는 실제 EarthRect.Size 경로를 사용하여 일치.
- NativeSmoke에 1×3 및 3×1 셀에서 quad의 크기/위치와 shader aspect 확인 추가.

## 검증 결과

- dotnet build --no-restore: 오류 0, 기존 sandbox NuGet 캐시 경고 NU1900 1개.
- headless NativeSmoke: SPHERE VIEWPORT PASS, UI SMOKE PASS, NATIVE SMOKE PASS, 종료 0.
- GPU NativeSmoke: Metal 4.0 / Forward+ / Apple M4에서 동일한 3개 검사 통과.
- 1×3(세로로 긴 셀), 3×1(가로로 긴 셀) 모두 EarthRect의 크기가 가용 컨테이너와 일치하고 위치가 원점이며 shader aspect가 실제 너비/높이와 일치함을 검사.
- headless dummy window의 초기 뷰포트 크기가 0이어서 검증 장면에만 1600×900 논리 크기를 명시하고 중첩 컨테이너의 queued sort 완료를 기다림. GUI 창은 원래의 반응형 앵커를 유지.
- 기존 공유 카메라 회전/줌/초기화, 변수별 레벨, 실제 WB2 읽기·로드·투영 검증도 통과.
- git diff --check 통과. 추가 라이브러리 없음, docs/SPEC.md 변경 없음.
- 최종 빌드의 샘플 실행 창을 열어둠.

Plan 10 완료.
