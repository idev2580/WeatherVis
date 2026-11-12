#!/bin/sh
# 프로젝트 로컬 .venv를 만들고 data/scripts 실행용 패키지를 설치한다.
# 루트에서 실행: ./setup_venv.sh
set -eu
ROOT="$(cd "$(dirname "$0")" && pwd)"
cd "$ROOT"

if [ ! -x .venv/bin/python ]; then
  python3 -m venv .venv
fi
.venv/bin/pip install --upgrade pip
.venv/bin/pip install -r data/scripts/requirements-data.txt

echo "venv ready: $ROOT/.venv (source .venv/bin/activate)"
