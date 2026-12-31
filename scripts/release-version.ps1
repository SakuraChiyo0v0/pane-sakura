# 提交数只写入文件版本，不参与发布号计算。
function Get-NextPaneVersion([version]$Previous, $Items, [string]$VersionOverride) {
    if ($VersionOverride) {
        if ($VersionOverride -notmatch '^\d+\.\d+\.\d+$' -or [version]$VersionOverride -le $Previous) {
            throw '手动版本必须是高于上次发布的三段版本号'
        }
        return ([version]$VersionOverride).ToString()
    }
    if ($Previous.Major -eq 0) { return '1.0.0' }
    if ($Items.kind -contains 'new' -or $Items.kind -contains 'improved') {
        return [version]::new($Previous.Major, $Previous.Minor + 1, 0).ToString()
    }
    return [version]::new($Previous.Major, $Previous.Minor, $Previous.Build + 1).ToString()
}

# 与 SetupFiles.CompareVersions 一致。旧版纯数字排在整个 Sakura 序列之前。
# 每段补齐到 Int32 的最大位数，排序时 .10 排在 .9 之后。
function Get-PaneVersionKey([string]$Version) {
    if ($Version -cmatch '\A((?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2})-sakura\.([1-9][0-9]*)\z') {
        $v = [version]$Matches[1]
        return '1.{0:D10}.{1:D10}.{2:D10}.{3:D10}' -f $v.Major,$v.Minor,$v.Build,([int]$Matches[2])
    }
    if ($Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z') { throw "无效版本号 $Version" }
    $v = [version]$Version
    return '0.{0:D10}.{1:D10}.{2:D10}.{3:D10}' -f $v.Major,$v.Minor,$v.Build,[Math]::Max(0,$v.Revision)
}

function Get-NextSakuraVersion([string]$Base, [string[]]$History, [string]$VersionOverride) {
    $expected = "$Base-sakura.1"
    $null = Get-PaneVersionKey $expected
    $latest = $History | Where-Object { $_ -like '*-sakura.*' } |
        Sort-Object { Get-PaneVersionKey $_ } -Descending | Select-Object -First 1
    if ($latest) {
        $parts = $latest -csplit '-sakura\.'
        if ([version]$parts[0] -gt [version]$Base) { throw '上游基线不能回退' }
        if ($parts[0] -ceq $Base) { $expected = "$Base-sakura.$([int]$parts[1] + 1)" }
    }
    $null = Get-PaneVersionKey $expected
    if ($VersionOverride -and $VersionOverride -cne $expected) { throw "应发布 $expected" }
    return $expected
}

function Get-PaneReleaseVersion([string]$NotesDirectory, [string]$VersionOverride) {
    $next = Get-Content -LiteralPath (Join-Path $NotesDirectory 'next.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $archives = Get-ChildItem -LiteralPath $NotesDirectory -File -Filter '*.json' | Where-Object { $_.Name -ne 'next.json' }
    if ($next.PSObject.Properties.Name -contains 'upstream') {
        return Get-NextSakuraVersion $next.upstream $archives.BaseName $VersionOverride
    }
    # 兼容还没有 upstream 字段的上游发布说明。
    $previous = $archives | Where-Object { $_.BaseName -match '^\d+\.\d+\.\d+$' } |
        ForEach-Object { [version]$_.BaseName } | Sort-Object -Descending | Select-Object -First 1
    if (!$previous) { $previous = [version]'0.0.0' }
    Get-NextPaneVersion $previous $next.items $VersionOverride
}
