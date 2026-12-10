# 发布脚本：生成 Windows x64 自包含单文件，并清理调试符号。
# 用法：powershell -ExecutionPolicy Bypass -File tools/publish.ps1 [-Version 1.1.0]
param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "publish/win-x64"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$args = @(
    "publish", (Join-Path $root "src/ChineseChess.App/ChineseChess.App.csproj"),
    "-c", "Release", "-o", $out
)
if ($Version) { $args += "-p:Version=$Version" }

Write-Host ">> dotnet $($args -join ' ')"
& dotnet @args
if ($LASTEXITCODE -ne 0) { throw "publish 失败" }

# 依赖包自带的 PDB 不会被 DebugType 排除，这里统一清掉；用户不需要调试符号。
foreach ($pdb in [System.IO.Directory]::GetFiles($out, "*.pdb")) {
    Remove-Item -LiteralPath $pdb -Force
    Write-Host ">> 删除 $pdb"
}

$exe = Join-Path $out "ChineseChess.App.exe"
if (-not (Test-Path $exe)) { throw "未生成 ChineseChess.App.exe" }

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host ">> 完成：$exe ($sizeMb MB)"
