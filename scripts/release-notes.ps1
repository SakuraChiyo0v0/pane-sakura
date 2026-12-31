param([Parameter(Mandatory=$true)][string]$Source,[Parameter(Mandatory=$true)][string]$Output,[Parameter(Mandatory=$true)][string]$Version,[string]$Date=(Get-Date -Format 'yyyy-MM-dd'))
$ErrorActionPreference='Stop'
# 先全部校验，再写生成目录；源文件永不改写。
$notes=@();$versions=@{}
foreach($file in Get-ChildItem -LiteralPath $Source -Filter '*.json' -File){
    try {
        $note=Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        $next=$file.Name -eq 'next.json'
        if($next -and $note.PSObject.Properties.Name -contains 'version'){throw 'next.json 不能带 version'}
        if($note.PSObject.Properties.Name -contains 'notice' -and $note.notice -isnot [string]){throw 'notice 必须是字符串'}
        if($null -eq $note.items -or $note.items -isnot [Array]){throw 'items 必须是数组'}
        foreach($item in $note.items){
            if($item.kind -cnotin @('new','improved','fixed')){throw '无效 kind'}
            if($item.text -isnot [string] -or [string]::IsNullOrWhiteSpace($item.text)){throw 'text 不能为空'}
        }
        if($next){
            if($note.items.Count -eq 0){continue}
            $note | Add-Member -NotePropertyName version -NotePropertyValue $Version
            $note | Add-Member -NotePropertyName date -NotePropertyValue $Date -Force
        }
        if($note.version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$'){throw '无效 version'}
        $v=[version]$note.version
        $key='{0}.{1}.{2}.{3}' -f $v.Major,$v.Minor,$v.Build,[Math]::Max(0,$v.Revision)
        if($versions.ContainsKey($key)){throw "重复版本，与 $($versions[$key]) 冲突"}
        $versions[$key]=$file.Name
        $notes+=,$note
    }catch{throw "$($file.Name): $($_.Exception.Message)"}
}
New-Item -ItemType Directory -Path $Output -Force | Out-Null
# 单个汇总文件避免增量构建残留旧 next 版本。
[IO.File]::WriteAllText((Join-Path $Output 'catalog.json'),(ConvertTo-Json -InputObject @($notes) -Depth 8),[Text.UTF8Encoding]::new($false))
$current=$notes | Where-Object { [version]$_.version -eq [version]$Version } | Select-Object -First 1
$blocks = @()
$banner = "docs/images/release/v$Version.png"
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot "../$banner") -PathType Leaf) {
    $blocks += '<p align="center"><img src="https://raw.githubusercontent.com/SakuraChiyo0v0/pane-sakura/v{0}/{1}" alt="Pane Sakura {0}" width="720"></p>' -f $Version, $banner
}
if (![string]::IsNullOrWhiteSpace($current.notice)) {
    $blocks += "> [!IMPORTANT]`n> " + ($current.notice -replace '\r\n?|\n', "`n> ")
}

$titles = [ordered]@{ new = '新增'; improved = '改进'; fixed = '修复' }
foreach ($kind in $titles.Keys) {
    $highlights = @()
    $others = @()
    foreach ($item in $current.items) {
        if ($item.kind -ne $kind) { continue }
        if ([object]::Equals($item.highlight, $true)) {
            $highlights += '- ' + $item.text
        } else {
            $others += '- ' + $item.text
        }
    }
    $lines = $highlights + $others
    if ($lines.Count) {
        $blocks += "## $($titles[$kind])`n`n" + ($lines -join "`n")
    }
}

$footer = @'
## 下载与校验

<details>
<summary><b>下载哪个文件</b></summary>

| 文件 | 说明 |
|---|---|
| `Pane-Setup-{V}.exe` | **安装包（推荐）**，仅当前用户可用。沿用已有 Pane 安装和设置，支持应用内更新。 |
| `Pane-Portable-{V}.zip` | **便携版**，请完整解压到单独文件夹。数据保存在程序旁的 `data` 目录，需自行下载新版。 |
| `Pane-Patch-*.zip`、`Pane-Manifest-{V}.json` | 软件内增量更新使用，不需要手动下载 |
| `SHA256SUMS.txt` | 以上文件的 SHA-256 校验值 |

安装包未做 Windows 代码签名。请核对发布仓库、版本和 SHA-256，完整说明见 [README](https://github.com/SakuraChiyo0v0/pane-sakura#安装)

</details>

<details>
<summary><b>校验文件</b></summary>

在下载目录运行以下命令，核对结果与 `SHA256SUMS.txt` 中的对应条目是否一致。

```powershell
Get-FileHash .\Pane-Setup-{V}.exe -Algorithm SHA256
```

</details>

在 [Pane Sakura 发布页](https://github.com/SakuraChiyo0v0/pane-sakura/releases) 查看其他版本。
'@
$blocks += $footer.Replace('{V}', $Version)
$markdown = (($blocks -join "`n`n") -replace '\r\n?', "`n") + "`n"
[IO.File]::WriteAllText((Join-Path $Output 'release-notes.md'), $markdown, [Text.UTF8Encoding]::new($false))
