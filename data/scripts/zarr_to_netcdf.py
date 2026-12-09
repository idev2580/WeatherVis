#!/usr/bin/env python3
"""zarr v2 샘플을 netCDF4 파일로 그대로 옮긴다 (A-29).

xarray를 거치지 않고 배열 단위로 옮긴다.
  - mini 픽스처는 zarr fill_value가 0이라 xarray가 0을 NaN으로 가린다.
  - mini_gt / wb2_era5_64x32 처럼 같은 차원 이름의 길이가 배열마다 다른
    스토어는 xarray Dataset으로 열리지 않는다.

규칙
  - 차원 이름은 각 배열의 `_ARRAY_DIMENSIONS`를 그대로 쓴다.
  - 같은 이름의 차원 길이가 배열마다 다르면 그 차원을 unlimited로 만든다.
    짧은 배열은 자기 길이만큼만 쓰이고, 그 뒤는 _FillValue(NaN)로 읽힌다.
  - 부동소수 배열은 _FillValue=NaN, 정수 배열은 fill 없음.
  - 속성(.zattrs)은 `_ARRAY_DIMENSIONS`만 빼고 전부 복사한다.
  - 청크는 zarr 청크 모양을 그대로 쓰고 zlib(+shuffle)로 압축한다.
  - 큰 배열은 zarr 청크 단위로 읽고 써서 메모리를 아낀다.

사용 (루트에서):
  .venv/bin/python data/scripts/zarr_to_netcdf.py data/samples/*.zarr
  .venv/bin/python data/scripts/zarr_to_netcdf.py --overwrite --complevel 4 a.zarr -o out/
"""
from __future__ import annotations

import argparse
import itertools
import json
import math
import os
import sys
import time

import netCDF4
import numpy as np


def read_json(path: str) -> dict:
    if not os.path.exists(path):
        return {}
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def list_arrays(group: str) -> list[tuple[str, dict, dict]]:
    """(이름, .zarray, .zattrs) 목록. 좌표(1-D, 차원명=이름)를 먼저 둔다."""
    out = []
    for name in sorted(os.listdir(group)):
        p = os.path.join(group, name)
        if os.path.isfile(os.path.join(p, ".zarray")):
            out.append((name, read_json(os.path.join(p, ".zarray")),
                        read_json(os.path.join(p, ".zattrs"))))
    if not out:
        raise SystemExit(f"zarr v2 배열이 없다: {group}")
    is_coord = lambda a: a[2].get("_ARRAY_DIMENSIONS") == [a[0]]
    return sorted(out, key=lambda a: (not is_coord(a), a[0]))


def dims_of(name: str, zarray: dict, zattrs: dict) -> list[str]:
    dims = zattrs.get("_ARRAY_DIMENSIONS")
    if not dims or len(dims) != len(zarray["shape"]):
        dims = [f"{name}_dim_{i}" for i in range(len(zarray["shape"]))]
    return list(dims)


def attr_value(v):
    """netCDF 속성으로 쓸 수 있는 값. 못 쓰면 JSON 문자열."""
    if isinstance(v, (str, int, float, np.integer, np.floating)) and not isinstance(v, bool):
        return v
    if isinstance(v, list) and v and all(isinstance(x, (int, float)) and not isinstance(x, bool) for x in v):
        return np.asarray(v)
    return json.dumps(v)


def convert(src: str, dst: str, complevel: int) -> None:
    import zarr  # 지연 import: --help가 가볍게

    arrays = list_arrays(src)
    sizes: dict[str, set[int]] = {}
    for name, za, at in arrays:
        for d, n in zip(dims_of(name, za, at), za["shape"]):
            sizes.setdefault(d, set()).add(int(n))

    tmp = dst + ".part"
    if os.path.exists(tmp):
        os.remove(tmp)
    root_attrs = read_json(os.path.join(src, ".zattrs"))
    with netCDF4.Dataset(tmp, "w", format="NETCDF4") as nc:
        for k, v in root_attrs.items():
            nc.setncattr(k, attr_value(v))
        for d, ns in sizes.items():
            nc.createDimension(d, None if len(ns) > 1 else next(iter(ns)))

        for name, za, at in arrays:
            dims = dims_of(name, za, at)
            shape = [int(n) for n in za["shape"]]
            dtype = np.dtype(za["dtype"])
            if dtype.kind not in "fiu":
                print(f"  건너뜀(수치형 아님): {name} {dtype}", file=sys.stderr)
                continue
            dtype = dtype.newbyteorder("=")
            chunks = [max(1, min(int(c), n)) for c, n in zip(za["chunks"], shape)] if shape else None
            fill = np.array(np.nan, dtype) if dtype.kind == "f" else False
            var = nc.createVariable(
                name, dtype, dims, zlib=complevel > 0, complevel=max(complevel, 1),
                shuffle=complevel > 0, chunksizes=chunks if shape else None, fill_value=fill)
            for k, v in at.items():
                if k in ("_ARRAY_DIMENSIONS", "_FillValue"):
                    continue
                var.setncattr(k, attr_value(v))

            z = zarr.open_array(os.path.join(src, name), mode="r")
            if not shape:
                var.assignValue(z[...])
                continue
            # zarr 청크 격자를 따라 블록 단위로 복사
            grid = [range(0, n, c) for n, c in zip(shape, chunks)]
            total = math.prod(len(g) for g in grid)
            t0 = time.time()
            for i, origin in enumerate(itertools.product(*grid)):
                sl = tuple(slice(o, min(o + c, n)) for o, c, n in zip(origin, chunks, shape))
                var[sl] = np.asarray(z[sl], dtype=dtype)
                if total > 200 and (i + 1) % max(1, total // 20) == 0:
                    print(f"    {name}: {i + 1}/{total} 청크 ({time.time() - t0:.0f}s)", flush=True)
    os.replace(tmp, dst)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("stores", nargs="+", help="입력 zarr v2 디렉터리")
    ap.add_argument("-o", "--out-dir", help="출력 디렉터리 (기본: 입력과 같은 곳)")
    ap.add_argument("--complevel", type=int, default=4, help="zlib 레벨 0~9 (0=무압축, 기본 4)")
    ap.add_argument("--overwrite", action="store_true", help="이미 있는 .nc도 다시 만든다")
    args = ap.parse_args()

    for src in args.stores:
        src = src.rstrip("/")
        base = os.path.basename(src)
        stem = base[:-5] if base.endswith(".zarr") else base
        out_dir = args.out_dir or os.path.dirname(src) or "."
        os.makedirs(out_dir, exist_ok=True)
        dst = os.path.join(out_dir, stem + ".nc")
        if os.path.exists(dst) and not args.overwrite:
            print(f"건너뜀(이미 있음): {dst}")
            continue
        t0 = time.time()
        print(f"변환: {src} -> {dst}", flush=True)
        convert(src, dst, args.complevel)
        print(f"  완료 {os.path.getsize(dst) / 2**20:.1f} MiB, {time.time() - t0:.0f}s", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
