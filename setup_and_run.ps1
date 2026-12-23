Write-Host "=== CAI DAT & CHAY FB AUTO POSTER (.NET 8 + PLAYWRIGHT) ===" -ForegroundColor Cyan

# 1. Kiem tra .NET SDK
$dotnetVersion = dotnet --version 2>$null
if (-not $dotnetVersion) {
    Write-Host "[LOI] Khong tim thay .NET SDK. Vui long cai dat .NET 8 SDK tai: https://dotnet.microsoft.com/download/dotnet/8.0" -ForegroundColor Red
    exit 1
}
Write-Host "Da phat hien .NET SDK: $dotnetVersion" -ForegroundColor Green

# 2. Restore & Build
Write-Host "Dang tai cac goi NuGet va build project..." -ForegroundColor Yellow
dotnet build FbAutoPoster\FbAutoPoster.csproj -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Host "[LOI] Build that bai." -ForegroundColor Red
    exit 1
}

# 3. Cai dat trinh duyet Playwright (Chromium)
$pwScript = "FbAutoPoster\bin\Release\net8.0-windows\playwright.ps1"
if (Test-Path $pwScript) {
    Write-Host "Dang cai dat Playwright Chromium driver..." -ForegroundColor Yellow
    pwsh $pwScript install chromium 2>$null
    if ($LASTEXITCODE -ne 0) {
        powershell -ExecutionPolicy Bypass -File $pwScript install chromium
    }
}

Write-Host "Hoan tat cai dat! Dang khoi chay ung dung..." -ForegroundColor Green
Start-Process "FbAutoPoster\bin\Release\net8.0-windows\FbAutoPoster.exe"
