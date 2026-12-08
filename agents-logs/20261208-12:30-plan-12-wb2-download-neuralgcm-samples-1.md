# 개발 이력: Plan 12 — WB2 다운로드 스크립트 정리 + NeuralGCM 비교 샘플

- 일시: 2026-12-08
- 요청: NeuralGCM 1.5°와 ERA5 1.5° 비교 샘플을 예보 최대 리드타임으로 받고,
  ERA5 0.25°는 360h를 6h 간격으로 받을 수 있게 할 것. 이름이 잘못된 스크립트 수정.

## 사전 조사 (WB2 버킷 실측, 2026-12-08)

- ERA5 0.25°: `era5/1959-2023_01_10-wb13-6h-1440x721_with_derived_variables.zarr`,
  float32, 청크 time 1스텝. 압축 크기 실측: 단일 레벨 약 2.35 MB/스텝, 13레벨 약 29.5 MB/스텝.
- NeuralGCM: 2020년만. 512x256·256x128은 가우시안 격자(위도 간격 불균일),
  240x121은 등각(극 포함). 결정론 리드 0–360h(31), 앙상블 0–372h(32), 12h 간격.
  37개 기압면 변수만 있고 지상 변수 없음. 앙상블 차원 `realization`(50).
- 앱의 `DerivedMetrics.TruthGrid`/`Extract`는 리그리딩 없이 예보 h×w로 GT를 인덱싱한다.
  격자가 다르면 비교값이 오류 없이 틀리므로, 같은 240x121 격자의 ERA5로 비교하기로 함.

## 사용자 결정

- NeuralGCM 앙상블 + 결정론 둘 다, `temperature` + `geopotential` 13레벨,
  기준시각 2020-01-01 00Z, ERA5 0.25°도 같은 시각부터 +360h(6h).

## 한 일

- `data/scripts/download_wb2_48h.py` → `data/scripts/download_wb2.py` (git mv, 48h 전용이 아님).
  - `prediction_timedelta` 유무로 예보/GT 자동 판별.
  - `--base-time`, `--lead-hours`(끝 포함), `--step-hours`(기준시각 배수만 남김), `--levels`.
  - 원본 청크 크기만큼씩 읽어 `append_dim`으로 이어 쓰기 → 전체를 RAM에 올리지 않음.
  - 출력: zarr v2, blosc lz4, 데이터 청크는 위경도·앙상블 통째 + 나머지 1.
    리드타임은 정수 `hours`로 고정(앱이 원시값을 hours로 읽음).
  - 재오픈 검증: 크기, 리드 units, 변수별 nansum·결측 수 일치.
  - 인덱스 모드(`--start/--hours`)와 `--date-start/--date-end`는 `--base-time/--lead-hours`로 대체.
- `data/scripts/download_samples.sh`: 4개 대상(era5_1p5, ngcm_ens, ngcm_det, era5_0p25) 일괄,
  이미 있으면 건너뜀(`OVERWRITE=1`).
- README 데이터 받기 절차, requirements-data.txt 주석 갱신.

## 검증

- scratchpad 합성 WB2형 스토어(realization·hours since·리드 hours·원본형 청크)로:
  예보 레벨 선택·리드 상한, GT 구간+stride, 오류 3종(없는 초기시각/레벨, 기존 출력) 확인.
  출력 .zarray(v2, blosc lz4), 리드 원시값 `[0 12 … 72]` int64, 원본 대비 값 완전 일치.
- 실제 다운로드 1차: ERA5 1.5°·NeuralGCM 결정론 완료 후, 앙상블이 28/32리드에서
  gcsfs 요청이 타임아웃 없이 멈춤(약 2.5시간 I/O 0). 프로세스 종료, 불완전 출력 삭제.
- 대응: 블록 읽기를 데몬 스레드로 돌려 `--block-timeout`(기본 600초) 초과 시 종료 코드 75,
  블록마다 `<dst>/.download_progress` 기록, `--resume`은 기록 지점 뒤 꼬리를 잘라내고 이어받음.
  완료·검증 후 진행 파일 삭제. `download_samples.sh`는 75면 최대 5회 이어받기,
  진행 파일 없는 기존 출력은 완료로 보고 건너뜀.
  합성 스토어로 시험: 꼬리를 -999로 망가뜨린 뒤 resume → 원본과 완전 일치, 타임아웃 rc=75.
- 실제 다운로드 2차: 전부 완료 (재시도 없음).

| 출력 | 크기(디스크) | 형태 | 확인 |
|---|---|---|---|
| wb2_era5_240x121_2020010100_372h.zarr | 121 MB | time 63, level 13 | time 534720..535092 (hours since 1959-01-01 = 2020-01-01 00Z ~ +372h) |
| wb2_neuralgcm_deterministic_240x121_2020010100_360h.zarr | 60 MB | time 1, lead 31 | lead 0..360 int64 hours, time 408 (hours since 2019-12-15 = 2020-01-01 00Z) |
| wb2_neuralgcm_ens_240x121_2020010100_372h.zarr | 2.9 GB | realization 50, time 1, lead 32 | lead 0..372 |
| wb2_era5_1440x721_2020010100_360h.zarr | 3.4 GB | time 61, level 13 | time 534720..535080 (+360h, 6h) |

- 각 출력은 스크립트의 재오픈 검증(크기, 리드 units, 변수별 합계·결측 수) 통과.
- 미확인: 앱에서 실제 Import/Load (PATH의 Godot이 .NET판이 아님, Plan 11과 같은 사정).
