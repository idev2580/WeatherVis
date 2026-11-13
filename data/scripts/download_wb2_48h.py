#!/usr/bin/env python3
"""WeatherBench2 1440x721 ERA5 중 지정 날짜 범위만 잘라 로컬 zarr(v2)로 저장한다.

기본은 1979년 1월 1일~4일(4일분, 6시간 간격이면 16스텝)의 2m_temperature다.
날짜 범위는 파일의 time 좌표값에서 직접 고르므로, 소스 주기나 시작점이
바뀌어도 지정한 날짜가 맞는다. 출력은 앱이 읽는 zarr v2 형식으로 쓴다
(SPEC의 WB2 형식).

필요 패키지: data/scripts/requirements-data.txt (xarray, zarr, gcsfs 등)
venv 준비: ./setup_venv.sh

예:
  .venv/bin/python data/scripts/download_wb2_48h.py
  .venv/bin/python data/scripts/download_wb2_48h.py \\
      --date-start 1979-01-01 --date-end 1979-01-02
  .venv/bin/python data/scripts/download_wb2_48h.py --start 0 --hours 48 \\
      --variables 2m_temperature temperature --dst /tmp/wb2_48h.zarr
"""

import argparse
import os
import re
import sys
from datetime import datetime, timezone

import numpy as np
import xarray as xr

SRC_DEFAULT = ("gs://weatherbench2/datasets/era5/"
               "1959-2023_01_10-wb13-6h-1440x721_with_derived_variables.zarr")
DST_DIR_DEFAULT = os.path.join("data", "samples")
VARS_DEFAULT = ["2m_temperature"]
DATE_START_DEFAULT = "1979-01-01"
DATE_END_DEFAULT = "1979-01-05"


def parse_args(argv=None):
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--src", default=SRC_DEFAULT,
                   help="원본 zarr 스토어 (gs:// 또는 로컬 경로)")
    p.add_argument("--dst", default=None,
                   help="출력 zarr 경로 (기본: data/samples/wb2_era5_1440x721_<범위>.zarr)")
    p.add_argument("--date-start", default=DATE_START_DEFAULT,
                   help="시작 날짜(포함, YYYY-MM-DD 또는 ISO datetime, "
                        "기본: 1979-01-01). 날짜만 쓰면 00:00.")
    p.add_argument("--date-end", default=DATE_END_DEFAULT,
                   help="종료 날짜(미포함, YYYY-MM-DD 또는 ISO datetime, "
                        "기본: 1979-01-05). 즉 기본은 1월 1~4일 4일분이다.")
    p.add_argument("--hours", type=float, default=None,
                   help="인덱스 모드: 시작 스텝부터 가져올 시간 길이. "
                        "--start/--hours 중 하나라도 지정하면 날짜 대신 인덱스로 고른다 "
                        "(이때 hours 기본값: 48)")
    p.add_argument("--start", type=int, default=None,
                   help="인덱스 모드: 시작 time 인덱스 "
                        "(--start/--hours 지정 시 날짜 지정은 무시, start 기본값: 0)")
    p.add_argument("--variables", nargs="+", default=VARS_DEFAULT,
                   help="가져올 변수명 (기본: 2m_temperature)")
    p.add_argument("--step-hours", type=float, default=None,
                   help="time 1스텝의 시간 길이 (기본: time 좌표에서 자동 계산)")
    p.add_argument("--overwrite", action="store_true",
                   help="출력 경로가 이미 있으면 덮어쓴다")
    return p.parse_args(argv)


