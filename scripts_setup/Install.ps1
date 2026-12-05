$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "Common.ps1")

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Expand-ZipOverwrite {
    param([string]$ZipPath, [string]$DestDir)
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $zip.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) {
                $dirPath = Join-Path $DestDir $entry.FullName
                if (-not (Test-Path -LiteralPath $dirPath)) {
                    New-Item -ItemType Directory -Path $dirPath -Force | Out-Null
                }
                continue
            }
            $outPath = Join-Path $DestDir $entry.FullName
            $parent = Split-Path -Parent $outPath
            if (-not (Test-Path -LiteralPath $parent)) {
                New-Item -ItemType Directory -Path $parent -Force | Out-Null
            }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $outPath, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

function Prompt-Choice {
    param([string]$Question, [string]$Default = "Y")
    $hint = if ($Default -eq "Y") { "[Y/n]" } else { "[y/N]" }
    $ans = Read-Host "$Question $hint"
    if ([string]::IsNullOrWhiteSpace($ans)) { return ($Default -eq "Y") }
    return ($ans.Trim().ToUpperInvariant().StartsWith("Y"))
}

function Safe-UnblockPath {
    param([string]$TargetPath)
    if (Test-Path -LiteralPath $TargetPath) {
        if ((Get-Item -LiteralPath $TargetPath) -is [System.IO.DirectoryInfo]) {
            Get-ChildItem -LiteralPath $TargetPath -Recurse -File -ErrorAction SilentlyContinue |
                ForEach-Object { Unblock-File -LiteralPath $_.FullName -ErrorAction SilentlyContinue }
        } else {
            Unblock-File -LiteralPath $TargetPath -ErrorAction SilentlyContinue
        }
    }
}

$repoRoot = Get-RepoRoot
Safe-UnblockPath -TargetPath $repoRoot
$downloadsDir = Join-Path $env:USERPROFILE "Downloads"

if (Get-Process -Name "GTA5*" -ErrorAction SilentlyContinue) {
    throw "GTA V appears to be running. Close GTA V before running the installer so DLLs are not locked."
}

Write-Host "===========================================================" -ForegroundColor Cyan
Write-Host "  GTA V Multi-Channel User Music Installer" -ForegroundColor Cyan
Write-Host "===========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Detect GTA V Game Directory
$foundList = @(Find-GtaInstallCandidates)
$gameDir = $null
$edition = "Legacy"

if ($foundList.Count -eq 1) {
    $cand = $foundList[0]
    Write-Host "Detected GTA V ($($cand.Edition)): $($cand.Path)" -ForegroundColor Green
    if (Prompt-Choice "Use this GTA V folder?" "Y") {
        $gameDir = $cand.Path
        $edition = $cand.Edition
    }
} elseif ($foundList.Count -gt 1) {
    Write-Host "Detected multiple GTA V installations:" -ForegroundColor Green
    for ($i = 0; $i -lt $foundList.Count; $i++) {
        Write-Host "  [$($i+1)] ($($foundList[$i].Edition)) $($foundList[$i].Path)"
    }
    Write-Host "  [0] Browse manually"
    $pick = Read-Host "Select number [1]"
    if ([string]::IsNullOrWhiteSpace($pick)) { $pick = "1" }
    $idx = 0
    if ([int]::TryParse($pick, [ref]$idx) -and $idx -ge 1 -and $idx -le $foundList.Count) {
        $gameDir = $foundList[$idx - 1].Path
        $edition = $foundList[$idx - 1].Edition
    }
}

if (-not $gameDir) {
    Write-Host "Please select your GTA V game folder (containing GTA5.exe or GTA5_Enhanced.exe)..."
    $gameDir = Select-FolderDialog -Description "Select GTA V Install Folder" -InitialPath $env:ProgramFiles
    if (-not $gameDir) { throw "Installation cancelled: no GTA V folder selected." }
    if (Test-Path -LiteralPath (Join-Path $gameDir "GTA5_Enhanced.exe")) {
        $edition = "Enhanced"
    } elseif (Test-Path -LiteralPath (Join-Path $gameDir "GTA5.exe")) {
        $edition = "Legacy"
    } else {
        throw "Could not find GTA5.exe or GTA5_Enhanced.exe in $gameDir"
    }
}

