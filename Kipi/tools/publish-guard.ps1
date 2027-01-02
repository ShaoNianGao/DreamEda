<#
.SYNOPSIS
    发布前后的配置文件保护（备份 / 还原 / 校验）。

.DESCRIPTION
    功能描述：RAG 库的嵌入与重排序接口配置（provider / api_url / api_key / model）已经由用户在本机配置好，
    打包发布时绝不能被默认值覆盖。本脚本提供三个动作：
      snapshot  记录所有承载配置的文件的 SHA256、长度与关键字段指纹，并把原文件字节备份到状态目录；
      restore   逐个比对，若文件被发布过程改动或删除，则用备份逐字节还原；
      verify    再次比对并写出证据文件（每个文件发布前后哈希是否一致、关键字段是否仍在）。
    配合 publish-v1.2.ps1 使用：snapshot → dotnet publish → restore → verify。

.PARAMETER Action
    动作：snapshot / restore / verify。

.PARAMETER PublishDir
    发布目录，默认 <项目根>\pubilsh。

.PARAMETER ConfigPaths
    显式指定的配置文件路径；留空时自动发现。

.PARAMETER StateFile
    状态文件（记录快照信息），默认 <发布目录>\.config-guard\state.json。

.PARAMETER EvidenceFile
    证据文件（verify 时写出），默认 <发布目录>\.config-guard\evidence.json。

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File publish-guard.ps1 -Action snapshot
#>
[CmdletBinding()]
param(
    [ValidateSet('snapshot', 'restore', 'verify')]
    [string]$Action = 'verify',
    [string]$PublishDir = 'G:\python\嘉立创cli nlp绘制板子\pubilsh',
    [string[]]$ConfigPaths,
    [string]$StateFile,
    [string]$EvidenceFile
)

$ErrorActionPreference = 'Stop'

if (-not $StateFile) { $StateFile = Join-Path $PublishDir '.config-guard\state.json' }
if (-not $EvidenceFile) { $EvidenceFile = Join-Path $PublishDir '.config-guard\evidence.json' }
$backupDir = Join-Path (Split-Path -Parent $StateFile) 'backup'

# 承载嵌入/重排序接口配置的文件名模式
$configNames = @('config.json', 'dreameda.rag.json')

function Get-ConfigFiles {
    if ($ConfigPaths -and $ConfigPaths.Count -gt 0) { return $ConfigPaths }

    $found = New-Object System.Collections.Generic.List[string]
    if (Test-Path $PublishDir) {
        foreach ($name in $configNames) {
            Get-ChildItem -LiteralPath $PublishDir -Recurse -Filter $name -File -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match 'rag_data' -or $_.Name -eq 'dreameda.rag.json' } |
                ForEach-Object { if (-not $found.Contains($_.FullName)) { $found.Add($_.FullName) } }
        }
    }

    # 独立发布的 cat_rag 目录（不在本次发布范围内，但同样纳入核对）
    foreach ($extra in @('G:\python\cat_rag\win-x64\rag_data\config.json', 'G:\python\cat_rag\linux-x64\rag_data\config.json')) {
        if ((Test-Path $extra) -and (-not $found.Contains($extra))) { $found.Add($extra) }
    }

    return $found.ToArray()
}