def delta_hours(delta, units=None):
    """단일 time 차분을 시간 단위(float)로 환산한다."""
    if isinstance(delta, np.timedelta64):
        if np.isnat(delta):
            return float("nan")
        return float(delta / np.timedelta64(1, "h"))
    if hasattr(delta, "total_seconds"):
        # datetime.timedelta (cftime 좌표의 차분)
        return float(delta.total_seconds() / 3600.0)
    # 숫자 time 좌표 (예: "hours since 2020-01-01"): units로 시간 환산
    unit = (units or "hours").strip().split(" ")[0].lower()
    factor = {"second": 1.0 / 3600.0, "seconds": 1.0 / 3600.0,
              "minute": 1.0 / 60.0, "minutes": 1.0 / 60.0,
              "hour": 1.0, "hours": 1.0,
              "day": 24.0, "days": 24.0}
    if unit not in factor:
        raise ValueError(f"time units '{units}'를 시간으로 환산할 수 없다. "
                         f"--step-hours로 스텝 길이를 직접 지정하라")
    return float(delta) * factor[unit]


def step_hours(times, units=None):
    """time 좌표의 간격을 시간 단위(float)로 반환한다.

    결측(NaN/NaT) 차분은 건너뛰고 첫 유효 간격을 쓴다.
    """
    for a, b in zip(times[:-1], times[1:]):
        dt = delta_hours(b - a, units)
        if dt == dt and dt > 0:
            return dt
    return 0.0


def resolve_time_index(n_time, start, hours, dt_hours):
    """[start, start+hours)에 들어가는 time 인덱스 목록을 반환한다."""
    if start < 0 or start >= n_time:
        raise ValueError(f"--start {start}가 time 범위(0..{n_time - 1})를 벗어난다")
    if hours <= 0:
        raise ValueError(f"--hours {hours}는 0보다 커야 한다")
    if dt_hours <= 0:
        raise ValueError("time 간격을 구할 수 없어 스텝 수를 계산할 수 없다")
    n_steps = max(1, int(round(hours / dt_hours)))
    end = min(n_time, start + n_steps)
    if end <= start:
        raise ValueError("선택된 time 스텝이 없다")
    return list(range(start, end))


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


def times_as_datetime64(times, units=None):
    """time 좌표값들을 datetime64[ns] 배열로 바꾼다.

    datetime64 좌표는 그대로 쓰고, 숫자 좌표는 units("<단위> since <기준시각>")로
    환산하며, cftime 같은 객체 좌표는 연월일시분초로 읽어 변환한다.
    """
    arr = np.asarray(times)
    if arr.dtype.kind == "M":
        return arr.astype("datetime64[ns]")
    if arr.dtype.kind in "iuf":
        m = re.match(r"\s*(\w+)\s+since\s+(.+)", units or "", re.IGNORECASE)
        if not m:
            raise ValueError(f"숫자 time 좌표인데 units '{units}'에서 기준시각을 "
                             f"읽을 수 없다")
        unit = m.group(1).lower()
        factor = {"second": 1.0 / 3600.0, "seconds": 1.0 / 3600.0,
                  "minute": 1.0 / 60.0, "minutes": 1.0 / 60.0,
                  "hour": 1.0, "hours": 1.0,
                  "day": 24.0, "days": 24.0}
        if unit not in factor:
            raise ValueError(f"time units '{units}'를 시간으로 환산할 수 없다")
        origin = parse_iso_datetime(m.group(2).strip())
        offsets = (arr.astype("float64") * factor[unit] * 3600.0 * 1e9
                   ).astype("timedelta64[ns]")
        return (origin + offsets).astype("datetime64[ns]")
    out = []
    for t in arr.flat:
        if isinstance(t, np.datetime64):
            out.append(t.astype("datetime64[ns]"))
        elif all(hasattr(t, a) for a in
                 ("year", "month", "day", "hour", "minute", "second")):
            out.append(np.datetime64(
                f"{t.year:04d}-{t.month:02d}-{t.day:02d}"
                f"T{t.hour:02d}:{t.minute:02d}:{t.second:02d}", "ns"))
        else:
            raise ValueError(f"time 좌표값 '{t}'를 날짜로 바꿀 수 없다")
    return np.array(out, dtype="datetime64[ns]").reshape(arr.shape)


