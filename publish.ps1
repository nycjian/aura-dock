param(
    [switch]$SelfContained
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$outDir = Join-Path $PSScriptRoot "release"
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir | Out-Null
}

$tempPub = Join-Path $PSScriptRoot "bin\publish_tmp"
if (Test-Path $tempPub) {
    Remove-Item -Recurse -Force $tempPub
}

if ($SelfContained) {
    Write-Host "正在打包免运行时自包含单文件版..." -ForegroundColor Cyan
    dotnet publish AuraDock.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o $tempPub
    $targetName = "灵犀Dock-自包含便携版.exe"
} else {
    Write-Host "正在打包超小依赖框架便携单文件版..." -ForegroundColor Cyan
    dotnet publish AuraDock.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o $tempPub
    $targetName = "灵犀Dock-便携版.exe"
}

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败，退出码: $LASTEXITCODE"
}

$srcExe = Join-Path $tempPub "AuraDock.exe"
$dstExe = Join-Path $outDir $targetName
Copy-Item -Force $srcExe $dstExe
Remove-Item -Recurse -Force $tempPub

$sizeMB = [Math]::Round((Get-Item $dstExe).Length / 1MB, 2)
Write-Host "打包完成: $dstExe ($sizeMB MB)" -ForegroundColor Green
