# 检查完整安装包和便携包是否对应同一份清单。只读取打包内容，不启动安装程序。
param(
    [Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(?:-sakura\.[1-9][0-9]*)?\z', Options='None')][string]$Version,
    [string]$Artifacts,
    [string]$ExportDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$Artifacts) { $Artifacts = Join-Path $repo 'dist' }
$Artifacts = (Resolve-Path -LiteralPath $Artifacts).Path
$tool = Join-Path $PSScriptRoot 'delta/bin/Release/net10.0-windows/Pane.Delta.dll'
$setup = "Pane-Setup-$Version.exe"
$portable = "Pane-Portable-$Version.zip"
$manifest = "Pane-Manifest-$Version.json"
$expected = @($setup, $portable, $manifest)
$hashes = @{}
foreach ($line in Get-Content -LiteralPath "$Artifacts/SHA256SUMS.txt" -Encoding UTF8) {
    if ($line -cnotmatch '^([a-f0-9]{64})  ([a-zA-Z0-9.-]+)$') { throw '校验表格式错误' }
    $hash = $Matches[1]
    $name = $Matches[2]
    if ($hashes.ContainsKey($name)) { throw "重复条目 $name" }
    if ($name -cnotin $expected -and $name -cnotmatch ('^Pane-Patch-[0-9]+\.[0-9]+\.[0-9]+(?:-sakura\.[1-9][0-9]*)?-' + [regex]::Escape($Version) + '\.zip$')) {
        throw "非发布文件 $name"
    }
    if ((Get-FileHash -LiteralPath "$Artifacts/$name" -Algorithm SHA256).Hash -ne $hash) { throw "文件校验未通过 $name" }
    $hashes[$name] = $hash
}
foreach ($name in $expected) { if (!$hashes.ContainsKey($name)) { throw "附件缺失 $name" } }

$work = Join-Path ([IO.Path]::GetTempPath()) ('Pane-Sakura-verify-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
. "$PSScriptRoot/remove-tree.ps1"
try {
    & dotnet $tool extract "$Artifacts/$setup" "$work/installer"
    if ($LASTEXITCODE) { throw '无法读取安装包载荷' }
    [IO.Compression.ZipFile]::ExtractToDirectory("$Artifacts/$portable", "$work/portable")
    $marker = Join-Path $work 'portable/Pane/portable'
    if ((Get-Item -LiteralPath $marker).Length -ne 0) { throw '便携标记异常' }
    Remove-Item -LiteralPath $marker
    foreach ($kind in @('installer', 'portable/Pane')) {
        $root = Join-Path $work $kind
        $binary = Get-Item -LiteralPath "$root/Pane.App.exe"
        $info = $binary.VersionInfo
        if ("$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)" -ne ($Version -split '-')[0] -or
            ($info.ProductVersion -split '\+')[0] -cne $Version -or
            $info.CompanyName -ne 'SakuraChiyo0v0' -or $info.ProductName -ne 'Pane Sakura') { throw '主程序版本或来源不符' }
        foreach ($component in @('Pane.Maintenance.exe','Uninstall Pane.exe','bin/pane.exe')) {
            $metadata = (Get-Item -LiteralPath "$root/$component").VersionInfo
            if (($metadata.ProductVersion -split '\+')[0] -cne $Version -or $metadata.FileVersion -ne $info.FileVersion) {
                throw "组件版本不一致 $component"
            }
        }
        foreach ($file in @('resources.pri','Pane.Native.dll','LICENSE','LICENSE-EXCEPTION.md','THIRD_PARTY_NOTICES.md')) {
            if (!(Test-Path -LiteralPath "$root/$file" -PathType Leaf)) { throw "缺少 $file" }
        }
        & dotnet $tool manifest $root $Version "$work/check.json"
        if ($LASTEXITCODE -or (Get-FileHash -LiteralPath "$work/check.json").Hash -ne $hashes[$manifest]) {
            throw "文件清单不一致 $kind"
        }
    }
    $notes = Get-Content -Raw -LiteralPath "$Artifacts/release-notes.md" -Encoding UTF8
    if (!$notes.Contains($setup) -or !$notes.Contains($portable) -or !$notes.Contains('https://github.com/SakuraChiyo0v0/pane-sakura/releases')) {
        throw '更新说明缺少当前版本附件或仓库链接'
    }
    if ($ExportDirectory) {
        if (Test-Path -LiteralPath $ExportDirectory) { throw '请使用新的导出目录' }
        $null = New-Item -ItemType Directory -Path $ExportDirectory
        foreach ($name in @($hashes.Keys) + @('SHA256SUMS.txt','release-notes.md')) {
            Copy-Item -LiteralPath "$Artifacts/$name" -Destination $ExportDirectory
        }
    }
    Write-Host "PASS Pane Sakura $Version · installer + portable · $($hashes.Count) checksums · matching manifests"
} finally {
    Remove-PaneTemporaryItem $work 'Pane-Sakura-verify-'
}
