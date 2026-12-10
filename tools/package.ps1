# 一键打包：发布单文件 → 生成 portable zip → 生成 MSI 安装包。
# 用法：powershell -ExecutionPolicy Bypass -File tools/package.ps1 [-Version 1.1.0]
param(
    [string]$Version = "1.1.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root "publish/win-x64"
$dist = Join-Path $root "dist"

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path $dist | Out-Null

# 1) 发布单文件（脚本内部会清理 PDB）
& (Join-Path $PSScriptRoot "publish.ps1") -Version $Version
if ($LASTEXITCODE -ne 0) { throw "发布失败" }

# 2) portable zip
$zip = Join-Path $dist "ChineseChess-$Version-portable-win-x64.zip"
Compress-Archive -Path (Join-Path $publish "*") -DestinationPath $zip -CompressionLevel Optimal
Write-Host ">> zip: $zip"

# 3) MSI 安装包
$wixproj = Join-Path $root "installer/ChineseChess.Installer.wixproj"
& dotnet build $wixproj -c Release "-p:ProductVersion=$Version" "-p:PublishDir=$publish"
if ($LASTEXITCODE -ne 0) { throw "安装包构建失败" }

$msi = Join-Path $root "installer/bin/Release/ChineseChess.Installer.msi"
$msiOut = Join-Path $dist "ChineseChess-$Version-win-x64.msi"
Copy-Item $msi $msiOut -Force
Write-Host ">> msi: $msiOut"

Write-Host ""
Write-Host ">> 打包完成，产物在 $dist"
Get-ChildItem $dist | ForEach-Object {
    Write-Host ("   {0}  ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB))
}
