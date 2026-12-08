#!/usr/bin/env python3
"""WeatherBench2 zarr에서 기준시각 + 리드타임 구간만 잘라 로컬 zarr(v2)로 저장한다.

원본에 `prediction_timedelta`가 있으면 예보(Forecast), 없으면 GT로 보고 고른다.

- 예보: `time`(초기시각)이 --base-time인 한 개를 고르고,
  리드타임 0..--lead-hours(생략 시 원본의 전체 리드타임)를 가져온다.
- GT:   time이 [--base-time, --base-time + --lead-hours] (양끝 포함)인 스텝을
  가져온다. --lead-hours 생략 시 360h.

--step-hours를 주면 기준시각에서 그 배수만큼 떨어진 스텝만 남긴다(예: 6).
--levels를 주면 해당 기압면만 남긴다.

블록(원본 청크 크기) 단위로 읽어서 이어 쓰므로 전체를 RAM에 올리지 않는다.
블록 읽기가 --block-timeout 초 넘게 멈추면 종료 코드 75로 끝나고,
--resume으로 다시 실행하면 마지막으로 다 쓴 블록 다음부터 이어 받는다.
리드타임(prediction_timedelta)은 앱이 읽는 대로 정수 hours로 저장한다.

필요 패키지: data/scripts/requirements-data.txt (xarray, zarr, gcsfs 등)
venv 준비: ./setup_venv.sh

예:
  # ERA5 0.25도 GT, 2020-01-01 00Z부터 +360h, 6h 간격
  .venv/bin/python data/scripts/download_wb2.py \\
      --variables temperature geopotential --base-time 2020-01-01 \\
      --lead-hours 360 --step-hours 6

  # NeuralGCM 앙상블 1.5도, 2020-01-01 00Z 초기시각 1개, 전체 리드타임
  .venv/bin/python data/scripts/download_wb2.py \\
      --src gs://weatherbench2/datasets/neuralgcm_ens/2020-240x121_equiangular_with_poles_conservative.zarr \\
      --variables temperature --levels 500 850 --base-time 2020-01-01

여러 샘플을 한 번에 받으려면 data/scripts/download_samples.sh를 쓴다.
"""

import argparse
import os
import re
import shutil
import sys
import threading
from datetime import datetime, timezone

import numpy as np
import xarray as xr

SRC_DEFAULT = ("gs://weatherbench2/datasets/era5/"
               "1959-2023_01_10-wb13-6h-1440x721_with_derived_variables.zarr")
DST_DIR_DEFAULT = os.path.join("data", "samples")
BASE_TIME_DEFAULT = "2020-01-01T00:00"
GT_LEAD_HOURS_DEFAULT = 360.0

LEAD_DIM = "prediction_timedelta"
SPATIAL_DIMS = ("latitude", "longitude", "lat", "lon")
STANDARD_DIMS = ("time", LEAD_DIM, "level") + SPATIAL_DIMS


def parse_args(argv=None):
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--src", default=SRC_DEFAULT,
                   help="원본 zarr 스토어 (gs:// 또는 로컬 경로, "
                        "기본: ERA5 1440x721 6h)")
    p.add_argument("--dst", default=None,
                   help="출력 zarr 경로 (기본: data/samples/wb2_<원본>_<격자>_"
                        "<기준시각>_<리드>h.zarr)")
    p.add_argument("--variables", nargs="+", required=True,
                   help="가져올 변수명 (예: temperature geopotential)")
    p.add_argument("--base-time", default=BASE_TIME_DEFAULT,
                   help="기준시각 (YYYY-MM-DD 또는 ISO datetime, UTC). "
                        "예보는 초기시각, GT는 구간 시작. 기본: 2020-01-01T00:00")
    p.add_argument("--lead-hours", type=float, default=None,
                   help="기준시각부터 몇 시간까지 가져올지 (끝 포함). "
                        "예보 기본: 원본 전체 리드타임, GT 기본: 360")
    p.add_argument("--step-hours", type=float, default=None,
                   help="기준시각에서 이 배수만큼 떨어진 스텝만 남긴다 "
                        "(기본: 원본 간격 그대로)")
    p.add_argument("--levels", nargs="+", type=float, default=None,
                   help="남길 기압면 (hPa, 기본: 전부)")
    p.add_argument("--overwrite", action="store_true",
                   help="출력 경로가 이미 있으면 지우고 다시 쓴다")
    p.add_argument("--resume", action="store_true",
                   help="받다가 멈춘 출력이 있으면 이어서 받는다 "
                        "(다 받은 출력은 건드리지 않는다)")
    p.add_argument("--block-timeout", type=float, default=600.0,
                   help="블록 하나 읽기 제한 시간(초). 넘기면 종료 코드 "
                        "75로 끝나며 --resume으로 이어받는다 (기본: 600)")
    return p.parse_args(argv)


