# 导出与打包共享政策读取、解码及示意路径豁免；规则本身不进入公开源码。
function Read-ForbiddenRules([string]$PolicyPath) {
    $policy=[IO.File]::ReadAllText($PolicyPath)
    $block=[regex]::Match($policy,'(?ms)^```forbidden\s*\r?\n(.*?)^```')
    if(!$block.Success){throw '缺少禁用词规则'}
    $result=@($block.Groups[1].Value -split '\r?\n' | Where-Object {$_.Trim() -ne ''} | ForEach-Object {[regex]::new($_,[Text.RegularExpressions.RegexOptions]::IgnoreCase)})
    if(!$result.Count){throw '禁用词规则为空'}
    return $result
}
function Mask-Example([string]$Value) {
    $latinName=[Text.Encoding]::GetEncoding(28591).GetString([Text.Encoding]::UTF8.GetBytes('你'))
    $pattern='(?i)[A-Z]:[\\/]+Users[\\/]+(?:你|'+[regex]::Escape($latinName)+')(?=[\\/]|$)'
    [regex]::Replace($Value,$pattern,[Text.RegularExpressions.MatchEvaluator]{param($m) ' ' * $m.Length})
}
$ForbiddenEncodings=@([Text.Encoding]::UTF8,[Text.Encoding]::GetEncoding(28591),[Text.Encoding]::Unicode)
# 仅 Sakura 策略显式标注的完整样例可比对指纹。保留其他策略的原始判定。
function Test-PanePublicExample([string]$File,[Text.RegularExpressions.Match]$Match) {
    if ([IO.Path]::GetFileName($File) -cne 'Pane.App.exe' -or !$Match.Groups['PaneExample'].Success) { return $false }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Match.Value))).Replace('-', '') }
    finally { $sha.Dispose() }
    return $digest -in @(
        '6c3ab6f0b5c329016ebb8b915dac286e612200926f54dddd6e856887b279e24d'
        '9a6e7e88e9c603135827d6e838b2644b95ed1c82d3773617e631f117d8467e5b'
        '421082414150d101882effdbbb2e9b926f27e39406778d73f52215eef88f3fdf'
        '8d2ee8a6e452efa363a3b328a1dd0d73ba6ec85c6bf415788fe08fc4a80af62c'
        'd427c5fb8c63cd5d9be1f084b60286c098b23365c1ca5f23426bcdd7d812aac8'
        'c46c5a27554f16fe7e08701dead3f19fbcccbf5b04f89f641e5f4613a0e4a184'
    )
}
function Assert-ForbiddenFiles([string[]]$Files,[regex[]]$Rules) {
    $hits=[Collections.Generic.List[string]]::new()
    $examples=0
    foreach($file in $Files){
        $bytes=[IO.File]::ReadAllBytes($file)
        foreach($encoding in $ForbiddenEncodings){
            $content=Mask-Example ($encoding.GetString($bytes))
            for($i=0;$i -lt $Rules.Count;$i++){
                foreach($hit in $Rules[$i].Matches($content)){
                    if(Test-PanePublicExample $file $hit){$examples++;continue}
                    $hits.Add("$file : 规则 $($i+1)，$($encoding.WebName)")
                    break
                }
            }
        }
    }
    if($examples){Write-Host "已核对固定公开示例 $examples 处（含不同解码）"}
    if($hits.Count){$hits | Write-Host;throw "打包扫描失败：$($hits.Count) 个命中（含不同解码）"}
    Write-Host "打包扫描通过：$($Files.Count) 个文件，$($Rules.Count) 条规则，UTF-8 / Latin-1 / UTF-16LE，0 命中"
}

# 先检查 ZIP 条目名和展开的清单，再用客户端的还原与全目录哈希校验检查最终内容。
function Assert-ReleasePatch([string]$Patch,[string]$Baseline,[string]$Manifest,[string]$From,[string]$To,[regex[]]$Rules) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $work=New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('Pane-Scan-'+[guid]::NewGuid()))
    try {
        $zip=[IO.Compression.ZipFile]::OpenRead($Patch)
        try {
            $names=Join-Path $work.FullName 'names.txt'
            [IO.File]::WriteAllLines($names,[string[]]@($zip.Entries | ForEach-Object {$_.FullName}))
            $metadata=@($names)
            foreach($entry in $zip.Entries){
                if($entry.FullName -cmatch '^[df]/[0-9]+$'){continue}
                if($entry.FullName -cnotin 'base.json','patch.json'){throw "未知补丁条目：$($entry.FullName)"}
                $path=Join-Path $work.FullName $entry.FullName
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$path)
                $metadata+=$path
            }
            Assert-ForbiddenFiles -Files $metadata -Rules $Rules
        } finally {$zip.Dispose()}
        $output=Join-Path $work.FullName 'verified'
        $tool=Join-Path $PSScriptRoot 'delta/bin/Release/net10.0-windows/Pane.Delta.dll'
        & dotnet @($tool,'verify',$Baseline,$Patch,$Manifest,$From,$To,$output)
        if($LASTEXITCODE){throw "补丁还原校验失败：$From 至 $To"}
        Assert-ForbiddenFiles -Files @(Get-ChildItem -LiteralPath $output -File -Recurse | ForEach-Object {$_.FullName}) -Rules $Rules
    } finally {
        . (Join-Path $PSScriptRoot 'remove-tree.ps1')
        Remove-PaneTemporaryItem $work.FullName 'Pane-Scan-'
    }
}
