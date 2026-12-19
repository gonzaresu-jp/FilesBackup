<#
  packaging\build-msix.ps1 で作った各アーキテクチャの .msix を、Store に提出する .msixbundle にまとめる。

  使い方:
    pwsh packaging\build-msix.ps1 -Arch x64
    pwsh packaging\build-msix.ps1 -Arch arm64
    pwsh packaging\build-bundle.ps1
#>
param(
    [string]$InDir,
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $InDir) { $InDir = Join-Path $PSScriptRoot 'out' }
$InDir = [IO.Path]::GetFullPath($InDir, $PWD.ProviderPath)
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'FilesBackup.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "バージョンの形式が違います: $Version（例 3.0.0）" }

$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$makeappx = Get-ChildItem $kits -Directory -Filter '10.*' |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
if (-not $makeappx) { throw 'Windows SDK の makeappx.exe が見つかりません' }

$packages = Get-ChildItem $InDir -Filter "FilesBackup_${Version}_*.msix"
if ($packages.Count -eq 0) { throw "$InDir に FilesBackup_${Version}_*.msix がありません" }

$staging = Join-Path $InDir 'bundle-staging'
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Force $staging | Out-Null
$packages | Copy-Item -Destination $staging

$bundle = Join-Path $InDir "FilesBackup_${Version}.msixbundle"
$out = & $makeappx bundle /d $staging /p $bundle /bv "$Version.0" /o 2>&1
if ($LASTEXITCODE -ne 0) {
    $out | ForEach-Object { Write-Host $_ }
    throw 'makeappx bundle に失敗しました'
}
Remove-Item $staging -Recurse -Force
Write-Host "作成しました: $bundle（$($packages.Name -join ', ')）"
$bundle
