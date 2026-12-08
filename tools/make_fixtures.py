#!/usr/bin/env python3
"""Generate tiny synthetic WeatherBench2-style zarr fixtures (zarr format v2).

Datasets (all under data/samples/):
  mini_gt.zarr        Ground truth: dims (time, latitude, longitude[, level])
  mini_forecast.zarr  Deterministic forecast: dims (time, prediction_timedelta, level, latitude, longitude)
  mini_ensemble.zarr  Ensemble forecast: mini_forecast + `number` dim (3 members)

Time convention used here: valid-time (the `time` coordinate is the valid time;
init time = time - prediction_timedelta). Both conventions are supported by the
app; the fixture just documents one of them.

Analytic fields (float32, exact and reproducible):
  base(t, lat, lon) = 280 + 20*cos(lat_rad)*sin(lon_rad + t*0.05) + 2*sin(t*0.2)
  GT 2m_temperature = base
  GT temperature(level p) = base - 0.0065 * (1013 - p) * 10   (lapse-rate-ish shift)
  forecast(lead h)  = GT(valid) + 0.1 * lead_hours            (growing bias => nonzero SquaredError)
  ensemble member m  = forecast + (m - 1) * 0.4               (spread => nonzero variance/CRPS)
"""
import os
import sys

import numpy as np
import zarr

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "data", "samples")

NT, NLAT, NLON = 6, 9, 16
LEVELS = np.array([850, 1000], dtype=np.int32)
LEADS = np.array([0, 6, 12], dtype=np.int64)          # hours
LAT = np.linspace(90.0, -90.0, NLAT).astype(np.float64)
LON = np.linspace(0.0, 360.0, NLON, endpoint=False).astype(np.float64)
TIME = (np.arange(NT, dtype=np.int64) * 6).astype(np.int64)  # hours since 2020-01-01
NMEM = 3


def base_field(t_idx):
    t = TIME[t_idx]
    lat_r = np.deg2rad(LAT)[:, None]
    lon_r = np.deg2rad(LON)[None, :]
    return (280.0 + 20.0 * np.cos(lat_r) * np.sin(lon_r + t * 0.05)
            + 2.0 * np.sin(t * 0.2)).astype(np.float32)


def write_coords(g):
    g.create_dataset("time", data=TIME, chunks=(NT,))
    g["time"].attrs["_ARRAY_DIMENSIONS"] = ["time"]
    g.create_dataset("latitude", data=LAT, chunks=(NLAT,))
    g["latitude"].attrs["_ARRAY_DIMENSIONS"] = ["latitude"]
    g.create_dataset("longitude", data=LON, chunks=(NLON,))
    g["longitude"].attrs["_ARRAY_DIMENSIONS"] = ["longitude"]


def put_var(g, name, data, dims, chunks=True):
    a = g.create_dataset(name, data=data, chunks=chunks, dtype=np.float32)
    a.attrs["_ARRAY_DIMENSIONS"] = list(dims)


def make_gt(path):
    g = zarr.open_group(path, mode="w")
    write_coords(g)
    t2m = np.stack([base_field(t) for t in range(NT)]).astype(np.float32)
    put_var(g, "2m_temperature", t2m, ("time", "latitude", "longitude"))
    lapse = np.array([0.0065 * (1013 - p) * 10 for p in LEVELS], dtype=np.float32)
    temp = t2m[:, None, :, :] - lapse[None, :, None, None]
    g.create_dataset("level", data=LEVELS, chunks=(len(LEVELS),))
    g["level"].attrs["_ARRAY_DIMENSIONS"] = ["level"]
    put_var(g, "temperature", temp.astype(np.float32),
            ("time", "level", "latitude", "longitude"))


def make_forecast(path, ensemble):
    g = zarr.open_group(path, mode="w")
    write_coords(g)
    # Lets the app's ConventionDetector recognize the valid-time convention.
    g["time"].attrs["long_name"] = "valid time"
    g.create_dataset("level", data=LEVELS, chunks=(len(LEVELS),))
    g["level"].attrs["_ARRAY_DIMENSIONS"] = ["level"]
    g.create_dataset("prediction_timedelta", data=LEADS, chunks=(len(LEADS),))
    g["prediction_timedelta"].attrs["_ARRAY_DIMENSIONS"] = ["prediction_timedelta"]
    lapse = np.array([0.0065 * (1013 - p) * 10 for p in LEVELS], dtype=np.float32)
    out = np.empty((NT, len(LEADS), len(LEVELS), NLAT, NLON), dtype=np.float32)
    for t in range(NT):
        for li, lead in enumerate(LEADS):
            out[t, li] = (base_field(t)[None, :, :]
                           + np.float32(0.1 * float(lead))
                           - lapse[:, None, None])
    if ensemble:
        members = np.arange(NMEM, dtype=np.int64)
        g.create_dataset("number", data=members, chunks=(NMEM,))
        g["number"].attrs["_ARRAY_DIMENSIONS"] = ["number"]
        spread = (members.astype(np.float32) - 1.0) * 0.4
        out = out[:, None, ...] + spread[None, :, None, None, None, None]
        put_var(g, "temperature", out.astype(np.float32),
                ("time", "number", "prediction_timedelta", "level", "latitude", "longitude"))
    else:
        put_var(g, "temperature", out,
                ("time", "prediction_timedelta", "level", "latitude", "longitude"))


def main():
    os.makedirs(ROOT, exist_ok=True)
    make_gt(os.path.join(ROOT, "mini_gt.zarr"))
    make_forecast(os.path.join(ROOT, "mini_forecast.zarr"), ensemble=False)
    make_forecast(os.path.join(ROOT, "mini_ensemble.zarr"), ensemble=True)
    print("wrote fixtures to", ROOT)
    for name in ("mini_gt.zarr", "mini_forecast.zarr", "mini_ensemble.zarr"):
        g = zarr.open_group(os.path.join(ROOT, name), mode="r")
        print(name, {k: dict(v.attrs).get("_ARRAY_DIMENSIONS", "?") for k, v in g.items()})


if __name__ == "__main__":
    sys.exit(main())
