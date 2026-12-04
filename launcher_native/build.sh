#!/usr/bin/env bash
# 编译 C# net48 轻量启动器；产物只依赖 Windows 自带的 .NET Framework 4.8。
set -euo pipefail
D=$(cd "$(dirname "$0")" && pwd)
if [ -z "${DOTNET:-}" ]; then
	if [ -x "$HOME/tools/dotnet/dotnet" ]; then
		DOTNET="$HOME/tools/dotnet/dotnet"
	elif command -v dotnet >/dev/null 2>&1; then
		DOTNET="$(command -v dotnet)"
	else
		echo "错误：找不到 dotnet（设置 DOTNET=/path/to/dotnet）" >&2
		exit 1
	fi
fi
if [ ! -x "$DOTNET" ]; then
	echo "错误：DOTNET 不可执行：$DOTNET" >&2
	exit 1
fi
export DOTNET_ROOT=$(cd "$(dirname "$DOTNET")" && pwd)
export HOME=${HOME:-$D/.build-home}
export DOTNET_CLI_HOME=${DOTNET_CLI_HOME:-$D/.build-home}
export NUGET_PACKAGES=${NUGET_PACKAGES:-$D/.nuget}
export NUGET_HTTP_CACHE_PATH=${NUGET_HTTP_CACHE_PATH:-$NUGET_PACKAGES/http-cache}
export XDG_DATA_HOME=${XDG_DATA_HOME:-$D/.xdg}
export XDG_CACHE_HOME=${XDG_CACHE_HOME:-$D/.xdg/cache}
export XDG_CONFIG_HOME=${XDG_CONFIG_HOME:-$D/.xdg/config}
export TMPDIR=$D/.tmp
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
mkdir -p "$DOTNET_CLI_HOME" "$NUGET_PACKAGES" "$XDG_DATA_HOME" "$TMPDIR"
OUT=${1:-$D/build/TBA_Launcher.exe}
if ! "$DOTNET" build "$D/launcher_native.csproj" -c Release -v:minimal; then
	# 某些沙箱里 NuGet 迁移会写只读 HOME；已有 obj/project.assets.json 时跳过 restore。
	echo "宿主 dotnet restore 失败，尝试 --no-restore…" >&2
	if "$DOTNET" build "$D/launcher_native.csproj" -c Release --no-restore -v:minimal; then
		mkdir -p "$(dirname "$OUT")"
		cp "$D/bin/Release/net48/TBA_Launcher.exe" "$OUT"
		ls -lh "$OUT"
		exit 0
	fi
	echo "宿主 dotnet 构建失败，尝试 Docker dotnet/sdk:9.0 兜底…" >&2
	if ! command -v docker >/dev/null 2>&1; then
		echo "错误：宿主 dotnet 失败，且没有 docker 可用" >&2
		exit 1
	fi
	docker run --rm -v "$D:/src" -w /src \
		-e NUGET_PACKAGES=/src/.nuget \
		-e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
		mcr.microsoft.com/dotnet/sdk:9.0 \
		dotnet build /src/launcher_native.csproj -c Release -v:minimal
fi
mkdir -p "$(dirname "$OUT")"
cp "$D/bin/Release/net48/TBA_Launcher.exe" "$OUT"
[ -f "$OUT" ] || { echo "构建失败：$OUT 不存在" >&2; exit 1; }
ls -lh "$OUT"