if ($edition -eq "Enhanced") {
    Write-Host "[INFO] Selected GTA V Enhanced (experimental: requires ScriptHookV Enhanced + SHVDNE)." -ForegroundColor Yellow
} else {
    Write-Host "[OK] Selected GTA V Legacy (verified)." -ForegroundColor Green
}

$manifestPath = Get-ManifestPath -GameDir $gameDir
$manifest = [ordered]@{
    installed_utc = (Get-Date).ToUniversalTime().ToString("o")
    edition = $edition
    game_dir = $gameDir
    added_files = New-Object System.Collections.Generic.List[string]
    backups = [ordered]@{}
    music_dir = ""
    optional_tools_dir = ""
}
if (Test-Path -LiteralPath $manifestPath) {
    try {
        $oldM = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        foreach ($af in $oldM.added_files) {
            if (-not $manifest.added_files.Contains($af)) { $manifest.added_files.Add($af) }
        }
        if ($oldM.backups) {
            $oldM.backups.PSObject.Properties | ForEach-Object { $manifest.backups[$_.Name] = $_.Value }
        }
    } catch {}
}

function Register-AddedFile {
    param([string]$FullPath)
    $rel = $FullPath.Substring($gameDir.Length).TrimStart('\', '/')
    if (-not $manifest.added_files.Contains($rel)) {
        $manifest.added_files.Add($rel)
    }
}

function Backup-IfExistsOnce {
    param([string]$FullPath, [string]$BackupDir)
    $rel = $FullPath.Substring($gameDir.Length).TrimStart('\', '/')
    if ((Test-Path -LiteralPath $FullPath) -and (-not $manifest.added_files.Contains($rel)) -and (-not $manifest.backups.Contains($rel))) {
        New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
        $bakName = ($rel -replace '[\\/:*?"<>|]', '_') + ".bak"
        $bakFull = Join-Path $BackupDir $bakName
        Copy-Item -LiteralPath $FullPath -Destination $bakFull -Force
        $manifest.backups[$rel] = $bakFull
    }
}

$backupStore = Join-Path $gameDir "UserMusicEveryChannel_backups"

function Install-FilesFromZip {
    param([string]$ZipPath, [string[]]$FileNames)
    $tmpExt = Join-Path $env:TEMP ("mod_ext_" + [guid]::NewGuid().ToString("N"))
    try {
        Expand-ZipOverwrite -ZipPath $ZipPath -DestDir $tmpExt
        foreach ($fName in $FileNames) {
            $found = Get-ChildItem -LiteralPath $tmpExt -Filter $fName -Recurse | Select-Object -First 1
            if ($found) {
                $dst = Join-Path $gameDir $fName
                Backup-IfExistsOnce -FullPath $dst -BackupDir $backupStore
                Copy-Item -LiteralPath $found.FullName -Destination $dst -Force
                Safe-UnblockPath -TargetPath $dst
                Register-AddedFile -FullPath $dst
                Write-Host "  Installed $fName" -ForegroundColor Green
            }
        }
    } finally {
        Remove-Item -LiteralPath $tmpExt -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 2. Check / Helper Setup for ScriptHookV + ScriptHookVDotNet
$hasShv = (Test-Path -LiteralPath (Join-Path $gameDir "ScriptHookV.dll")) -and (Test-Path -LiteralPath (Join-Path $gameDir "dinput8.dll"))
if (-not $hasShv) {
    Write-Host ""
    Write-Host "[MISSING] ScriptHookV (ScriptHookV.dll + dinput8.dll) not found in $gameDir." -ForegroundColor Yellow
    if (Prompt-Choice "Open ScriptHookV download page and auto-install from your Downloads zip?" "Y") {
        Start-Process "http://www.dev-c.com/gtav/scripthookv/"
        Write-Host "Download the ScriptHookV zip in your browser into Downloads, then press Enter (or type path to zip)."
        $zipInput = Read-Host "Press Enter to scan Downloads (or paste zip path / 'skip')"
        if ($zipInput -ne "skip") {
            $shvZip = $null
            if (-not [string]::IsNullOrWhiteSpace($zipInput) -and (Test-Path -LiteralPath $zipInput.Trim('"'))) {
                $shvZip = $zipInput.Trim('"')
            } else {
                $shvZip = Get-ChildItem -LiteralPath $downloadsDir -Filter "*ScriptHookV*.zip" -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -notlike "*DotNet*" } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
            }
            if ($shvZip) {
                Install-FilesFromZip -ZipPath $shvZip -FileNames @("ScriptHookV.dll", "dinput8.dll")
            } else {
                Write-Host "  No ScriptHookV zip found yet; install ScriptHookV.dll + dinput8.dll manually before launching GTA V." -ForegroundColor Yellow
            }
        }
    }
}

$shvdnFiles = @("ScriptHookVDotNet-Loader.asi", "ScriptHookVDotNet.dll", "ScriptHookVDotNet2.dll", "ScriptHookVDotNet3.dll", "ScriptHookVDotNet.ini")
$hasShvdn = (Test-Path -LiteralPath (Join-Path $gameDir "ScriptHookVDotNet-Loader.asi")) -and (Test-Path -LiteralPath (Join-Path $gameDir "ScriptHookVDotNet3.dll"))
if (-not $hasShvdn) {
    Write-Host ""
    if ($edition -eq "Enhanced") {
        Write-Host "[MISSING] ScriptHookVDotNet Enhanced (SHVDNE) required for GTA V Enhanced." -ForegroundColor Yellow
        if (Prompt-Choice "Open SHVDNE GitHub Releases in browser and scan Downloads for the zip?" "Y") {
            Start-Process "https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases"
            Read-Host "Download SHVDNE zip into Downloads, then press Enter to continue"
            $shvdneZip = Get-ChildItem -LiteralPath $downloadsDir -Filter "*SHVDN*.zip" -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
            if (-not $shvdneZip) {
                $shvdneZip = Get-ChildItem -LiteralPath $downloadsDir -Filter "*DotNet*.zip" -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
            }
            if ($shvdneZip) {
                Install-FilesFromZip -ZipPath $shvdneZip -FileNames $shvdnFiles
            }
        }
    } else {
        Write-Host "[MISSING] ScriptHookVDotNet Nightly v3.7.0+ not found in $gameDir." -ForegroundColor Yellow
        if (Prompt-Choice "Auto-download latest ScriptHookVDotNet Nightly from GitHub Releases?" "Y") {
            try {
                [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
                $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/scripthookvdotnet/scripthookvdotnet-nightly/releases?per_page=1" -Headers @{ "User-Agent" = "GTAV-UserMusicChannels-Installer" } | Select-Object -First 1
                $asset = $rel.assets | Where-Object { $_.name -like "*.zip" } | Select-Object -First 1
                if ($asset) {
                    $dlPath = Join-Path $env:TEMP $asset.name
                    Write-Host "  Downloading $($asset.name)..."
                    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $dlPath -UseBasicParsing
                    Install-FilesFromZip -ZipPath $dlPath -FileNames $shvdnFiles
                    Remove-Item -LiteralPath $dlPath -Force -ErrorAction SilentlyContinue
                    Write-Host "  Installed ScriptHookVDotNet ($($rel.tag_name))." -ForegroundColor Green
                }
            } catch {
                Write-Host "  Auto-download failed ($($_.Exception.Message)). Download manually from github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases." -ForegroundColor Yellow
            }
        }
    }
}

# Ensure ScriptHookVDotNet.ini has ScriptsLocation="scripts" & AutoLoadScripts=true
$shvdnIni = Join-Path $gameDir "ScriptHookVDotNet.ini"
if (Test-Path -LiteralPath $shvdnIni) {
    Backup-IfExistsOnce -FullPath $shvdnIni -BackupDir $backupStore
    Set-IniKeyValue -IniPath $shvdnIni -Key "ScriptsLocation" -Value '"scripts"'
    Set-IniKeyValue -IniPath $shvdnIni -Key "AutoLoadScripts" -Value "true"
}

# 3. BattlEye Disable for Offline / Story Mode Only
$argsPath = Join-Path $gameDir "args.txt"
if (Prompt-Choice "Configure args.txt (-nobattleye -noBE) for Offline Story Mode? (Do not launch GTA Online while active)" "Y") {
    Backup-IfExistsOnce -FullPath $argsPath -BackupDir $backupStore
    $existingArgs = if (Test-Path -LiteralPath $argsPath) { (Get-Content -LiteralPath $argsPath -Raw).Trim() } else { "" }
    $tokens = New-Object System.Collections.Generic.List[string]
    if ($existingArgs) {
        foreach ($t in ($existingArgs -split '\s+')) { if ($t) { $tokens.Add($t) } }
    }
    if (-not ($tokens -contains "-nobattleye")) { $tokens.Add("-nobattleye") }
    if (-not ($tokens -contains "-noBE")) { $tokens.Add("-noBE") }
    [System.IO.File]::WriteAllText($argsPath, ($tokens -join " "), [System.Text.UTF8Encoding]::new($false))
    if (-not $manifest.backups.Contains("args.txt")) { Register-AddedFile -FullPath $argsPath }
}

# 4. Choose Music Pack / Preset & Destination Folder
$docsDir = [Environment]::GetFolderPath("MyDocuments")
$rstarSub = if (($edition -eq "Enhanced") -and (Test-Path -LiteralPath (Join-Path $docsDir "Rockstar Games\GTAV Enhanced"))) {
    "Rockstar Games\GTAV Enhanced"
} else {
    "Rockstar Games\GTA V"
}
$defaultRstarDir = Join-Path $docsDir $rstarSub
$defaultMusicDir = Join-Path $defaultRstarDir "User Music"

Write-Host ""
Write-Host "Where should your custom radio songs live?" -ForegroundColor Cyan
Write-Host "  [1] Default folder: $defaultMusicDir"
Write-Host "  [2] Custom folder (recommended if OneDrive syncs Documents or C: is low on space)"
$locChoice = Read-Host "Select [1]"
$useCustomMusicFolder = ($locChoice -eq "2")
$musicDir = $defaultMusicDir
if ($useCustomMusicFolder) {
    $pickedMusic = Select-FolderDialog -Description "Select Folder for GTA V User Music" -InitialPath $defaultMusicDir
    if ($pickedMusic) { $musicDir = $pickedMusic }
}
New-Item -ItemType Directory -Path $musicDir -Force | Out-Null
$manifest.music_dir = $musicDir

# Look for optional UserMusicPack.zip
$packZip = $null
foreach ($probeDir in @($repoRoot, $downloadsDir)) {
    if (Test-Path -LiteralPath (Join-Path $probeDir "UserMusicPack.zip")) {
        $packZip = Join-Path $probeDir "UserMusicPack.zip"
        break
    }
}

Write-Host ""
if ($packZip) {
    Write-Host "Found curated music pack: $packZip" -ForegroundColor Green
    Write-Host "  [1] Install curated 21-slot Music Pack (extracts ready-to-play 12 channel folders)"
    Write-Host "  [2] Skip pack and use my own music files (choose preset folders)"
    $mpChoice = Read-Host "Select [1]"
    if ([string]::IsNullOrWhiteSpace($mpChoice) -or $mpChoice -eq "1") {
        Write-Host "Extracting $packZip to $musicDir (this may take a moment)..." -ForegroundColor Cyan
        Expand-ZipOverwrite -ZipPath $packZip -DestDir $musicDir
        Write-Host "  [OK] Music pack extracted." -ForegroundColor Green
    } else {
        $packZip = $null
    }
} else {
    Write-Host "Optional: Do you have UserMusicPack.zip downloaded separately?"
    Write-Host "  [1] No - create empty channel folders for my own music"
    Write-Host "  [2] Yes - browse to UserMusicPack.zip"
    $mpChoice = Read-Host "Select [1]"
    if ($mpChoice -eq "2") {
        $browsed = Select-FileDialog -Title "Select UserMusicPack.zip" -InitialDir $downloadsDir
        if ($browsed -and (Test-Path -LiteralPath $browsed)) {
            $packZip = $browsed
            Write-Host "Extracting $packZip to $musicDir..." -ForegroundColor Cyan
            Expand-ZipOverwrite -ZipPath $packZip -DestDir $musicDir
            Write-Host "  [OK] Music pack extracted." -ForegroundColor Green
        }
    }
}

# Pick channel preset
$chosenChannelsIni = Join-Path $repoRoot "mod\scripts\UserMusicChannels.ini"
if (-not $packZip) {
    Write-Host ""
    Write-Host "Choose your Radio Wheel channel preset:" -ForegroundColor Cyan
    Write-Host "  [1] 21-Slot Multi-Language Preset (12 folders: Haryanvi/Punjabi/Hindi/English/Russian/Podcast)"
    Write-Host "  [2] Starter 4-Folder Preset (01_HipHop, 02_Party, 03_Chill, 04_Podcast)"
    Write-Host "  [3] All-In-One Preset (every station shuffles everything in User Music)"
    $pChoice = Read-Host "Select [2]"
    if ($pChoice -eq "1") {
        $chosenChannelsIni = Join-Path $repoRoot "mod\scripts\UserMusicChannels.ini"
    } elseif ($pChoice -eq "3") {
        $chosenChannelsIni = Join-Path $repoRoot "presets\UserMusicChannels.all-in-one.ini"
    } else {
        $chosenChannelsIni = Join-Path $repoRoot "presets\UserMusicChannels.starter.ini"
    }
}

# 5. Deploy Mod DLL + INIs into <GameDir>\scripts\
$scriptsDir = Join-Path $gameDir "scripts"
New-Item -ItemType Directory -Path $scriptsDir -Force | Out-Null

$dstDll = Join-Path $scriptsDir "UserMusicEveryChannel.dll"
$dstIni = Join-Path $scriptsDir "UserMusicEveryChannel.ini"
$dstChIni = Join-Path $scriptsDir "UserMusicChannels.ini"

foreach ($p in @($dstDll, $dstIni, $dstChIni)) { Backup-IfExistsOnce -FullPath $p -BackupDir $backupStore }
Copy-Item -LiteralPath (Join-Path $repoRoot "mod\scripts\UserMusicEveryChannel.dll") -Destination $dstDll -Force
Copy-Item -LiteralPath (Join-Path $repoRoot "mod\scripts\UserMusicEveryChannel.ini") -Destination $dstIni -Force
Copy-Item -LiteralPath $chosenChannelsIni -Destination $dstChIni -Force
Safe-UnblockPath -TargetPath $dstDll
foreach ($p in @($dstDll, $dstIni, $dstChIni)) { Register-AddedFile -FullPath $p }

if ($musicDir -ne $defaultMusicDir) {
    Set-IniKeyValue -IniPath $dstIni -Key "MusicFolder" -Value $musicDir
}

# Auto-create all channel folders defined in UserMusicChannels.ini
Get-Content -LiteralPath $dstChIni | ForEach-Object {
    $line = $_.Trim()
    if ($line -and (-not $line.StartsWith(";")) -and (-not $line.StartsWith("#")) -and (-not $line.StartsWith("["))) {
        $parts = ($line -split '=', 2)
        if ($parts.Count -eq 2) {
            $cols = $parts[1] -split '\|'
            if ($cols.Count -ge 3) {
                $folder = $cols[2].Trim()
                if ($folder -and $folder -ne "*") {
                    $target = if ([System.IO.Path]::IsPathRooted($folder)) { $folder } else { Join-Path $musicDir $folder }
                    if (-not (Test-Path -LiteralPath $target)) {
                        New-Item -ItemType Directory -Path $target -Force | Out-Null
                    }
                }
            }
        }
    }
}

# Seed normalized_tracks.json for pre-normalized pack so tracks aren't re-encoded unnecessarily
$toolsTargetDir = Split-Path -Parent $musicDir
$regJsonPath = Join-Path $toolsTargetDir "normalized_tracks.json"
if ($packZip) {
    $seeded = Seed-NormalizedTracksJson -MusicDir $musicDir -JsonPath $regJsonPath
    Write-Host "  [OK] Pre-seeded $seeded pack tracks in $regJsonPath." -ForegroundColor Green
}

# 6. Optional Auto-Normalizer Setup
Write-Host ""
$pyw = Get-PythonwPath
$hasFfmpegCmd = $null -ne (Get-Command "ffmpeg.exe" -ErrorAction SilentlyContinue)
$hasImgFf = $false
if ($pyw) {
    $pyExe = Join-Path (Split-Path -Parent $pyw) "python.exe"
    if (Test-Path -LiteralPath $pyExe) {
        try {
            & $pyExe -c "import imageio_ffmpeg" 2>$null
            if ($LASTEXITCODE -eq 0) { $hasImgFf = $true }
        } catch {}
    }
}

$enableNorm = $false
if ($pyw -and ($hasFfmpegCmd -or $hasImgFf)) {
    Write-Host "Detected Python + FFmpeg. Automatic audio loudness normalization & English renaming is ready." -ForegroundColor Green
    $enableNorm = Prompt-Choice "Enable AutoNormalizeNew in UserMusicEveryChannel.ini?" "Y"
} else {
    Write-Host "Optional: Auto-normalization for future tracks needs Python 3 + FFmpeg (not required if using Music Pack)." -ForegroundColor DarkGray
    if (Prompt-Choice "Copy optional normalizer scripts anyway (stays disabled until Python + FFmpeg are installed)?" "N") {
        New-Item -ItemType Directory -Path $toolsTargetDir -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $repoRoot "optional\normalize_new_tracks.py") -Destination (Join-Path $toolsTargetDir "normalize_new_tracks.py") -Force
        Copy-Item -LiteralPath (Join-Path $repoRoot "optional\Normalize_New_Songs.bat") -Destination (Join-Path $toolsTargetDir "Normalize_New_Songs.bat") -Force
        $manifest.optional_tools_dir = $toolsTargetDir
    }
}

if ($enableNorm) {
    New-Item -ItemType Directory -Path $toolsTargetDir -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot "optional\normalize_new_tracks.py") -Destination (Join-Path $toolsTargetDir "normalize_new_tracks.py") -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "optional\Normalize_New_Songs.bat") -Destination (Join-Path $toolsTargetDir "Normalize_New_Songs.bat") -Force
    $manifest.optional_tools_dir = $toolsTargetDir
    Set-IniKeyValue -IniPath $dstIni -Key "AutoNormalizeNew" -Value "true"
} else {
    Set-IniKeyValue -IniPath $dstIni -Key "AutoNormalizeNew" -Value "false"
}

$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Host ""
Write-Host "===========================================================" -ForegroundColor Green
Write-Host "  INSTALLATION COMPLETE!" -ForegroundColor Green
Write-Host "===========================================================" -ForegroundColor Green
Write-Host "  Game Folder : $gameDir ($edition)"
Write-Host "  Music Folder: $musicDir"
Write-Host ""
Write-Host "  IMPORTANT ONE-TIME IN-GAME SETTING:" -ForegroundColor Yellow
Write-Host "  -> Open GTA V Story Mode -> Pause -> Settings -> Audio -> set Music Volume to 0" -ForegroundColor Yellow
Write-Host "     (Keeps vanilla radio silent while your custom channels play.)" -ForegroundColor Yellow
Write-Host ""
Write-Host "  IN-GAME CONTROLS:"
Write-Host "    Hold Q        : Switch channel on radio wheel"
Write-Host "    . / F10       : Next song on same channel"
Write-Host "    ,             : Previous song on same channel"
Write-Host "    [ / ]         : Volume down / up"
Write-Host "    F9            : Rescan songs & reload configs"

if (-not $packZip) {
    Start-Process "explorer.exe" "`"$musicDir`""
}
