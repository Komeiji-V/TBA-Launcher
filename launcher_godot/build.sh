#!/usr/bin/env bash
# 导出 Godot 启动器 POC（Windows，单文件 exe，pck 内嵌）。
set -euo pipefail

D=$(cd "$(dirname "$0")" && pwd)
ROOT=$(dirname "$(dirname "$D")")
PH="$ROOT/.publish-home"
GODOT=${GODOT:-godot}

mkdir -p "$PH/tmp" "$D/build"
export TMPDIR="$PH/tmp"
export GODOT_DATA_HOME="$PH/data"
export GODOT_CONFIG_HOME="$PH/config"
export XDG_DATA_HOME="$PH/data"
export XDG_CONFIG_HOME="$PH/config"
export XDG_CACHE_HOME="$PH/cache"

"$GODOT" --headless --path "$D" --export-release "Windows" \
	"$D/build/TBA_Launcher_godot.exe"

ls -lh "$D/build/TBA_Launcher_godot.exe"
