param(
  [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $here "launcher_native.csproj"
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue

if ($dotnet) {
  Write-Host "使用 Windows dotnet: $($dotnet.Source)"
  & $dotnet.Source build $project -c $Configuration
  if ($LASTEXITCODE -ne 0) { throw "dotnet build 失败" }
}
else {
  $wsl = Get-Command wsl.exe -ErrorAction SilentlyContinue
  if (-not $wsl) {
    throw "未找到 dotnet SDK，也没有 wsl.exe。请安装 .NET SDK，或在 WSL 里运行 build.sh。"
  }
  $distro = $env:TBA_WSL_DISTRO
  if ([string]::IsNullOrWhiteSpace($distro)) { $distro = "Ubuntu-26.04" }
  Write-Host "使用 WSL ($distro) 里的 dotnet 构建"
  if ($here.Length -lt 3 -or $here[1] -ne ':') {
    throw "当前工程不在 Windows 盘符路径下，无法自动转换到 WSL：$here"
  }
  $linuxHere = "/mnt/" + $here.Substring(0, 1).ToLower() + $here.Substring(2).Replace('\', '/')
  $sh = Join-Path $here ".build-wsl.sh"
  $lines = @(
    '#!/usr/bin/env bash',
    'set -e',
    'export DOTNET_ROOT=$HOME/tools/dotnet',
    'export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1',
    ('export DOTNET_CLI_HOME=' + $linuxHere + '/.dotnet-home'),
    ('export NUGET_PACKAGES=' + $linuxHere + '/.nuget'),
    ('cd "' + $linuxHere + '"'),
    'if [ -x "$HOME/tools/dotnet/dotnet" ]; then DOTNET="$HOME/tools/dotnet/dotnet"; else DOTNET=dotnet; fi',
    ('"$DOTNET" build launcher_native.csproj -c "' + $Configuration + '"')
  )
  [IO.File]::WriteAllText($sh, ($lines -join "`n") + "`n", (New-Object Text.UTF8Encoding($false)))
  & wsl.exe -d $distro -- bash ($linuxHere + "/.build-wsl.sh")
  $code = $LASTEXITCODE
  Remove-Item $sh -Force -ErrorAction SilentlyContinue
  if ($code -ne 0) { throw "WSL dotnet build 失败" }
}

$src = Join-Path $here ("bin\" + $Configuration + "\net48\TBA_Launcher.exe")
if (-not (Test-Path $src)) { throw "构建产物不存在：$src" }
$outDir = Join-Path $here "build"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$dst = Join-Path $outDir "TBA_Launcher.exe"
Copy-Item $src $dst -Force
Write-Host "完成：$dst"
Get-Item $dst | Select-Object Length, LastWriteTime
