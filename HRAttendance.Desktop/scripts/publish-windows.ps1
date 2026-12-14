param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$CertPfxPath = "",
    [string]$CertPassword = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"
$projectDir = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $projectDir "publish\$Runtime"
$distDir = Join-Path $projectDir "dist"

New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

Write-Host "Publishing HRAttendance.Desktop ($Runtime)..."
dotnet publish "$projectDir\HRAttendance.Desktop.csproj" `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=false `
    -o $publishDir

$exePath = Join-Path $publishDir "HRAttendance.Desktop.exe"
if ($CertPfxPath -and (Test-Path $CertPfxPath)) {
    Write-Host "Signing $exePath with Authenticode certificate..."
    signtool sign /fd SHA256 /f $CertPfxPath /p $CertPassword /tr $TimestampUrl /td SHA256 $exePath
} else {
    Write-Warning "No CertPfxPath provided; executable left unsigned. Pass -CertPfxPath and -CertPassword to sign."
}

$iscc = Get-Command "iscc.exe" -ErrorAction SilentlyContinue
if ($iscc) {
    Write-Host "Building Windows installer with Inno Setup..."
    & $iscc.Source "/DPublishDir=$publishDir" "/DOutputDir=$distDir" "$PSScriptRoot\installer-windows.iss"
    $installerExe = Get-ChildItem $distDir -Filter "*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($installerExe -and $CertPfxPath -and (Test-Path $CertPfxPath)) {
        Write-Host "Signing installer $($installerExe.FullName)..."
        signtool sign /fd SHA256 /f $CertPfxPath /p $CertPassword /tr $TimestampUrl /td SHA256 $installerExe.FullName
    }
} else {
    Write-Host "Inno Setup (iscc.exe) not found; skipping .exe installer creation. Portable build ready at: $publishDir"
}