def resolve_date_index(dt64, start_s, end_s):
    """[date-start, date-end)에 들어가는 time 인덱스 목록을 반환한다."""
    start = parse_iso_datetime(start_s)
    end = parse_iso_datetime(end_s)
    if not end > start:
        raise ValueError(f"종료({end_s})는 시작({start_s})보다 뒤여야 한다")
    idx = [i for i, t in enumerate(dt64) if start <= t < end]
    if not idx:
        raise ValueError(f"{start_s}~{end_s}에 해당하는 time 스텝이 없다")
    return idx


def date_tag(dt64, idx):
    """선택 구간의 첫/마지막 날짜로 파일명 태그(YYYYMMDD-YYYYMMDD)를 만든다."""
    first = np.datetime_as_string(dt64[idx[0]], unit="D").replace("-", "")
    last = np.datetime_as_string(dt64[idx[-1]], unit="D").replace("-", "")
    return f"{first}-{last}"


def chunk_encoding(sub):
    """time/level 계열 차원은 1씩, 위경도는 통째로 묶는 청크 지정."""
    keep_full = ("latitude", "longitude", "lat", "lon")
    enc = {}
    for name, da in sub.data_vars.items():
        enc[name] = {"chunks": tuple(
            s if d in keep_full else 1 for d, s in da.sizes.items())}
    return enc


def write_zarr_v2(sub, dst, encoding):
    """설치된 xarray/zarr 조합에 맞게 zarr v2로 저장한다."""
    try:
        sub.to_zarr(dst, mode="w", consolidated=True,
                    zarr_format=2, encoding=encoding)
    except TypeError:
        # 구 xarray (zarr_version 인자 시절)
        sub.to_zarr(dst, mode="w", consolidated=True,
                    zarr_version=2, encoding=encoding)


def main(argv=None):
    args = parse_args(argv)
    index_mode = args.start is not None or args.hours is not None

    storage_options = {"token": "anon"} if args.src.startswith("gs://") else None
    ds = xr.open_zarr(args.src, storage_options=storage_options)

    missing = [v for v in args.variables if v not in ds.variables]
    if missing:
        raise KeyError(f"스토어에 없는 변수: {missing}")

    times = ds["time"].values
    dt = args.step_hours
    if dt is None:
        dt = step_hours(times, ds["time"].attrs.get("units"))
    print(f"time step: {dt}h")
    if index_mode:
        start = args.start if args.start is not None else 0
        hours = args.hours if args.hours is not None else 48
        idx = resolve_time_index(ds.sizes["time"], start, hours, dt)
        tag = f"{int(hours)}h"
    else:
        dt64 = times_as_datetime64(times, ds["time"].attrs.get("units"))
        idx = resolve_date_index(dt64, args.date_start, args.date_end)
        tag = date_tag(dt64, idx)
    dst = args.dst or os.path.join(
        DST_DIR_DEFAULT, f"wb2_era5_1440x721_{tag}.zarr")
    sub = ds[args.variables].isel(time=idx)

    print(f"src: {args.src}")
    print(f"time: index {idx[0]}..{idx[-1]} "
          f"({times[idx[0]]} ~ {times[idx[-1]]}, {len(idx)}스텝)")
    print(f"variables: {args.variables} (약 {sub.nbytes / 1e6:.1f} MB)")
    print(f"dst: {dst}")

    if os.path.exists(dst) and not args.overwrite:
        raise FileExistsError(f"{dst}가 이미 있다. --overwrite로 덮어쓸 수 있다")

    sub.load()
    os.makedirs(os.path.dirname(os.path.abspath(dst)), exist_ok=True)
    write_zarr_v2(sub, dst, chunk_encoding(sub))

    check = xr.open_zarr(dst)
    assert dict(check.sizes) == dict(sub.sizes), \
        f"저장 검증 실패: {dict(check.sizes)} != {dict(sub.sizes)}"
    print(f"done: {dst} sizes={dict(check.sizes)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
