#!/bin/sh
# 의존성 소스 받기 → 네이티브(CMake) 빌드 → .venv → WB2 샘플 받기 → netCDF 변환을 한 번에 한다.
# Linux/macOS 전용. 루트에서 실행: ./setup_all.sh
#
# 이미 받은/만든 것은 건너뛴다(의존성은 고정 커밋으로 checkout만, 샘플·.nc는 있으면 skip).
# 환경 변수:
#   TARGET  template_debug(기본) | template_release
#   JOBS    빌드 병렬 수 (기본: CPU 코어 수 자동 감지)
set -eu
ROOT="$(cd "$(dirname "$0")" && pwd)"
cd "$ROOT"

case "$(uname -s)" in
  Linux) OS=linux ;;
  Darwin) OS=macos ;;
  *) echo "Linux/macOS만 지원한다: $(uname -s)" >&2; exit 1 ;;
esac

for tool in git cmake ninja; do
  command -v "$tool" >/dev/null 2>&1 || { echo "$tool이 없다. FROM_SOURCE.md의 플랫폼별 준비를 먼저 하라." >&2; exit 1; }
done

# CPU 코어 수
if [ -z "${JOBS:-}" ]; then
  if [ "$OS" = macos ]; then
    JOBS=$(sysctl -n hw.ncpu)
  else
    JOBS=$(nproc 2>/dev/null || getconf _NPROCESSORS_ONLN)
  fi
fi
TARGET=${TARGET:-template_debug}
case "$TARGET" in
  template_debug|template_release) ;;
  *) echo "TARGET은 template_debug 또는 template_release" >&2; exit 2 ;;
esac

# Python 3.10 이상 (macOS 기본 /usr/bin/python3 3.9는 TensorStore 구성 실패)
PYTHON=
if [ "$OS" = macos ] && command -v brew >/dev/null 2>&1 && [ -x "$(brew --prefix)/bin/python3" ]; then
  PYTHON="$(brew --prefix)/bin/python3"
else
  PYTHON="$(command -v python3 || true)"
fi
if [ -z "$PYTHON" ] || ! "$PYTHON" -c 'import sys; sys.exit(sys.version_info < (3, 10))'; then
  echo "Python 3.10 이상이 필요하다 (찾은 것: ${PYTHON:-없음})" >&2
  exit 1
fi

echo "== $OS, CPU $JOBS 개, $TARGET, $PYTHON"

# ---------------------------------------------------------------- 의존성 소스
# fetch <경로> <저장소> <커밋>: 없으면 clone, 있으면 해당 커밋을 checkout한다.
fetch() {
  dir=$1; repo=$2; commit=$3
  if [ ! -d "$dir/.git" ]; then
    echo "== clone $repo -> $dir"
    git clone "$repo" "$dir"
  fi
  if ! git -C "$dir" cat-file -e "$commit^{commit}" 2>/dev/null; then
    git -C "$dir" fetch --tags origin
  fi
  if [ "$(git -C "$dir" rev-parse HEAD)" != "$commit" ]; then
    echo "== checkout $dir $commit"
    git -C "$dir" checkout "$commit"
  fi
}

fetch native/thirdparty/godot-cpp https://github.com/godotengine/godot-cpp.git \
  ed79ed472127e86f619d0ecc1274a943278d5257
fetch native/thirdparty/tensorstore-src https://github.com/google/tensorstore.git \
  5f3b76b9ec4e8c20ab2eae723d1a8bb5dbe87b8c
fetch native/thirdparty/hdf5-src https://github.com/HDFGroup/hdf5.git \
  7bf340440909d468dbb3cf41f0ea0d87f5050cea
fetch native/thirdparty/netcdf-c-src https://github.com/Unidata/netcdf-c.git \
  3a6b1debf1557f07b606ce3653e44f0d711203be

# ---------------------------------------------------------------- 네이티브 빌드
BUILD="native/build/cmake-${TARGET#template_}"
echo "== CMake $BUILD (--parallel $JOBS)"
cmake -S native -B "$BUILD" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release -DGODOTCPP_TARGET="$TARGET" \
  -DPython3_EXECUTABLE="$PYTHON"
cmake --build "$BUILD" --target weather_vis_zarr --parallel "$JOBS"

# ---------------------------------------------------------------- 데이터
echo "== .venv"
./setup_venv.sh
echo "== WB2 샘플"
data/scripts/download_samples.sh
echo "== netCDF 변환"
.venv/bin/python data/scripts/zarr_to_netcdf.py data/samples/*.zarr

echo "== 완료. 다음: dotnet build, \"\$GODOT\" --headless --editor --path . --import"
