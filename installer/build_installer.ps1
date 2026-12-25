$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $PSScriptRoot
$CsprojPath = Join-Path $RootDir "FbAutoPoster\FbAutoPoster.csproj"
$PublishDir = Join-Path $RootDir "dist\publish\win-x64"
$InstallerDir = Join-Path $RootDir "dist\installer"
$IssPath = Join-Path $PSScriptRoot "AutoPoster.iss"

Write-Host "=== DONG GOI PHAN MEM AUTO POSTER (SELF-CONTAINED .NET 8 WIN-X64) ===" -ForegroundColor Cyan

# 1. Don thu muc publish cu
if (Test-Path $PublishDir) {
    Remove-Item -Recurse -Force $PublishDir
}
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
New-Item -ItemType Directory -Force -Path $InstallerDir | Out-Null

# 2. Publish self-contained (.NET 8 + WPF + Playwright driver)
Write-Host "[1/3] Dang publish ban Self-Contained (.NET 8 win-x64)..." -ForegroundColor Yellow
dotnet publish $CsprojPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $PublishDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "[LOI] dotnet publish that bai." -ForegroundColor Red
    exit 1
}

# 3. Xoa du lieu ca nhan/debug neu vo tinh co trong thu muc publish
foreach ($skip in @("data", "fb_profile")) {
    $p = Join-Path $PublishDir $skip
    if (Test-Path $p) { Remove-Item -Recurse -Force $p }
}
Get-ChildItem -Path $PublishDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# 4. Tim Inno Setup 6/7 (ISCC.exe) de bien dich file cai dat Setup.exe
Write-Host "[2/3] Dang tim Inno Setup Compiler (ISCC.exe)..." -ForegroundColor Yellow
$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)

$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}

if (-not $iscc) {
    Write-Host "[CANH BAO] Chua cai dat Inno Setup 6/7 (ISCC.exe)." -ForegroundColor Yellow
    Write-Host "Ban da duoc publish san (dong goi .NET 8) tai: $PublishDir" -ForegroundColor Green
    Write-Host "De tao file Setup.exe, cai Inno Setup 7 (https://jrsoftware.org/isdl.php) roi chay lai script nay." -ForegroundColor Yellow
    exit 2
}

Write-Host "[3/3] Dang nen va tao bo cai dat AutoPoster_Setup_v1.0.0.exe..." -ForegroundColor Yellow
& $iscc $IssPath
if ($LASTEXITCODE -ne 0) {
    Write-Host "[LOI] Bien dich Inno Setup that bai." -ForegroundColor Red
    exit 1
}

$setupExe = Get-ChildItem -Path $InstallerDir -Filter "AutoPoster_Setup_*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$sizeMb = [Math]::Round($setupExe.Length / 1MB, 2)
Write-Host "`n=== HOAN TAT DONG GOI CAI DAT ===" -ForegroundColor Green
Write-Host "File cai dat: $($setupExe.FullName) ($sizeMb MB)" -ForegroundColor Cyan
Write-Host "Ban Self-Contained (khong can cai .NET tren may dich): $PublishDir" -ForegroundColor Gray
