#!/bin/sh
# NeuralGCM ↔ ERA5 비교용 WB2 샘플을 data/samples/에 받는다.
# 루트에서 실행: data/scripts/download_samples.sh [대상...]
#
# 대상 (생략 시 전부, 다 받은 출력은 건너뛰고 받다 만 출력은 이어받음.
#       처음부터 다시 받으려면 OVERWRITE=1):
#   era5_1p5   ERA5 1.5도(240x121 등각) GT, 2020-01-01 00Z ~ +372h, 6h   (약 0.1 GB)
#   ngcm_ens   NeuralGCM 앙상블 1.5도, 초기 2020-01-01 00Z, 0~372h, 50멤버 (약 2~4 GB)
#   ngcm_det   NeuralGCM 결정론 1.5도, 초기 2020-01-01 00Z, 0~360h      (약 0.2 GB)
#   era5_0p25  ERA5 0.25도(1440x721) GT, 2020-01-01 00Z ~ +360h, 6h     (약 3.6 GB)
#
# 변수는 temperature, geopotential, 레벨은 ERA5 13레벨이다.
# 원본에 리드타임이 이보다 짧으면 있는 만큼만 받는다.
set -eu
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$ROOT"

PY="$ROOT/.venv/bin/python"
[ -x "$PY" ] || { echo "먼저 ./setup_venv.sh를 실행하라" >&2; exit 1; }

WB2=gs://weatherbench2/datasets
BASE=2020-01-01T00:00
VARS="temperature geopotential"
LEVELS="50 100 150 200 250 300 400 500 600 700 850 925 1000"
OUT=data/samples

# run <출력 경로> <download_wb2.py 인자...>
# 다 받은 출력은 건너뛰고, 받다 만 출력은 이어받는다.
# 원격 읽기가 멈추면(종료 코드 75) 최대 RETRIES번 다시 이어받는다.
run() {
  dst=$1; shift
  if [ "${OVERWRITE:-0}" = 1 ]; then
    mode=--overwrite
  elif [ -e "$dst" ] && [ ! -e "$dst/.download_progress" ]; then
    echo "skip: $dst (이미 있음, OVERWRITE=1로 다시 받기)"
    return
  else
    mode=--resume
  fi
  try=0
  while :; do
    rc=0
    "$PY" data/scripts/download_wb2.py --dst "$dst" $mode \
      --base-time "$BASE" --variables $VARS "$@" || rc=$?
    [ $rc -eq 0 ] && return
    try=$((try + 1))
    if [ $rc -ne 75 ] || [ $try -gt "${RETRIES:-5}" ]; then
      echo "실패: $dst (종료 코드 $rc)" >&2
      exit $rc
    fi
    echo "retry $try: $dst 이어받기"
    mode=--resume
  done
}

target() {
  case "$1" in
    era5_1p5)
      run "$OUT/wb2_era5_240x121_2020010100_372h.zarr" \
        --src "$WB2/era5/1959-2023_01_10-6h-240x121_equiangular_with_poles_conservative.zarr" \
        --lead-hours 372 --step-hours 6 ;;
    ngcm_ens)
      run "$OUT/wb2_neuralgcm_ens_240x121_2020010100_372h.zarr" \
        --src "$WB2/neuralgcm_ens/2020-240x121_equiangular_with_poles_conservative.zarr" \
        --levels $LEVELS ;;
    ngcm_det)
      run "$OUT/wb2_neuralgcm_deterministic_240x121_2020010100_360h.zarr" \
        --src "$WB2/neuralgcm_deterministic/2020-240x121_equiangular_with_poles_conservative.zarr" \
        --levels $LEVELS ;;
    era5_0p25)
      run "$OUT/wb2_era5_1440x721_2020010100_360h.zarr" \
        --lead-hours 360 --step-hours 6 ;;
    *)
      echo "알 수 없는 대상: $1 (era5_1p5 ngcm_ens ngcm_det era5_0p25)" >&2
      exit 2 ;;
  esac
}

if [ $# -eq 0 ]; then
  set -- era5_1p5 ngcm_det ngcm_ens era5_0p25
fi
for t in "$@"; do
  echo "=== $t"
  target "$t"
done
echo "all done"
