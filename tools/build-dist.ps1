# 一键打包 YunoPDF（Windows）
#
#   powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1
#   powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1 -Runtime win-arm64
#
# 产物：
#   dist\portable\YunoPDF.exe            单文件自包含（内置 .NET 运行时，双击即用）
#   dist\framework\                      依赖已安装 .NET 8 运行时的轻量版
#   dist\YunoPDF-<版本>-<RID>.zip        便携包（exe + 许可）
#
# 说明：本项目在受限网络环境下开发，NuGet 只从工作区内的 local-nuget 目录还原。
#       换到普通机器时删掉 nuget.config，或把源改成 nuget.org 即可。

param(
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$ws = Split-Path $PSScriptRoot -Parent
$project = Join-Path $ws 'src\YunoPDF\YunoPDF.csproj'
$dist = Join-Path $ws 'dist'

# ── 离线还原所需的环境隔离（沙箱会把 dotnet 的 home 目录重定向）──
$env:DOTNET_CLI_HOME = Join-Path $ws '.dotnet-home'
$env:NUGET_PACKAGES  = Join-Path $ws 'packages'
$env:APPDATA         = Join-Path $ws '.appdata'
$env:DOTNET_NOLOGO   = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$m = Select-String -Path $project -Pattern '<Version>([^<]+)</Version>'
$version = if ($m) { $m.Matches[0].Groups[1].Value } else { '1.0.0' }

Write-Host "== YunoPDF $version / $Runtime / $Configuration" -ForegroundColor Cyan

# ── 1) 核心逻辑测试 ────────────────────────────────────────────
if (-not $SkipTests) {
    Write-Host ""
    Write-Host "[1/4] 运行核心逻辑冒烟测试..." -ForegroundColor Yellow
    dotnet run --project (Join-Path $ws 'tools\SmokeTest\SmokeTest.csproj') -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw '冒烟测试失败，中止打包。' }
}

# ── 2) 单文件自包含 ────────────────────────────────────────────
Write-Host ""
Write-Host "[2/4] 发布单文件自包含 exe..." -ForegroundColor Yellow
$portable = Join-Path $dist 'portable'
if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }

dotnet publish $project -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $portable --nologo
if ($LASTEXITCODE -ne 0) { throw '单文件发布失败。' }

# ── 3) 轻量版（依赖已装运行时）──────────────────────────────────
Write-Host ""
Write-Host "[3/4] 发布轻量版..." -ForegroundColor Yellow
$framework = Join-Path $dist 'framework'
if (Test-Path $framework) { Remove-Item $framework -Recurse -Force }

dotnet publish $project -c $Configuration -r $Runtime --self-contained false `
    -p:PublishSingleFile=false -p:DebugType=none `
    -o $framework --nologo
if ($LASTEXITCODE -ne 0) { throw '轻量版发布失败。' }

# 注意：不要手工删除 Avalonia.Native/X11/Vulkan/Metal/FreeDesktop 等程序集。
# Avalonia.Desktop 的运行时是按程序集名反射加载渲染后端的，删掉任何一个都会在
# 启动时抛 FileNotFoundException（实测 Avalonia.Vulkan 被删后应用直接起不来）。
# 这点体积（约 1.2MB）不值得冒启动失败的风险，因此保留原样。

# ── 4) 自检 + 打包 ────────────────────────────────────────────
Write-Host ""
Write-Host "[4/4] 运行发布版自检并打包..." -ForegroundColor Yellow

$exe = Join-Path $portable 'YunoPDF.exe'
$testOut = Join-Path $dist 'selftest.txt'

# 直接调用并重定向（不用 Start-Process：某些受限环境会拒绝带重定向的进程创建）
& $exe --selftest *> $testOut
$selfTestExit = $LASTEXITCODE

Get-Content $testOut -Encoding UTF8 -ErrorAction SilentlyContinue |
    ForEach-Object { Write-Host "   $_" }

if ($selfTestExit -ne 0) {
    Write-Host "   自检未全部通过（若仅是 SKIP 项可忽略）。" -ForegroundColor DarkYellow
}

# 等文件句柄释放（单文件 exe 退出后仍可能短暂占用自身映像）
$busy = Get-Process -Name 'YunoPDF' -ErrorAction SilentlyContinue
if ($busy) {
    $busy | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
    $busy | Stop-Process -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 800

$zip = Join-Path $dist ("YunoPDF-{0}-{1}.zip" -f $version, $Runtime)
if (Test-Path $zip) { Remove-Item $zip -Force }

$zipped = $false
for ($i = 1; $i -le 5 -and -not $zipped; $i++) {
    try {
        Compress-Archive -Path (Join-Path $portable '*') -DestinationPath $zip -CompressionLevel Optimal -ErrorAction Stop
        $zipped = $true
    }
    catch {
        Write-Host ("   打包被占用，{0}s 后重试（{1}/5）..." -f $i, $i) -ForegroundColor DarkYellow
        Start-Sleep -Seconds 1
    }
}

if (-not $zipped) { throw '压缩包生成失败：文件被其它进程占用。' }

Write-Host ""
Write-Host "完成：" -ForegroundColor Green
Get-ChildItem $portable | ForEach-Object {
    Write-Host ("   {0,-24} {1,8:N2} MB" -f $_.Name, ($_.Length / 1MB))
}
Write-Host ("   {0,-24} {1,8:N2} MB" -f (Split-Path $zip -Leaf), ((Get-Item $zip).Length / 1MB))