function Get-FieldFingerprints([string]$path) {
    <#
    .SYNOPSIS
        读取配置文件里嵌入/重排序接口字段的指纹（长度与哈希前 16 位，不记录明文）。
    .DESCRIPTION
        功能描述：这些字段在配置文件里的**实际 JSON 路径是 model.<字段名>**（例如
        model.embedding_provider），证据文件里同时写出扁平字段名与 json_path，
        避免按文档核对的人在文件里找不到对应节点。
    #>
    $result = [ordered]@{}
    try {
        $json = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        $model = $json.model
        if ($null -eq $model) { return $result }
        foreach ($field in @('embedding_provider', 'embedding_api_url', 'embedding_api_key', 'embedding_model_name',
                'rerank_provider', 'rerank_api_url', 'rerank_api_key', 'rerank_model_name')) {
            $value = $model.$field
            if ($null -eq $value) {
                $result[$field] = [ordered]@{ present = $false; json_path = "model.$field" }
            }
            else {
                $text = [string]$value
                $sha = [System.Security.Cryptography.SHA256]::Create()
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
                $hash = ($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join ''
                $result[$field] = [ordered]@{
                    present   = $true
                    nonEmpty  = ($text.Length -gt 0)
                    length    = $text.Length
                    sha256    = $hash.Substring(0, 16)
                    json_path = "model.$field"
                }
            }
        }
    }
    catch {
        $result['_parse_error'] = $_.Exception.Message
    }
    return $result
}

function Get-Sha256([string]$path) {
    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLower()
}

switch ($Action) {
    'snapshot' {
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
        $entries = @()
        foreach ($file in (Get-ConfigFiles)) {
            if (-not (Test-Path -LiteralPath $file)) { continue }
            $hash = Get-Sha256 $file
            $backup = Join-Path $backupDir ([System.IO.Path]::GetFileName($file) + '.' + $hash.Substring(0, 12))
            Copy-Item -LiteralPath $file -Destination $backup -Force
            $entries += [ordered]@{
                path        = $file
                sha256      = $hash
                bytes       = (Get-Item -LiteralPath $file).Length
                backup      = $backup
                captured_at = (Get-Date).ToString('s')
                fields      = Get-FieldFingerprints $file
            }
            Write-Output "[snapshot] $file  sha256=$hash  bytes=$((Get-Item -LiteralPath $file).Length)"
        }

        $state = [ordered]@{
            publish_dir = $PublishDir
            captured_at = (Get-Date).ToString('s')
            files       = $entries
        }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $StateFile) | Out-Null
        ($state | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $StateFile -Encoding UTF8
        Write-Output "[snapshot] 状态已写入 $StateFile（共 $($entries.Count) 个文件）"
    }

    'restore' {
        if (-not (Test-Path -LiteralPath $StateFile)) { throw "未找到状态文件：$StateFile（请先执行 snapshot）" }
        $state = Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $restored = 0
        foreach ($entry in $state.files) {
            $current = if (Test-Path -LiteralPath $entry.path) { Get-Sha256 $entry.path } else { $null }
            if ($current -eq $entry.sha256) {
                Write-Output "[restore] 未变化：$($entry.path)"
                continue
            }

            if (-not (Test-Path -LiteralPath $entry.backup)) {
                Write-Output "[restore] 备份缺失，无法还原：$($entry.path)"
                continue
            }

            Copy-Item -LiteralPath $entry.backup -Destination $entry.path -Force
            $restored++
            Write-Output "[restore] 已还原：$($entry.path)（原哈希 $($entry.sha256)）"
        }
        Write-Output "[restore] 共还原 $restored 个文件"
    }

    'verify' {
        if (-not (Test-Path -LiteralPath $StateFile)) { throw "未找到状态文件：$StateFile（请先执行 snapshot）" }
        $state = Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $results = @()
        $allIdentical = $true

        foreach ($entry in $state.files) {
            $exists = Test-Path -LiteralPath $entry.path
            $after = if ($exists) { Get-Sha256 $entry.path } else { $null }
            $identical = ($after -eq $entry.sha256)
            if (-not $identical) { $allIdentical = $false }

            $fieldsAfter = if ($exists) { Get-FieldFingerprints $entry.path } else { [ordered]@{} }
            $fieldsBefore = $entry.fields
            $fieldsKept = $true
            foreach ($field in $fieldsBefore.PSObject.Properties.Name) {
                if ($field -eq '_parse_error') { continue }
                $before = $fieldsBefore.$field
                if ($before.present -and -not $fieldsAfter.Contains($field)) { $fieldsKept = $false }
                elseif ($before.present -and $fieldsAfter[$field].present -and $before.sha256 -ne $fieldsAfter[$field].sha256) { $fieldsKept = $false }
            }
            if (-not $fieldsKept) { $allIdentical = $false }

            $results += [ordered]@{
                path           = $entry.path
                exists         = $exists
                sha256_before  = $entry.sha256
                sha256_after   = $after
                identical      = $identical
                fields_kept    = $fieldsKept
                bytes_before   = $entry.bytes
                bytes_after    = if ($exists) { (Get-Item -LiteralPath $entry.path).Length } else { 0 }
                fields_after   = $fieldsAfter
            }

            Write-Output ("[verify] {0}  identical={1}  fields_kept={2}" -f $entry.path, $identical, $fieldsKept)
        }

        $evidence = [ordered]@{
            generated_at     = (Get-Date).ToString('s')
            publish_dir      = $PublishDir
            field_json_root  = 'model'
            field_json_note  = '字段在配置文件里的实际 JSON 路径为 model.<字段名>，每个字段对象里的 json_path 已写明'
            all_identical    = $allIdentical
            file_count       = $results.Count
            files            = $results
        }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $EvidenceFile) | Out-Null
        ($evidence | ConvertTo-Json -Depth 10) | Set-Content -LiteralPath $EvidenceFile -Encoding UTF8
        Write-Output "[verify] 证据已写入 $EvidenceFile；全部一致=$allIdentical"

        if (-not $allIdentical) { exit 1 }
    }
}
