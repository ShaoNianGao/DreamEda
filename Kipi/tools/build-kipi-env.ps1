<#
.SYNOPSIS
    构建 Dream EDA 内置的 KiPI 独立 Python 环境（发布产物目录下的 kipi_env\）。

.DESCRIPTION
    功能描述：把「Python 官方嵌入式发行包 + KiPI 运行所需全部依赖 + KiPI 源码」一次性装进
    <发布目录>\kipi_env\，使交付物无需用户机器上的 Python、也无需再执行 pip install 即可启动 KiPI。
    步骤：
      1. 下载并解压 python-3.11.9-embed-amd64.zip（官方嵌入式发行包，不写注册表、不依赖系统 Python）
      2. 打开 python311._pth 里的 site 支持并登记 Lib\site-packages
      3. 用 get-pip.py 给该环境装上 pip
      4. 按 KiPI 的 requirements-standalone.txt 预装全部依赖（全部为 PyPI 预编译 wheel，无需本机编译）
      5. 复制 KiPI 上游源码（含 LICENSE）到 kipi_env\kipi
      6. 自检：确认 KiPI 声明的 12 个模块都能被该环境导入
    该脚本可重复执行；已存在的环境会被整体重建（-Force）或跳过（默认）。

.PARAMETER EnvRoot
    环境根目录，默认 <项目根>\pubilsh\kipi_env。

.PARAMETER SourceDir
    KiPI 上游源码目录（已按官方 tree SHA 校验），默认 <项目根>\参考\KiPI-upstream\KiPI-main。

.PARAMETER HostPython
    本机 Python 解释器（只用来跑 pip --target，把依赖装进内置环境）。

.PARAMETER IndexUrl
    PyPI 镜像地址；默认清华镜像，留空则用官方源。

.PARAMETER Force
    已存在环境时先删除再重建。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build-kipi-env.ps1
#>
[CmdletBinding()]
param(
    [string]$EnvRoot = 'G:\python\嘉立创cli nlp绘制板子\pubilsh\kipi_env',
    [string]$SourceDir = 'G:\python\嘉立创cli nlp绘制板子\参考\KiPI-upstream\KiPI-main',
    [string]$HostPython = 'C:\Program Files\Python311\python.exe',
    [string]$IndexUrl = 'https://pypi.tuna.tsinghua.edu.cn/simple',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$pythonZip = Join-Path $env:TEMP 'python-3.11.9-embed-amd64.zip'
$pythonUrl = 'https://www.python.org/ftp/python/3.11.9/python-3.11.9-embed-amd64.zip'
$getPipUrl = 'https://bootstrap.pypa.io/get-pip.py'

Write-Output "[1/5] 准备环境目录：$EnvRoot"
if (Test-Path $EnvRoot) {
    if ($Force) {
        Remove-Item -LiteralPath $EnvRoot -Recurse -Force
    }
    else {
        Write-Output "      环境已存在，未指定 -Force，直接退出（需要重建请加 -Force）。"
        exit 0
    }
}
New-Item -ItemType Directory -Force -Path (Join-Path $EnvRoot 'python') | Out-Null

Write-Output "[2/5] 下载官方嵌入式 Python 3.11.9"
if (-not (Test-Path $pythonZip)) {
    curl.exe -sSL --max-time 600 -o $pythonZip $pythonUrl
}
Expand-Archive -LiteralPath $pythonZip -DestinationPath (Join-Path $EnvRoot 'python') -Force

$pth = Join-Path $EnvRoot 'python\python311._pth'
Write-Output "[3/5] 打开 site 支持：$pth"
@"
python311.zip
.
Lib\site-packages
import site
"@ | Set-Content -LiteralPath $pth -Encoding ASCII
New-Item -ItemType Directory -Force -Path (Join-Path $EnvRoot 'python\Lib\site-packages') | Out-Null

$py = Join-Path $EnvRoot 'python\python.exe'
$sitePackages = Join-Path $EnvRoot 'python\Lib\site-packages'

Write-Output "[4/5] 预装 KiPI 全部依赖（requirements-standalone.txt）"
# 说明：嵌入式发行包本身不带 pip。这里用「本机 Python 的 pip + --target」把依赖直接装进内置环境的
# site-packages，既不需要 get-pip（外网不稳定时容易超时），也保证交付物里已经装好全部依赖。
$req = Join-Path $SourceDir 'requirements-standalone.txt'
$pipArgs = @('-m', 'pip', 'install', '--disable-pip-version-check', '--no-warn-script-location',
    '--target', $sitePackages, '--upgrade', '-r', $req)
if ($IndexUrl) {
    $pipArgs += @('-i', $IndexUrl, '--trusted-host', ([Uri]$IndexUrl).Host)
}

& $HostPython @pipArgs
if ($LASTEXITCODE -ne 0) { throw "依赖安装失败，退出码 $LASTEXITCODE" }

Write-Output "[5/6] 校验依赖（内置解释器自检）"

Write-Output "[5/5] 复制 KiPI 上游源码与许可证"
$kipiDst = Join-Path $EnvRoot 'kipi'
New-Item -ItemType Directory -Force -Path $kipiDst | Out-Null
Copy-Item -Path (Join-Path $SourceDir 'kipi') -Destination $kipiDst -Recurse -Force
Copy-Item -Path (Join-Path $SourceDir 'LICENSE') -Destination $kipiDst -Force
Copy-Item -Path (Join-Path $SourceDir 'kipi_launcher.py') -Destination $kipiDst -Force
Copy-Item -Path (Join-Path $SourceDir 'pyproject.toml') -Destination $kipiDst -Force
if (Test-Path (Join-Path $SourceDir 'docs')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $kipiDst 'docs') | Out-Null
    Copy-Item -Path (Join-Path $SourceDir 'docs\help.html') -Destination (Join-Path $kipiDst 'docs') -Force
}
if (Test-Path (Join-Path $SourceDir 'examples')) {
    Copy-Item -Path (Join-Path $SourceDir 'examples') -Destination $kipiDst -Recurse -Force
}

Write-Output "自检：导入 KiPI 声明的全部模块"
$check = @'
import importlib.util, sys
mods = ("qtpy","PySide6","pyvista","pyvistaqt","numpy","shapely","scipy","triangle","pyamg","plotly","matplotlib","yaml")
missing = [m for m in mods if importlib.util.find_spec(m) is None]
print("python:", sys.version)
print("missing:", missing)
sys.exit(1 if missing else 0)
'@
$checkFile = Join-Path $env:TEMP 'kipi-env-check.py'
$check | Set-Content -LiteralPath $checkFile -Encoding UTF8
& $py $checkFile
if ($LASTEXITCODE -ne 0) { throw "环境自检失败" }

$size = (Get-ChildItem -LiteralPath $EnvRoot -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum
Write-Output ("完成：{0}（约 {1} MB）" -f $EnvRoot, [math]::Round($size / 1MB, 1))
