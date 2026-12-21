<#
  Rabbit's Video Converter – release build
  ----------------------------------------
  Produces:
    artifacts\publish\RVC.exe              (self-contained, no .NET required)
    artifacts\publish\ffmpeg\ffmpeg.exe    (+ ffprobe.exe, license)
    artifacts\RVC-1.1.0-portable.zip
    artifacts\RVC-1.1.0-Setup.exe          (if Inno Setup 6.3+ is installed)

  Requirements:    .NET 8 SDK (winget install Microsoft.DotNet.SDK.8)
                   Inno Setup 6.3+ (winget install JRSoftware.InnoSetup) – installer only
  Usage:           powershell -ExecutionPolicy Bypass -File build.ps1 [-SkipTests] [-FfmpegZip <pfad>]
#>
param(
    [switch]$SkipTests,
    [string]$FfmpegZip = ""
)

$ErrorActionPreference = "Stop"
$Version = "1.1.0"
$Root = $PSScriptRoot
$Artifacts = Join-Path $Root "artifacts"
$Publish = Join-Path $Artifacts "publish"
$Cache = Join-Path $Root ".cache"

function Step($t) { Write-Host "`n==> $t" -ForegroundColor Magenta }

Step "Checking .NET SDK"
$sdk = (& dotnet --list-sdks 2>$null) | Where-Object { $_ -match '^(8|9|10)\.' }
if (-not $sdk) { throw ".NET 8 SDK not found. Install it: winget install Microsoft.DotNet.SDK.8" }
Write-Host ($sdk | Select-Object -First 1)

if (Test-Path $Publish) { Remove-Item $Publish -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Publish, $Cache | Out-Null

Step "Publishing RVC (Release, self-contained, single file)"
& dotnet publish (Join-Path $Root "src\RVC.App\RVC.App.csproj") -c Release -r win-x64 --self-contained true -o $Publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Step "Providing FFmpeg (BtbN, GPL, win64)"
if (-not $FfmpegZip) {
    $base = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest"
    $sumsFile = Join-Path $Cache "checksums.sha256"
    Invoke-WebRequest "$base/checksums.sha256" -OutFile $sumsFile -UseBasicParsing
    $sums = Get-Content $sumsFile | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    # newest stable release branch, static (non-shared) GPL build
    $entry = $sums | Where-Object { $_ -match '\s(ffmpeg-n(\d+)\.(\d+)-latest-win64-gpl-\d+\.\d+\.zip)$' } |
        Sort-Object { [int]([regex]::Match($_, 'ffmpeg-n(\d+)').Groups[1].Value) }, { [int]([regex]::Match($_, 'ffmpeg-n\d+\.(\d+)').Groups[1].Value) } |
        Select-Object -Last 1
    if (-not $entry) { throw "No matching FFmpeg release found." }
    $hash, $name = ($entry.Trim() -split '\s+')
    $FfmpegZip = Join-Path $Cache $name
    if (-not (Test-Path $FfmpegZip)) {
        Write-Host "Downloading $name …"
        Invoke-WebRequest "$base/$name" -OutFile $FfmpegZip -UseBasicParsing
    }
    $actual = (Get-FileHash $FfmpegZip -Algorithm SHA256).Hash.ToLower()
    if ($actual -ne $hash.ToLower()) { Remove-Item $FfmpegZip; throw "SHA256 of $name does not match – download discarded." }
    Write-Host "SHA256 ok ($name)"
}
$tmp = Join-Path $Cache "ffmpeg-extract"
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive $FfmpegZip -DestinationPath $tmp
$bin = Get-ChildItem $tmp -Recurse -Filter ffmpeg.exe | Select-Object -First 1
if (-not $bin) { throw "ffmpeg.exe not found in the archive" }
$ffDir = Join-Path $Publish "ffmpeg"
New-Item -ItemType Directory -Force -Path $ffDir | Out-Null
Copy-Item (Join-Path $bin.DirectoryName "ffmpeg.exe"), (Join-Path $bin.DirectoryName "ffprobe.exe") $ffDir
$lic = Get-ChildItem $tmp -Recurse -Filter "LICENSE*" | Select-Object -First 1
if ($lic) { Copy-Item $lic.FullName (Join-Path $ffDir "FFMPEG-LICENSE.txt") }
Copy-Item (Join-Path $Root "THIRD-PARTY-NOTICES.md"), (Join-Path $Root "LICENSE") $Publish
& (Join-Path $ffDir "ffmpeg.exe") -hide_banner -version | Select-Object -First 1 | Set-Content (Join-Path $ffDir "VERSION.txt")
Get-Content (Join-Path $ffDir "VERSION.txt")

if (-not $SkipTests) {
    Step "Tests (incl. VFR regression file 3440x1440, nominal 60, avg ~29.5 fps, 66 s)"
    $env:RVC_FFMPEG_DIR = $ffDir
    & dotnet run --project (Join-Path $Root "tests\RVC.Tests\RVC.Tests.csproj") -c Release -- --fast
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
    Remove-Item Env:\RVC_FFMPEG_DIR
}

Step "Portable ZIP"
$zip = Join-Path $Artifacts "RVC-$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $Publish "*") -DestinationPath $zip
Write-Host $zip

Step "Installer (Inno Setup)"
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$Publish" "/O$Artifacts" (Join-Path $Root "installer\RVC.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
    Write-Host (Join-Path $Artifacts "RVC-$Version-Setup.exe")
} else {
    Write-Warning "Inno Setup 6 not found – installer skipped. Install it: winget install JRSoftware.InnoSetup"
}

Step "Done"
Get-ChildItem $Artifacts -File | Format-Table Name, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
