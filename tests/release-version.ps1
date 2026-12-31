$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/release-version.ps1')
function Assert-NextVersion($Previous, $Kinds, $Override, $Expected) {
    $items = @($Kinds | ForEach-Object { [pscustomobject]@{kind = $_} })
    $actual = Get-NextPaneVersion $Previous $items $Override
    if ($actual -ne $Expected) { throw "上版 $Previous 更新 $Kinds 预期 $Expected，实际 $actual" }
}
Assert-NextVersion '0.1.814' @('new') '' '1.0.0'
Assert-NextVersion '1.0.0' @('fixed') '' '1.0.1'
Assert-NextVersion '1.0.1' @('fixed','improved') '' '1.1.0'
Assert-NextVersion '1.0.0' @('new') '' '1.1.0'
Assert-NextVersion '1.1.0' @('fixed') '2.0.0' '2.0.0'
Assert-NextVersion '1.1.0' @() '' '1.1.1'
Write-Host 'PASS release version (6 cases)'

function Assert-Sakura([string]$Base, [string[]]$History, [string]$Expected) {
    $actual = Get-NextSakuraVersion $Base $History
    if ($Expected -cne $actual -or (Get-NextSakuraVersion $Base $History $Expected) -cne $Expected) {
        throw "预期 $Expected，实际 $actual"
    }
}
function Assert-Rejected([scriptblock]$Action) {
    try { & $Action } catch { return }
    throw "未拒绝无效版本 $Action"
}
$versions = @('2.4.0','2.3.0-sakura.1','2.3.0-sakura.9','2.3.0-sakura.10','2.3.1-sakura.1')
Assert-Sakura '2.3.0' @('2.4.0') '2.3.0-sakura.1'
Assert-Sakura '2.3.0' $versions[0..2] '2.3.0-sakura.10'
Assert-Sakura '2.3.0' $versions[0..3] '2.3.0-sakura.11'
Assert-Sakura '2.3.1' $versions[0..3] '2.3.1-sakura.1'
Assert-Rejected { Get-NextSakuraVersion '2.3.0' $versions[0..2] '2.3.0-sakura.11' }
Assert-Rejected { Get-NextSakuraVersion '2.3.0' $versions[0..2] '2.5.0' }
foreach ($invalid in '2.2.0','2.3','2.3.1.1','02.3.1','2.3.1-beta.1','') {
    Assert-Rejected { Get-NextSakuraVersion $invalid $versions }
}
if (($versions -join ',') -cne (($versions | Sort-Object { Get-PaneVersionKey $_ }) -join ',')) { throw '版本顺序错误' }
foreach ($invalid in '2.3.0-sakura.0','2.3.0-sakura.01','2.3.0-sakura.2147483648','2.3.0-Sakura.1',"2.3.0-sakura.1`n") {
    Assert-Rejected { Get-PaneVersionKey $invalid }
}
Write-Host 'PASS Sakura stable versions, revision order, migration and validation'
