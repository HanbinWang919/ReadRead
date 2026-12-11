$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
if (-not $root) { $root = (Get-Location).Path }

if ($root -match '[^\x00-\x7F]') {
    Write-Warning "Current folder path contains non-ASCII characters: $root"
    Write-Warning "Microsoft embedded voices require a pure ASCII path (e.g. D:\Software\ReadRead)."
}

$dlDir = Join-Path $root 'downloads'
$adapterDir = Join-Path $root 'adapter'
$xiaoxiaoDir = Join-Path $root 'voices\Xiaoxiao'
$yunxiDir = Join-Path $root 'voices\Yunxi'

New-Item -ItemType Directory -Force -Path $dlDir | Out-Null

$adapterZip = Join-Path $dlDir 'NaturalVoiceSAPIAdapter.zip'
$xiaoxiaoMsix = Join-Path $dlDir 'Xiaoxiao.msix'
$yunxiMsix = Join-Path $dlDir 'Yunxi.msix'

Write-Host "[1/3] Downloading NaturalVoiceSAPIAdapter v0.2.11..."
& curl.exe -fL -o $adapterZip "https://github.com/gexgd0419/NaturalVoiceSAPIAdapter/releases/download/v0.2.11/NaturalVoiceSAPIAdapter_v0.2.11_x86_x64.zip"
if ($LASTEXITCODE -ne 0) { throw "Failed to download NaturalVoiceSAPIAdapter" }
Remove-Item -Recurse -Force $adapterDir -ErrorAction SilentlyContinue
Expand-Archive -Force -Path $adapterZip -DestinationPath $adapterDir

Write-Host "[2/3] Downloading Microsoft Xiaoxiao offline Chinese voice (~54MB)..."
& curl.exe -fL -o $xiaoxiaoMsix "https://dl.nvdacn.com/NVDA-Addons/TTS/NaturalVoices/MicrosoftWindows.Voice.zh-CN.Xiaoxiao.1_1.0.9.0_x64__cw5n1h2txyewy.Msix"
if ($LASTEXITCODE -ne 0) { throw "Failed to download Xiaoxiao voice" }
Remove-Item -Recurse -Force $xiaoxiaoDir -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $xiaoxiaoDir) | Out-Null
[System.IO.Compression.ZipFile]::ExtractToDirectory($xiaoxiaoMsix, $xiaoxiaoDir)

Write-Host "[3/3] Downloading Microsoft Yunxi offline Chinese voice (~60MB)..."
& curl.exe -fL -o $yunxiMsix "https://dl.nvdacn.com/NVDA-Addons/TTS/NaturalVoices/MicrosoftWindows.Voice.zh-CN.Yunxi.1_1.0.4.0_x64__cw5n1h2txyewy.Msix"
if ($LASTEXITCODE -ne 0) { throw "Failed to download Yunxi voice" }
Remove-Item -Recurse -Force $yunxiDir -ErrorAction SilentlyContinue
[System.IO.Compression.ZipFile]::ExtractToDirectory($yunxiMsix, $yunxiDir)

Remove-Item -Recurse -Force $dlDir -ErrorAction SilentlyContinue
Write-Host ""
Write-Host "Done! Offline Xiaoxiao and Yunxi voices are ready. Launch ReadRead.exe to use them offline."