# ---------------------------------------------------------------- 시간 변환

def parse_iso_datetime(s):
    """YYYY-MM-DD 또는 ISO datetime 문자열을 datetime64[ns]로 바꾼다.

    날짜만 있으면 00:00으로 본다. 시간대 표시가 있으면 UTC로 환산한다.
    """
    text = s.strip()
    if re.fullmatch(r"\d{4}-\d{2}-\d{2}", text):
        text += "T00:00:00"
    try:
        dt = datetime.fromisoformat(text.replace("Z", "+00:00"))
    except ValueError:
        raise ValueError(f"날짜 '{s}'를 해석할 수 없다. "
                         f"YYYY-MM-DD 또는 ISO datetime으로 지정하라")
    if dt.tzinfo is not None:
        dt = dt.astimezone(timezone.utc).replace(tzinfo=None)
    return np.datetime64(dt.isoformat(timespec="seconds"), "ns")


_UNIT_HOURS = {"second": 1.0 / 3600.0, "seconds": 1.0 / 3600.0,
               "minute": 1.0 / 60.0, "minutes": 1.0 / 60.0,
               "hour": 1.0, "hours": 1.0,
               "day": 24.0, "days": 24.0}


def times_as_datetime64(values, units=None):
    """time 좌표값(datetime64, cftime, 'X since T' 숫자)을 datetime64[ns]로 바꾼다."""
    arr = np.asarray(values)
    if np.issubdtype(arr.dtype, np.datetime64):
        return arr.astype("datetime64[ns]")
    if np.issubdtype(arr.dtype, np.number):
        m = re.fullmatch(r"\s*(\w+)\s+since\s+(.+?)\s*", units or "")
        if not m or m.group(1).lower() not in _UNIT_HOURS:
            raise ValueError(f"숫자 time 좌표의 units '{units}'를 해석할 수 없다")
        origin = parse_iso_datetime(m.group(2).strip())
        offsets = (arr.astype("float64") * _UNIT_HOURS[m.group(1).lower()]
                   * 3600.0 * 1e9).astype("timedelta64[ns]")
        return (origin + offsets).astype("datetime64[ns]")
    out = []
    for t in arr.flat:
        if all(hasattr(t, a) for a in
               ("year", "month", "day", "hour", "minute", "second")):
            out.append(np.datetime64(
                f"{t.year:04d}-{t.month:02d}-{t.day:02d}"
                f"T{t.hour:02d}:{t.minute:02d}:{t.second:02d}", "ns"))
        else:
            raise ValueError(f"time 좌표값 '{t}'를 날짜로 바꿀 수 없다")
    return np.array(out, dtype="datetime64[ns]").reshape(arr.shape)


def leads_as_hours(values, units=None):
    """prediction_timedelta 좌표값을 시간(float) 배열로 바꾼다."""
    arr = np.asarray(values)
    if np.issubdtype(arr.dtype, np.timedelta64):
        return arr / np.timedelta64(1, "h")
    unit = (units or "hours").strip().split(" ")[0].lower()
    if unit not in _UNIT_HOURS:
        raise ValueError(f"리드타임 units '{units}'를 시간으로 환산할 수 없다")
    return arr.astype("float64") * _UNIT_HOURS[unit]


def on_step(hours, step_hours):
    """기준시각으로부터의 시간이 step_hours의 배수인지."""
    if step_hours is None:
        return True
    q = hours / step_hours
    return abs(q - round(q)) < 1e-6


# ---------------------------------------------------------------- 선택

