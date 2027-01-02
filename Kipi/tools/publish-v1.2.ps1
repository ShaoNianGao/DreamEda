<#
.SYNOPSIS
    Dream EDA v1.2 发布脚本（配置保护 + 单文件自包含发布 + 文档同步）。

.DESCRIPTION
    功能描述：
      1. 调用 publish-guard.ps1 snapshot，记录发布目录里承载嵌入/重排序接口配置的文件哈希并备份；
      2. 用 dotnet publish 把 DreamEda 发布成 win-x64 自包含单文件（目标机无需安装 .NET），
         产物先落到临时暂存目录，不直接覆盖发布目录；
      3. 只把 DreamEda.exe / DreamEda.pdb / DreamEda.xml 复制进发布目录，绝不触碰 rag_data、
         dreameda.rag.json 与 kipi_env；
      4. 把项目文档里的使用说明与接口文档同步到发布目录的 docs\；
      5. 刷新发布目录里的 DreamEda.zip（仅程序文件，不含 kipi_env）；
      6. 调用 publish-guard.ps1 restore / verify，若配置被动过则逐字节还原，并写出哈希证据文件。
    任何一步失败都会以非零退出码结束，配置还原与校验仍会执行。

.PARAMETER ProjectRoot
    项目根目录，默认 G:\python\嘉立创cli nlp绘制板子。

.PARAMETER PublishDir
    发布目录，默认 <项目根>\pubilsh。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER Runtime
    目标运行时，默认 win-x64。

.PARAMETER SkipZip
    不刷新 DreamEda.zip。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File publish-v1.2.ps1
#>
[CmdletBinding()]
param(
    [string]$ProjectRoot = 'G:\python\嘉立创cli nlp绘制板子',
    [string]$PublishDir,
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'

if (-not $PublishDir) { $PublishDir = Join-Path $ProjectRoot 'pubilsh' }
$project = Join-Path $ProjectRoot 'src\DreamEda\DreamEda.csproj'
$guard = Join-Path $ProjectRoot 'src\DreamEda\Kipi\tools\publish-guard.ps1'
$docsSource = Join-Path $ProjectRoot '项目文档'
$staging = Join-Path $env:TEMP ('dreame-da-publish-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))

function Invoke-Guard([string]$action) {
    Write-Output "===== 配置保护：$action ====="
    & powershell -ExecutionPolicy Bypass -File $guard -Action $action -PublishDir $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "配置保护动作 $action 失败（退出码 $LASTEXITCODE）" }
}

Write-Output "发布目录：$PublishDir"
Write-Output "暂存目录：$staging"

# 1. 发布前快照
Invoke-Guard 'snapshot'

try {
    # 2. 发布到暂存目录
    Write-Output '===== dotnet publish ====='
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    & dotnet publish $project -c $Configuration -r $Runtime --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $staging
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败（退出码 $LASTEXITCODE）" }

    $exe = Join-Path $staging 'DreamEda.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "暂存目录缺少 DreamEda.exe：$staging" }

    # 3. 只复制程序本体文件
    Write-Output '===== 复制程序文件 ====='
    foreach ($name in @('DreamEda.exe', 'DreamEda.pdb', 'DreamEda.xml')) {
        $source = Join-Path $staging $name
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $PublishDir $name) -Force
            $item = Get-Item -LiteralPath (Join-Path $PublishDir $name)
            Write-Output ("已更新 {0}  {1} 字节  {2}" -f $item.FullName, $item.Length, $item.LastWriteTime)
        }
    }

    # 4. 同步文档
    Write-Output '===== 同步文档 ====='
    $docsTarget = Join-Path $PublishDir 'docs'
    New-Item -ItemType Directory -Force -Path $docsTarget | Out-Null
    foreach ($name in @('DreamEDA-v1.2-使用说明.md', 'KiPI接口描述.md', 'RAG库接口描述.md', 'v1.2-验证报告.md')) {
        $source = Join-Path $docsSource $name
        if (Test-Path -LiteralPath $source) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $docsTarget $name) -Force
            Write-Output "已同步文档：$name"
        }
        else {
            Write-Output "跳过（源文档不存在）：$name"
        }
    }

    # 5. 刷新程序包 zip（不含 kipi_env）
    if (-not $SkipZip) {
        Write-Output '===== 刷新 DreamEda.zip ====='
        $zipTemp = Join-Path $env:TEMP ('dreame-da-zip-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        New-Item -ItemType Directory -Force -Path $zipTemp | Out-Null
        foreach ($name in @('DreamEda.exe', 'DreamEda.pdb', 'DreamEda.xml', 'cat_rag.dll.config', 'cat_rag.pdb')) {
            $source = Join-Path $PublishDir $name
            if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $zipTemp $name) -Force }
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zipPath = Join-Path $PublishDir 'DreamEda.zip'
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        [System.IO.Compression.ZipFile]::CreateFromDirectory($zipTemp, $zipPath)
        Remove-Item -LiteralPath $zipTemp -Recurse -Force
        Write-Output ("已刷新 {0}  {1} 字节" -f $zipPath, (Get-Item -LiteralPath $zipPath).Length)
    }
}
finally {
    # 6. 无论成败都还原并校验配置
    Invoke-Guard 'restore'
    Invoke-Guard 'verify'
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
}

$exePath = Join-Path $PublishDir 'DreamEda.exe'
$version = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
Write-Output "===== 发布完成：$exePath  版本 $version ====="
