# 개발 이력: WB2 1440x721 다운로드 스크립트 + .venv/.vscode git 정리

- 일시: 2026-11-12 (Asia/Seoul 야간 작업 아님, UTC 11-12)
- 요청: data/scripts에 WB2 1440x721 48시간분 zarr 다운로드 스크립트(xarray 사용),
  .venv git 제외 + venv 생성 스크립트, .vscode git 제외

## 한 일

- [data/scripts/download_wb2_48h.py](../data/scripts/download_wb2_48h.py):
  `gs://weatherbench2/datasets/era5/1959-2023_01_10-wb13-6h-1440x721_with_derived_variables.zarr`
  (공식 data-guide의 1440x721 파일)에서 `--hours`(기본 48)만큼 잘라 zarr **v2**
  consolidated로 저장. 스텝 수는 time 좌표 간격에서 자동 계산
  (`--step-hours` 수동 지정 가능). 기본 `--dst`
  `data/cache/wb2_era5_1440x721_48h.zarr` (gitignore 대상이라 대용량도 안전).
  기본 변수 `2m_temperature` (약 33MB/48h), `--variables`로 추가 가능.
- [data/scripts/requirements-data.txt](../data/scripts/requirements-data.txt):
  xarray, zarr, gcsfs, fsspec, numpy (make_fixtures.py와 공유).
- [setup_venv.sh](../setup_venv.sh): 프로젝트 로컬 `.venv` 생성 + 위 requirements
  설치 (python-env 스킬 준수: 프로젝트 내부 `.venv`, system pip 오염 없음).
- `.gitignore`: `.venv/` 추가, `.vscode/*` + 예외 → `.vscode/` 전체 제외로 변경.
- `git rm -r --cached .venv`로 추적 중이던 .venv 3115개 파일 인덱스에서 제거
  (워킹트리는 유지). `.vscode/`는 이미 미추적 상태였고 무시 규칙만 확정.
  커밋은 하지 않음 (사용자 승인 전).

## 검증

- `--help` 정상.
- 로컬 픽스처 `data/samples/mini_gt.zarr`로 `--hours 12` 실행:
  2스텝 슬라이스, 청크 `(1,9,16)`/`(1,1,9,16)`, `.zmetadata` 포함 v2 저장,
  reopen sizes 일치 확인.
- 수정 2건 (테스트 중 발견): 숫자 time 좌표(int64, units 없음) 지원,
  NaN/NaT 차분 건너뛰기 (mini_gt의 time 선두 0이 fill-value 마스킹으로 NaN이 됨).
- 실제 GCS 다운로드는 미검증: 샌드박스에 외부 네트워크(DNS)가 없어
  `storage.googleapis.com` 접속 불가. URL은 공식 data-guide에서 확인한 경로이며,
  네트워크 되는 환경에서 `./setup_venv.sh` 후
  `.venv/bin/python data/scripts/download_wb2_48h.py --hours 6` (1스텝 약 4MB)으로
  먼저 확인 권장.
- C# 회귀 스위트는 이번 변경과 무관하여 미실행. 유지 테스트 미추가
  (단일 데이터 스크립트, 저장소 테스트 체계는 C# dotnet 기준).

## 참고

- `data/samples/wb2_era5_64x32_sample.zarr`는 변수별 time 길이가 달라
  (`temperature` 2스텝) xarray 단일 open이 불가하므로 테스트용으로 부적합.
  `mini_gt.zarr`로 검증함.
- ALLOWED_LIBRARIES.md는 앱/네이티브 의존성 목록이라 건드리지 않고,
  데이터 스크립트 의존성은 requirements-data.txt에 둠. 등재를 원하면 요청 바람.

## 후속 (사용자 확정)

- ALLOWED_LIBRARIES.md 미등재 확정 (프로그램 구현용이 아니라 데이터 다운로드 전용이므로).
- 대신 venv 구성 방법이 명확해야 한다는 요청에 따라 동작 검증 + README 문서화:
  `./setup_venv.sh` 실실행으로 requirements 설치 경로 검증 (imports OK),
  `python3 -m venv` 생성 능력은 /tmp에서 별도 확인 후 삭제.
  README에 "전체 해상도 데이터 받기" 절 추가 (절차 + ALLOWED_LIBRARIES 비대상 명시).