def select_forecast(ds, base, lead_hours, step_hours):
    """예보: 초기시각 1개와 리드타임 인덱스를 고른다."""
    inits = times_as_datetime64(ds["time"].values, ds["time"].attrs.get("units"))
    hit = np.nonzero(inits == base)[0]
    if hit.size == 0:
        near = inits[np.argmin(np.abs(inits - base))]
        raise ValueError(f"초기시각 {base}가 원본에 없다 "
                         f"(원본 범위 {inits[0]} ~ {inits[-1]}, 가장 가까운 값 {near})")
    leads = leads_as_hours(ds[LEAD_DIM].values, ds[LEAD_DIM].attrs.get("units"))
    lead_idx = [i for i, h in enumerate(leads)
                if h >= 0 and (lead_hours is None or h <= lead_hours + 1e-6)
                and on_step(h, step_hours)]
    if not lead_idx:
        raise ValueError("조건에 맞는 리드타임이 없다")
    sub = ds.isel(time=[int(hit[0])], **{LEAD_DIM: lead_idx})
    return sub, LEAD_DIM, float(leads[lead_idx[-1]])


def select_gt(ds, base, lead_hours, step_hours):
    """GT: [base, base + lead_hours] 안의 time 인덱스를 고른다."""
    if lead_hours is None:
        lead_hours = GT_LEAD_HOURS_DEFAULT
    times = times_as_datetime64(ds["time"].values, ds["time"].attrs.get("units"))
    rel = (times - base) / np.timedelta64(1, "h")
    idx = [i for i, h in enumerate(rel)
           if 0 <= h <= lead_hours + 1e-6 and on_step(h, step_hours)]
    if not idx:
        raise ValueError(f"{base}부터 +{lead_hours:g}h 안에 time 스텝이 없다 "
                         f"(원본 범위 {times[0]} ~ {times[-1]})")
    return ds.isel(time=idx), "time", float(rel[idx[-1]])


def select_levels(sub, levels):
    if levels is None:
        return sub
    if "level" not in sub.dims:
        raise ValueError("--levels를 줬지만 선택한 변수에 level 차원이 없다")
    have = sub["level"].values.astype("float64")
    missing = [lv for lv in levels if not np.any(np.isclose(have, lv))]
    if missing:
        raise ValueError(f"원본에 없는 레벨: {missing} (있는 레벨: {have.tolist()})")
    idx = [int(np.nonzero(np.isclose(have, lv))[0][0]) for lv in levels]
    return sub.isel(level=sorted(idx))


# ---------------------------------------------------------------- 저장

def default_dst(src, base, span_hours):
    """원본 경로에서 '<그룹>_<격자>' 이름을 만들어 출력 경로를 정한다."""
    m = re.search(r"datasets/([^/]+)/([^/]+?)\.zarr", src)
    group = m.group(1) if m else re.sub(r"\.zarr/?$", "",
                                        os.path.basename(src.rstrip("/")))
    grid = re.search(r"(\d+x\d+)", m.group(2) if m else src)
    name = f"wb2_{group}" + (f"_{grid.group(1)}" if grid else "")
    tag = np.datetime_as_string(base, unit="h").replace("-", "")
    return os.path.join(DST_DIR_DEFAULT, f"{name}_{tag}_{span_hours:g}h.zarr")


def source_block(ds, names, dim):
    """원본 청크 크기를 따라 dim 방향으로 몇 스텝씩 읽을지 정한다."""
    block = 1
    for name in names:
        enc = ds[name].encoding
        chunks = enc.get("preferred_chunks", {}).get(dim)
        if chunks is None and "chunks" in enc and dim in ds[name].dims:
            chunks = enc["chunks"][ds[name].dims.index(dim)]
        if chunks:
            block = max(block, int(chunks))
    return block


def blosc_compression():
    """앱(TensorStore zarr v2)이 읽을 수 있는 blosc lz4 압축 인코딩."""
    import numcodecs
    import zarr
    codec = numcodecs.Blosc(cname="lz4", clevel=5, shuffle=numcodecs.Blosc.SHUFFLE)
    if int(zarr.__version__.split(".")[0]) >= 3:
        return {"compressors": (codec,)}
    return {"compressor": codec}


