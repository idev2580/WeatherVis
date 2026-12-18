# WeatherVisGodot

A desktop app for visualizing [WeatherBench2](https://weatherbench2.readthedocs.io/) gridded weather data
(Zarr v2 and netCDF): ground truth (ERA5) and ensemble forecasts side by side, with derived metrics
(mean, variance, squared error, CRPS), split views and five map projections.

Built with Godot 4.7 .NET and a native TensorStore / netCDF reader.

## 1. Download the app

Download the archive for your OS from the **[latest release](https://github.com/idev2580/WeatherVis/releases/latest)**
and unzip it. No installation or extra runtime is required.

| OS | Release file | Run |
|---|---|---|
| Windows (x86_64) | `WeatherVisGodot-windows.zip` | `WeatherVisGodot.exe` |
| macOS (Apple Silicon) | `WeatherVisGodot-macOS.zip` | `WeatherVisGodot.app` |
| Linux (x86_64) | `WeatherVisGodot-linux-x86_64.zip` | `./WeatherVisGodot` |

A GPU with Vulkan (Windows/Linux) or Metal (macOS) support is required.

**First launch**

- **Windows**: if SmartScreen shows "Windows protected your PC", click **More info → Run anyway**.
- **macOS**: the app is not notarized. Remove the quarantine flag once, then open it:
  ```sh
  xattr -dr com.apple.quarantine /path/to/WeatherVisGodot.app
  open /path/to/WeatherVisGodot.app
  ```
- **Linux**: keep all extracted files in the same folder, then run `./WeatherVisGodot`.

## 2. Download the data

Download these three netCDF files and put them in any folder (about 16.5 GB in total):

| File | Content | Download |
|---|---|---|
| `wb2_era5_240x121_2020010100_324h_allvars.nc` | ERA5 ground truth, 1.5°, 2020-01-01 00Z +0–324h, 6h step (~300 MB) | [GT](https://drive.google.com/file/d/1nZ9GTJhk4f8YWlRYSh0uOi0UhEMZNO-2/view?usp=drive_link) |
| `model_a.nc` | Model A ensemble forecast, 25 members, init 2020-01-01 00Z, +6–324h (~7.7 GB) | [Model A](https://drive.google.com/file/d/1dnQL65GXqQsHjD65UP9Peu_C2uSW5Ajv/view?usp=drive_link) |
| `model_b.nc` | Model B ensemble forecast, 25 members, init 2020-01-01 00Z, +6–324h (~7.8 GB) | [Model B](https://drive.google.com/file/d/1fyJeKJGmyyVTUUmOj2iKAQf78w5i6fUk/view?usp=drive_link) |

All three share the same 240×121 grid, so the forecasts can be compared against the ground truth directly.

## 3. Quick start

1. **Import** — In the sidebar, click **Import Dataset...**, then **Browse...** and pick a file, then **Import**.
   Repeat for all three files.
   - `wb2_era5_..._allvars.nc` is imported as ground truth.
   - `model_a.nc` / `model_b.nc` are detected as forecasts automatically
     (time convention: *Init-time*, ensemble dim: `realization`). Keep the defaults.
2. **Load** — The Load card is prefilled with the full time range. Click **Load**.
3. **Split** — Choose a grid (e.g. `1 × 3`) in the Split card.
4. **Select data per cell** — For each cell choose **Dataset**, **Variable**, **Level** and **Derived**
   (`raw`, `mean`, `variance`, `squared_error`, `crps`). For example:
   `GT` / `temperature` / `850` / `raw`, `model_a` / `temperature` / `850` / `crps`, `model_b` / `temperature` / `850` / `crps`.
5. **Explore** — Play or step through time with the time bar at the top, switch the projection,
   and hover over the map to read values.

Controls: drag to rotate (sphere) or pan (flat maps), mouse wheel or pinch to zoom, double-click to reset.
All cells move together. Click **Help** in the app for more details.

## Building from source

See [FROM_SOURCE.md](FROM_SOURCE.md) for building the native library and running from the Godot editor
on Windows, macOS and Linux, plus tests and scripts for downloading other WeatherBench2 data.

Specification: [docs/SPEC.md](docs/SPEC.md), [docs/ADDITIONAL_SPEC.md](docs/ADDITIONAL_SPEC.md).
