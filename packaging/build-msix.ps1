<#
  Microsoft Store 用のパッケージ（.msix）を作る。

  使い方:
    pwsh packaging\build-msix.ps1                    # x64 の .msix を packaging\out に作る
    pwsh packaging\build-msix.ps1 -Arch arm64        # ARM64 版
    pwsh packaging\build-msix.ps1 -Register          # 作ったレイアウトをこの PC に開発用として登録する（開発者モードが必要）

  Store に提出するパッケージには署名は不要（Microsoft が署名する）。
  .NET 8 デスクトップ ランタイムは Store から入らないので、ランタイムごと含める（self-contained）。
#>
param(
    [ValidateSet('x64', 'arm64')]
    [string]$Arch = 'x64',
    [string]$Version,
    [string]$OutDir,
    [switch]$Register
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
# 相対パスは .NET の CurrentDirectory ではなく PowerShell の現在位置を基準に絶対パスにする
$OutDir = [IO.Path]::GetFullPath($OutDir, $PWD.ProviderPath)

# SDK ツールを実行し、失敗したときだけ出力（エラー詳細は stdout に出る）を表示する
function Invoke-SdkTool([string]$Tool, [string[]]$ToolArgs, [string]$What) {
    $out = & $Tool @ToolArgs 2>&1
    if ($LASTEXITCODE -ne 0) {
        $out | ForEach-Object { Write-Host $_ }
        throw "$What に失敗しました"
    }
}

# バージョンは csproj の <Version>（Store は 4 桁目が 0 でなければならない）
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'FilesBackup.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "バージョンの形式が違います: $Version（例 3.0.0）" }
$packageVersion = "$Version.0"

# Windows SDK のツール（いちばん新しいもの）
$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$sdkBin = Get-ChildItem $kits -Directory -Filter '10.*' |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64' } |
    Where-Object { Test-Path (Join-Path $_ 'makeappx.exe') } |
    Select-Object -First 1
if (-not $sdkBin) { throw 'Windows SDK の makeappx.exe が見つかりません' }
$makeappx = Join-Path $sdkBin 'makeappx.exe'
$makepri = Join-Path $sdkBin 'makepri.exe'

$work = Join-Path $OutDir "work-$Arch"
$layout = Join-Path $work 'layout'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $layout | Out-Null
New-Item -ItemType Directory -Force $OutDir | Out-Null

Write-Host "== publish ($Arch, $Version)"
dotnet publish (Join-Path $root 'FilesBackup.csproj') -c Release -r "win-$Arch" --self-contained true `
    -p:Version=$Version -p:DebugType=none -o $layout
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish に失敗しました' }

Write-Host '== manifest and images'
$manifest = [xml](Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw)
$manifest.Package.Identity.Version = $packageVersion
$manifest.Package.Identity.ProcessorArchitecture = $Arch
$manifest.Save((Join-Path $layout 'AppxManifest.xml'))
Copy-Item (Join-Path $PSScriptRoot 'Images') (Join-Path $layout 'Images') -Recurse

Write-Host '== resources.pri'
$priConfig = Join-Path $work 'priconfig.xml'
Invoke-SdkTool $makepri @('createconfig', '/cf', $priConfig, '/dq', 'ja-JP_en-US', '/pv', '10.0.0', '/o') 'makepri createconfig'
# 既定の priconfig.xml は <packaging>（autoResourcePackage: Scale など）を含み、scale-125 以上の画像を
# resources.scale-*.pri に分離してしまう。単一の .msix では resources.pri しか読まれないので、
# <packaging> を取り除いて全スケールを resources.pri にまとめる。
$config = [xml](Get-Content $priConfig -Raw)
$packaging = @($config.resources.packaging)
foreach ($node in $packaging) { if ($node) { [void]$config.resources.RemoveChild($node) } }
$config.Save($priConfig)
Invoke-SdkTool $makepri @('new', '/pr', $layout, '/cf', $priConfig, '/mn', (Join-Path $layout 'AppxManifest.xml'), '/of', (Join-Path $layout 'resources.pri'), '/o') 'makepri new'
$extraPri = @(Get-ChildItem $layout -Filter 'resources*.pri' | Where-Object { $_.Name -ne 'resources.pri' })
if ($extraPri.Count -gt 0) { throw "resources.pri 以外の .pri が作られました: $($extraPri.Name -join ', ')" }

if ($Register) {
    Write-Host '== register (development)'
    Add-AppxPackage -Register (Join-Path $layout 'AppxManifest.xml') -ForceApplicationShutdown
    Write-Host "登録しました。解除: Get-AppxPackage Yuzuki17.FilesBackup | Remove-AppxPackage"
    return
}

Write-Host '== pack'
$msix = Join-Path $OutDir "FilesBackup_${Version}_$Arch.msix"
Invoke-SdkTool $makeappx @('pack', '/d', $layout, '/p', $msix, '/o') 'makeappx pack'
Write-Host "作成しました: $msix"
$msix
