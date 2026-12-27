param(
    [string]$Version = "0.1.1",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    $distDir = Join-Path $repoRoot "dist"
    $scPublishDir = Join-Path $repoRoot "publish\win-x64-self-contained"
    $fdPublishDir = Join-Path $repoRoot "publish\win-x64-lite"
    $badgeSvgPath = Join-Path $repoRoot "docs\badges\badges.svg"

    if (Test-Path $badgeSvgPath) {
        $svgRaw = Get-Content -Path $badgeSvgPath -Raw
        $svgUpdated = $svgRaw -replace 'v\d+\.\d+\.\d+', "v$Version"
        if ($svgUpdated -ne $svgRaw) {
            Set-Content -Path $badgeSvgPath -Value $svgUpdated -NoNewline -Encoding UTF8
        }
    }

    if (Test-Path $distDir) { Remove-Item -Recurse -Force $distDir }
    if (Test-Path $scPublishDir) { Remove-Item -Recurse -Force $scPublishDir }
    if (Test-Path $fdPublishDir) { Remove-Item -Recurse -Force $fdPublishDir }
    New-Item -ItemType Directory -Path $distDir | Out-Null

    Write-Host "==> Building KyChi v$Version (Release)..." -ForegroundColor Cyan
    dotnet build KyChi.sln -c Release -p:Version=$Version --nologo

    if (-not $SkipTests) {
        Write-Host "==> Running unit tests..." -ForegroundColor Cyan
        dotnet test KyChi.sln -c Release --no-build --nologo --verbosity minimal
    }

    Write-Host "==> Publishing self-contained win-x64 build (no .NET install required)..." -ForegroundColor Cyan
    dotnet publish src/KyChi/KyChi.csproj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $scPublishDir `
        --nologo

    Write-Host "==> Publishing lightweight framework-dependent (.NET 8) build..." -ForegroundColor Cyan
    dotnet publish src/KyChi/KyChi.csproj `
        -c Release `
        -r win-x64 `
        --self-contained false `
        -p:Version=$Version `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $fdPublishDir `
        --nologo

    # Locate Inno Setup 6 Compiler (ISCC.exe)
    $isccCandidates = @(@(
        (Get-Command "ISCC.exe" -ErrorAction SilentlyContinue)?.Source,
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) })

    if (-not $isccCandidates) {
        throw "Inno Setup 6 (ISCC.exe) was not found. Install via: winget install JRSoftware.InnoSetup"
    }
    $iscc = $isccCandidates[0]

    Write-Host "==> Compiling Windows Setup Installer via Inno Setup 6 ($iscc)..." -ForegroundColor Cyan
    & $iscc `
        "/DAppVersion=$Version" `
        "/DPublishDir=$scPublishDir" `
        "/DOutputDir=$distDir" `
        (Join-Path $repoRoot "installer\KyChi.iss")

    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
    }

    $portableZip = Join-Path $distDir "KyChi-Portable-v$Version-win-x64.zip"
    $liteZip = Join-Path $distDir "KyChi-Lite-net8-v$Version-win-x64.zip"

    Write-Host "==> Creating Portable and Lite .zip packages..." -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $scPublishDir "*") -DestinationPath $portableZip -CompressionLevel Optimal
    Compress-Archive -Path (Join-Path $fdPublishDir "*") -DestinationPath $liteZip -CompressionLevel Optimal

    Write-Host "==> Generating SHA256SUMS.txt..." -ForegroundColor Cyan
    $sumLines = Get-ChildItem -Path $distDir -File |
        Where-Object { $_.Name -ne "SHA256SUMS.txt" } |
        Sort-Object Name |
        ForEach-Object {
            $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$hash  $($_.Name)"
        }
    $sumLines | Set-Content -Path (Join-Path $distDir "SHA256SUMS.txt") -Encoding UTF8

    Write-Host "`n==> Release artifacts ready in $distDir :" -ForegroundColor Green
    Get-ChildItem -Path $distDir | Select-Object Name, @{Name="SizeMB";Expression={[math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
}
finally {
    Pop-Location
}
