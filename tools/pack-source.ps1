# 生成 GitHub 发布用的开源源码包
#
#   powershell -ExecutionPolicy Bypass -File tools\pack-source.ps1
#
# 产物：dist\YunoPDF-<版本>-source.zip
#
# 只收白名单内容：源码、测试工具、文档、许可。构建产物与离线包缓存一律排除，
# 否则 zip 会从 1MB 膨胀到几百 MB，而且把本机路径泄进公网仓库。

param(
    [string]$Output
)

$ErrorActionPreference = 'Stop'

$ws      = Split-Path $PSScriptRoot -Parent
$dist    = Join-Path $ws 'dist'
$project = Join-Path $ws 'src\YunoPDF\YunoPDF.csproj'

$m = Select-String -Path $project -Pattern '<Version>([^<]+)</Version>'
$version = if ($m) { $m.Matches[0].Groups[1].Value } else { '1.0.0' }

if (-not $Output) { $Output = Join-Path $dist ("YunoPDF-{0}-source.zip" -f $version) }

if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }
if (Test-Path $Output) { Remove-Item $Output -Force }

# 白名单：这些目录/文件全部收进包里
$includes = @(
    'src',
    'tools',
    'site',
    'docs',
    'README.md',
    'README.en.md',
    'README.zh-Hant.md',
    'README.ja.md',
    'README.ko.md',
    'LICENSE',
    'THIRD-PARTY-NOTICES.txt',
    '.gitignore',
    'nuget.config'
)

# 黑名单：即使落在白名单目录内也要剔除
$excludeDirs  = @('bin', 'obj', 'dist', 'packages', 'local-nuget', '.appdata', '.dotnet-home', 'shots', '.vs', '_probe', '_dumpstrings', '_sigprobe')
$excludeFiles = @('*.user', '*.suo', '*.yunoink', 'crash.log', 'selftest.log', 'scaled_*.png', '_measure.html', '_*.py')

$staging = Join-Path ([System.IO.Path]::GetTempPath()) ("yunopdf-src-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    $root = Join-Path $staging 'YunoPDF'
    New-Item -ItemType Directory -Path $root | Out-Null

    foreach ($item in $includes) {
        $src = Join-Path $ws $item
        if (-not (Test-Path $src)) { Write-Host "   skip $item (missing)" -ForegroundColor DarkGray; continue }

        if (Test-Path $src -PathType Container) {
            Get-ChildItem $src -Recurse -Force -File | ForEach-Object {
                $rel = $_.FullName.Substring($ws.Length + 1)

                $parts = $rel -split '[\\/]'
                $bad = $false
                foreach ($p in $parts) {
                    if ($excludeDirs -contains $p) { $bad = $true; break }
                }
                if ($bad) { return }

                foreach ($pat in $excludeFiles) {
                    if ($_.Name -like $pat) { return }
                }

                $target = Join-Path $root $rel
                $dir = Split-Path $target -Parent
                if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
                Copy-Item $_.FullName $target -Force
            }
        }
        else {
            Copy-Item $src (Join-Path $root $item) -Force
        }
    }

    # 源码包附带一个入场说明，GitHub 上直接点开就知道怎么构建
    $readme = @"

YunoPDF $version -- 源码包
===========================

这是 YunoPDF 的完整源码，随 GitHub Release 发布。

构建
----
  dotnet build src\YunoPDF\YunoPDF.csproj -c Release
  dotnet run   --project src\YunoPDF\YunoPDF.csproj

打包成单文件 exe：
  powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1

测试
----
  dotnet run --project tools\SmokeTest\SmokeTest.csproj     # 核心逻辑 12 项
  dotnet run --project tools\ClickTest\ClickTest.csproj     # 指针交互 34 项

多语说明
--------
  README.md（简体中文）/ README.zh-Hant.md / README.en.md / README.ja.md / README.ko.md

介绍网站
--------
  site\ 是纯静态单页（无构建步骤），双击 site\index.html 即可本地预览，
  也可以整个目录推到 GitHub Pages。站点的图标与截图由 tools\site_assets.py 生成。

许可
----
  应用代码 MIT，见 LICENSE。
  第三方组件（Avalonia / SkiaSharp / PDFium / CommunityToolkit.Mvvm 等）许可见
  THIRD-PARTY-NOTICES.txt。分发二进制时须一并提供这两个文件。

  注意：本包不含 NuGet 包缓存，需要能访问 nuget.org。
"@
    $readmePath = Join-Path $root 'SOURCE-README.txt'
    [System.IO.File]::WriteAllText($readmePath, $readme, (New-Object System.Text.UTF8Encoding($true)))

    Compress-Archive -Path (Join-Path $root '*') -DestinationPath $Output -CompressionLevel Optimal

    $size = (Get-Item $Output).Length / 1MB
    $count = (Get-ChildItem $root -Recurse -File).Count
    Write-Host ''
    Write-Host '完成：' -ForegroundColor Green
    Write-Host ("   {0,-34} {1,8:N2} MB   {2} files" -f (Split-Path $Output -Leaf), $size, $count)
}
finally {
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue }
}
