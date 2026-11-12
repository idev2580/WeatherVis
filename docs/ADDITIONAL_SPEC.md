# Additional Spec (SPEC 보완 기록)

`docs/SPEC.md`는 수정하지 않는다. SPEC에 없는 부분은 사용자에게 먼저 질문하고,
답변받은 내용만 여기에 기록한다.

## 확정 사항

- A-3 (2026-11-03, 사용자 답변): ScreenSplitController의 분할 구성은
  고정 프리셋(1/2/4)이 아니라 행×열 직접 지정으로 한다.
  (Plan 5 재작성에 반영 예정.)
- A-4 (2026-11-03, 사용자 답변): 5종 Projection의 셰이더는
  투영별로 따로 만든다 (단일 셰이더 분기 채택 안 함).
- A-5 (2026-11-03, 사용자 답변): 실행 순서 교체. DataSelector+파생값 작업을
  Visualization 작업보다 먼저 수행한다 (Plan.md에서 구 Plan 5와 구 Plan 6의
  자리를 교체). 이에 따라 Plan 5 임시 채널 규칙안은 폐기한다.
  채널은 DataSelector가 정한다.
- A-6 (2026-11-03, 사용자 답변): 선택된 Visualization 셀의 표시 방식은
  테두리 강조로 한다.
- A-7 (2026-11-04, 사용자 답변): EarthModel 투영 선택은 전체 공유이다.
  (셀마다 개별 선택이 아니라, 한 곳에서 바꾸면 모든 셀에 함께 적용.)
  선택 UI는 LeftPanel > VisualizationConfigurationPanel에 둔다.
- A-8 (2026-11-04, 사용자 답변): 셀 Label은 채널 자동 표시이다.
  (데이터셋/변수/레벨/유도값 텍스트 자동 생성, 별도 입력 UI 없음.)
- A-9 (2026-11-04, 사용자 답변): 값→색상 컬러맵은 Viridis 계열이다.
  (1차 질문에서 None of the above → 재질문으로 확정. 결측 회색 유지.)

- A-1 (2026-11-03, 사용자 답변): time 좌표 표시는 units를 파싱해 날짜시각으로
  표시한다. 실측 units는 `hours since 1959-01-01`, calendar는
  `proleptic_gregorian`이다.
- A-2 (2026-11-03, 사용자 답변): 실데이터 샘플
  `data/samples/wb2_era5_64x32_sample.zarr`(351KB)를 repo에 유지한다.
  내용: time 6스텝(0..30), 2m_temperature 6스텝, temperature 2스텝, 좌표 포함.
  출처: `gs://weatherbench2/datasets/era5/1959-2023_01_10-6h-64x32_equiangular_conservative.zarr`.

- A-10 (2026-11-12, 사용자 답변): 구면 카메라는 기본적으로 모든 셀을 함께 조작한다.
  질문에서 제안한 왼쪽 드래그 회전, 휠 확대·축소, 더블클릭 초기화를 적용한다.
- A-11 (2026-11-12, 사용자 요청): Cell별 설정 제목은 설정 블록의 상단 대신 왼쪽에 둔다.
  Data Import, Data Load, Screen Split, Data Selector는 시각적으로 분리된 영역으로 표시한다.

- A-12 (2026-11-12, 사용자 요청): 구면 렌더링 뷰는 1:1로 제한하지 않고
  셀의 가용 렌더 영역 전체를 사용한다. 셀의 실제 가로세로 비율로 투영한다.

## 실측 사실 (WB2 ERA5 64x32, 2026-11-03 확인)

- F-1: zarr **v2**이다 (`.zgroup` 존재, `zarr.json` 없음, 통합 `.zmetadata` 있음).
- F-2: 변수 차원 순서는 `(time, longitude, latitude)`이다
  (예: `2m_temperature` shape `[93544, 64, 32]`,
  `_ARRAY_DIMENSIONS: ["time", "longitude", "latitude"]`). 축 순서를
  위치로 가정하면 안 되고 이름 기반으로 매핑해야 한다.
- F-3: time은 int64 6시간 간격 93544스텝. latitude float64 32점
  (-87.1875..87.1875, 극 없음). longitude float64 64점 (0..354.375).
  level int64 13점 (50..1000). 압축은 blosc.
- F-4: 변수명은 `2m_temperature`, `temperature`, `geopotential` 등 SPEC과 일치.

## 미확정 사항 (사용자 무응답, 결정 없음)

- U-1: zarr v3 대응 범위. (실측은 v2이므로 v2 지원은 필수. v3 추가 대응 여부는 미정.)
- U-2 (2026-11-03, 사용자 지시로 해결): 축 순서는 무엇이든 이름 기반으로 읽어야 한다.
  합성 픽스처는 현행 순서 그대로 두고, 오히려 순서와 무관함을 테스트로 증명한다.
  (Plan 3 DataCache 구현 시 축 매핑은 `_ARRAY_DIMENSIONS` 이름 기준 + 순서 뒤바꾼 케이스 테스트.)
- U-3: units가 없는 스토어의 시간 표시 방식.