def build_encoding(sub, append_dim):
    """데이터 변수: append 차원과 time/level은 1, 위경도·앙상블 차원은 통째로."""
    comp = blosc_compression()
    enc = {}
    for name, da in sub.data_vars.items():
        chunks = tuple(1 if d in STANDARD_DIMS and d not in SPATIAL_DIMS else s
                       for d, s in da.sizes.items())
        enc[name] = {"chunks": chunks, "dtype": "float32", **comp}
    if LEAD_DIM in sub.coords:
        enc[LEAD_DIM] = {"units": "hours", "dtype": "int64"}
    t_enc = sub["time"].encoding
    if "units" in t_enc:
        enc["time"] = {"units": t_enc["units"], "dtype": "int64",
                       "calendar": t_enc.get("calendar", "proleptic_gregorian")}
    return enc


def strip_source_encoding(sub):
    """원본 청크·압축 설정이 출력 인코딩과 충돌하지 않게 지운다."""
    for name in sub.variables:
        sub[name].encoding = {}
    return sub


def zarr_v2_kwargs():
    import zarr
    if int(zarr.__version__.split(".")[0]) >= 3:
        return {"zarr_format": 2}
    return {}


def nan_stats(arr):
    a = np.asarray(arr, dtype="float64")
    return float(np.nansum(a)), int(np.isnan(a).sum())


PROGRESS_FILE = ".download_progress"
EXIT_TIMEOUT = 75


def read_progress(dst):
    path = os.path.join(dst, PROGRESS_FILE)
    if not os.path.exists(path):
        return None
    with open(path) as f:
        return int(f.read().strip())


def write_progress(dst, done):
    tmp = os.path.join(dst, PROGRESS_FILE + ".tmp")
    with open(tmp, "w") as f:
        f.write(str(done))
    os.replace(tmp, os.path.join(dst, PROGRESS_FILE))


def load_with_timeout(piece, timeout):
    """원격 읽기가 응답 없이 멈추면 프로세스를 끝낸다 (이어받기로 재시도).

    gcsfs 요청이 타임아웃 없이 걸리면 같은 프로세스 안에서는 복구되지 않으므로
    재시도는 프로세스 재시작(--resume)으로 한다.
    """
    result = {}

    def work():
        try:
            result["value"] = piece.load()
        except BaseException as e:  # 메인 스레드로 넘긴다
            result["error"] = e

    t = threading.Thread(target=work, daemon=True)
    t.start()
    t.join(timeout)
    if t.is_alive():
        print(f"블록 읽기가 {timeout:g}초 안에 끝나지 않았다. "
              f"--resume으로 다시 실행하면 이어서 받는다", file=sys.stderr, flush=True)
        os._exit(EXIT_TIMEOUT)
    if "error" in result:
        raise result["error"]
    return result["value"]


def resume_point(dst, sub, append_dim):
    """이어받을 위치를 정한다. 기록된 진행 수보다 긴 꼬리(쓰다 만 블록)는 잘라낸다."""
    import zarr
    done = read_progress(dst)
    if done is None:
        return 0
    group = zarr.open_group(dst, mode="r+")
    for name, arr in group.arrays():
        dims = list(arr.attrs.get("_ARRAY_DIMENSIONS", []))
        if append_dim in dims:
            ax = dims.index(append_dim)
            if arr.shape[ax] != done:
                shape = list(arr.shape)
                shape[ax] = done
                arr.resize(tuple(shape))
    zarr.consolidate_metadata(dst, **zarr_v2_kwargs())
    have = xr.open_zarr(dst)
    want = sub[append_dim].values[:done]
    if (have.sizes.get(append_dim) != done
            or not np.array_equal(have[append_dim].values, want)):
        raise ValueError(f"{dst}의 기존 내용이 요청한 구간과 다르다. "
                         f"--overwrite로 처음부터 받아라")
    return done


def written_stats(dst, names, append_dim, done):
    """이미 쓴 앞부분의 변수별 합계·결측 수 (이어받기 검증용)."""
    stats = {name: [0.0, 0] for name in names}
    if done == 0:
        return stats
    have = xr.open_zarr(dst)
    for name in names:
        for i in range(done):
            s, c = nan_stats(have[name].isel({append_dim: i}).values)
            stats[name][0] += s
            stats[name][1] += c
    return stats


