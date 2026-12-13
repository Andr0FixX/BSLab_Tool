# ====================================================================
# BSLab Tool - Loader Extraction Script
# Ye script Tom King ki ZIP files ko extract karta hai aur FDL/Exploit files
# ko sahi folder structure mein copy karta hai (GitHub upload ke liye).
# ====================================================================

$SourcePath = "C:\Users\AndroFixX\Downloads\Tom King"
$DestPath   = "C:\BSLab_Tool\github_upload\loaders\spd"

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host " BSLab Loader Extractor" -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan

if (-not (Test-Path $SourcePath)) {
    Write-Host "[-] Source folder not found: $SourcePath" -ForegroundColor Red
    exit 1
}

if (-not (Test-Path $DestPath)) {
    New-Item -ItemType Directory -Path $DestPath -Force | Out-Null
}

# Ensure Temp folder
$TempExtract = Join-Path $env:TEMP "BSLab_Extract"
if (Test-Path $TempExtract) { Remove-Item $TempExtract -Recurse -Force }
New-Item -ItemType Directory -Path $TempExtract -Force | Out-Null

# Find all ZIP files
$Zips = Get-ChildItem -Path $SourcePath -Filter *.zip -File

Write-Host "[*] Found $($Zips.Count) ZIP files to process." -ForegroundColor Yellow

$TotalCopied = 0
$TotalSkipped = 0

foreach ($zip in $Zips) {
    $chipsetName = ($zip.BaseName -split '_')[0].ToLower()
    $deviceName  = $zip.BaseName
    
    Write-Host "`n[+] Processing: $($zip.Name)" -ForegroundColor Green
    Write-Host "    Chipset: $chipsetName | Device: $deviceName" -ForegroundColor DarkGray

    $extractDir = Join-Path $TempExtract $deviceName
    try {
        Expand-Archive -Path $zip.FullName -DestinationPath $extractDir -Force -ErrorAction Stop
    } catch {
        Write-Host "    [!] Failed to extract: $_" -ForegroundColor Red
        $TotalSkipped++
        continue
    }

    # Target folder: resources/loaders/spd/ums9230/Realme_Note_50_RMX3834/
    $targetDir = Join-Path $DestPath "$chipsetName\$deviceName"
    if (-not (Test-Path $targetDir)) {
        New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
    }

    # Look for required files
    $requiredFiles = @("fdl1-dl.bin", "fdl2-dl.bin", "custom_exec_no_verify_65015f08.bin")
    
    $foundCount = 0
    foreach ($req in $requiredFiles) {
        $foundFile = Get-ChildItem -Path $extractDir -Recurse -Filter $req -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($foundFile) {
            Copy-Item -Path $foundFile.FullName -Destination (Join-Path $targetDir $req) -Force
            Write-Host "      [OK] $req" -ForegroundColor Cyan
            $foundCount++
        } else {
            Write-Host "      [MISSING] $req" -ForegroundColor DarkYellow
        }
    }

    if ($foundCount -gt 0) {
        $TotalCopied++
    } else {
        Write-Host "      [!] No required files found in this ZIP." -ForegroundColor Red
        $TotalSkipped++
    }
}

# Clean temp
if (Test-Path $TempExtract) { Remove-Item $TempExtract -Recurse -Force }

Write-Host "`n==================================================" -ForegroundColor Cyan
Write-Host " EXTRACTION COMPLETE" -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan
Write-Host " Devices with extracted loaders: $TotalCopied" -ForegroundColor Green
Write-Host " Devices skipped (missing files): $TotalSkipped" -ForegroundColor Yellow
Write-Host " Output folder: $DestPath" -ForegroundColor Cyan
Write-Host "`nNext step: Upload the contents of '$DestPath' to your GitHub repo." -ForegroundColor Magenta
