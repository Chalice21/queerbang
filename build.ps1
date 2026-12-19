# 雀儿棒一键构建脚本：Release 编译 + Inno Setup 打包
# 用法：.\build.ps1 [-Iscc "ISCC.exe 的完整路径"]
param(
    [string]$Iscc = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# 1. 定位可用的 .NET SDK（仅安装运行时时 dotnet --version 会失败，需要跳过）
$dotnetCandidates = @()
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $dotnetCandidates += $cmd.Source }
$dotnetCandidates += "$env:ProgramFiles\dotnet\dotnet.exe"
$dotnet = $null
foreach ($candidate in ($dotnetCandidates | Select-Object -Unique)) {
    if (-not (Test-Path -LiteralPath $candidate)) { continue }
    $sdkDir = Join-Path (Split-Path -Parent $candidate) "sdk"
    if (-not (Test-Path -LiteralPath $sdkDir)) { continue }
    $sdkVersions = @(Get-ChildItem -LiteralPath $sdkDir -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^\d+\.' })
    if ($sdkVersions.Count -gt 0) {
        $dotnet = $candidate
        Write-Host ("使用 .NET SDK " + $sdkVersions[0].Name + " (" + $candidate + ")")
        break
    }
}
if (-not $dotnet) { throw "未找到可用的 .NET SDK 8.0，请先安装 .NET SDK。" }

# 2. 单元测试（纯逻辑测试，不依赖 Windows 音频设备）
Write-Host "[1/3] 运行单元测试 ..." -ForegroundColor Cyan
& $dotnet run --project (Join-Path $root "tests\QueErBang.Tests\QueErBang.Tests.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "单元测试失败。" }

# 3. Release 编译（net48 / x64）
Write-Host "[2/3] 编译 Release ..." -ForegroundColor Cyan
& $dotnet build (Join-Path $root "src\QueErBang\QueErBang.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "编译失败。" }

# 3. 定位 Inno Setup 编译器
if (-not $Iscc) {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { $Iscc = $c; break }
    }
}
if (-not $Iscc -or -not (Test-Path -LiteralPath $Iscc)) {
    throw "未找到 Inno Setup 编译器 ISCC.exe，请安装 Inno Setup 6.3+ 或通过 -Iscc 指定路径。"
}

# 4. 打包安装程序
Write-Host "[3/3] 生成安装包 ..." -ForegroundColor Cyan
& $Iscc (Join-Path $root "installer\QueErBang.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup 打包失败。" }

Write-Host "完成：dist\雀儿棒-Setup-1.6.1.exe" -ForegroundColor Green