def write_blocks(sub, dst, append_dim, block, done, timeout):
    """append_dim 방향으로 block 스텝씩 읽어 이어 쓴다. 변수별 합계를 돌려준다.

    블록을 다 쓸 때마다 진행 수를 dst 안에 기록해 이어받기에 쓴다.
    """
    n = sub.sizes[append_dim]
    encoding = build_encoding(sub, append_dim)
    stats = written_stats(dst, list(sub.data_vars), append_dim, done)
    kw = zarr_v2_kwargs()
    for start in range(done, n, block):
        stop = min(n, start + block)
        piece = load_with_timeout(sub.isel({append_dim: slice(start, stop)}), timeout)
        for name in piece.data_vars:
            s, c = nan_stats(piece[name].values)
            stats[name][0] += s
            stats[name][1] += c
        piece = strip_source_encoding(piece)
        if start == 0:
            piece.to_zarr(dst, mode="w", consolidated=True, encoding=encoding, **kw)
        else:
            piece.to_zarr(dst, mode="a", append_dim=append_dim,
                          consolidated=True, **kw)
        write_progress(dst, stop)
        print(f"  {append_dim} {stop}/{n}", flush=True)
    return stats


def verify(dst, sub, append_dim, stats):
    """다시 열어 크기와 변수별 합계·결측 수가 같은지 확인한다."""
    check = xr.open_zarr(dst, decode_timedelta=False)
    assert dict(check.sizes) == dict(sub.sizes), \
        f"크기 불일치: {dict(check.sizes)} != {dict(sub.sizes)}"
    if LEAD_DIM in check.coords:
        units = check[LEAD_DIM].attrs.get("units")
        assert units == "hours", f"리드타임 units가 hours가 아니다: {units}"
    for name, (want_sum, want_nan) in stats.items():
        got_sum, got_nan = 0.0, 0
        for start in range(0, check.sizes[append_dim], 1):
            s, c = nan_stats(check[name].isel({append_dim: start}).values)
            got_sum += s
            got_nan += c
        assert got_nan == want_nan, f"{name} 결측 수 불일치: {got_nan} != {want_nan}"
        assert np.isclose(got_sum, want_sum, rtol=1e-9, atol=1e-6), \
            f"{name} 합계 불일치: {got_sum} != {want_sum}"
    return dict(check.sizes)


def main(argv=None):
    args = parse_args(argv)
    base = parse_iso_datetime(args.base_time)

    storage_options = {"token": "anon"} if args.src.startswith("gs://") else None
    ds = xr.open_zarr(args.src, storage_options=storage_options,
                      decode_timedelta=True)

    missing = [v for v in args.variables if v not in ds.data_vars]
    if missing:
        raise KeyError(f"스토어에 없는 변수: {missing}")
    ds = ds[args.variables]

    is_forecast = LEAD_DIM in ds.dims
    if is_forecast:
        sub, append_dim, span = select_forecast(ds, base, args.lead_hours,
                                                args.step_hours)
    else:
        sub, append_dim, span = select_gt(ds, base, args.lead_hours,
                                          args.step_hours)
    sub = select_levels(sub, args.levels)

    dst = args.dst or default_dst(args.src, base, span)
    block = source_block(ds, args.variables, append_dim)

    print(f"src: {args.src}")
    print(f"kind: {'forecast' if is_forecast else 'ground truth'}, "
          f"base {base}, +{span:g}h")
    print(f"sizes: {dict(sub.sizes)}")
    print(f"variables: {args.variables} (비압축 약 {sub.nbytes / 1e6:.1f} MB)")
    print(f"dst: {dst} ({append_dim} {block}스텝씩 쓰기)")

    done = 0
    if os.path.exists(dst):
        if args.resume and read_progress(dst) is not None:
            done = resume_point(dst, sub, append_dim)
            print(f"resume: {append_dim} {done}/{sub.sizes[append_dim]}부터 이어받기")
        elif args.resume and not args.overwrite:
            raise FileExistsError(f"{dst}가 이미 다 받아져 있다 "
                                  f"(다시 받으려면 --overwrite)")
        elif not args.overwrite:
            raise FileExistsError(f"{dst}가 이미 있다. --overwrite로 덮어쓰거나 "
                                  f"--resume으로 이어받을 수 있다")
        else:
            shutil.rmtree(dst)
    os.makedirs(os.path.dirname(os.path.abspath(dst)), exist_ok=True)

    stats = write_blocks(sub, dst, append_dim, block, done, args.block_timeout)
    sizes = verify(dst, sub, append_dim, stats)
    os.remove(os.path.join(dst, PROGRESS_FILE))
    print(f"done: {dst} sizes={sizes}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
