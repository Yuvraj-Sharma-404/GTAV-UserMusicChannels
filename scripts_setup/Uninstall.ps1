$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "Common.ps1")

if (Get-Process -Name "GTA5*" -ErrorAction SilentlyContinue) {
    throw "GTA V appears to be running. Close the game before uninstalling."
}

$found = @(Find-GtaInstallCandidates)
$gameDir = $null
foreach ($c in $found) {
    if (Test-Path -LiteralPath (Get-ManifestPath -GameDir $c.Path)) {
        $gameDir = $c.Path
        break
    }
}
if (-not $gameDir -and $found.Count -eq 1) {
    $gameDir = $found[0].Path
}
if (-not $gameDir) {
    $gameDir = Select-FolderDialog -Description "Select GTA V Install Folder to Uninstall Mod From"
    if (-not $gameDir) { throw "Uninstall cancelled." }
}

$manifestPath = Get-ManifestPath -GameDir $gameDir
if (Test-Path -LiteralPath $manifestPath) {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    foreach ($rel in $manifest.added_files) {
        $full = Join-Path $gameDir $rel
        if (Test-Path -LiteralPath $full) {
            Remove-Item -LiteralPath $full -Force
            Write-Host "Removed: $rel"
        }
    }
    if ($manifest.backups) {
        $manifest.backups.PSObject.Properties | ForEach-Object {
            $dst = Join-Path $gameDir $_.Name
            $bak = $_.Value
            if (Test-Path -LiteralPath $bak) {
                Copy-Item -LiteralPath $bak -Destination $dst -Force
                Write-Host "Restored backup: $($_.Name)"
            }
        }
    }
    if ($manifest.optional_tools_dir -and (Test-Path -LiteralPath $manifest.optional_tools_dir)) {
        foreach ($helper in @("normalize_new_tracks.py", "Normalize_New_Songs.bat", "normalized_tracks.json")) {
            $hp = Join-Path $manifest.optional_tools_dir $helper
            if (Test-Path -LiteralPath $hp) {
                Remove-Item -LiteralPath $hp -Force
                Write-Host "Removed helper: $helper"
            }
        }
    }
    Remove-Item -LiteralPath $manifestPath -Force
} else {
    foreach ($rel in @("scripts\UserMusicEveryChannel.dll", "scripts\UserMusicEveryChannel.ini", "scripts\UserMusicChannels.ini")) {
        $full = Join-Path $gameDir $rel
        if (Test-Path -LiteralPath $full) {
            Remove-Item -LiteralPath $full -Force
            Write-Host "Removed: $rel"
        }
    }
}

$bakDir = Join-Path $gameDir "UserMusicEveryChannel_backups"
if (Test-Path -LiteralPath $bakDir) {
    Remove-Item -LiteralPath $bakDir -Recurse -Force
}

$scriptsDir = Join-Path $gameDir "scripts"
if ((Test-Path -LiteralPath $scriptsDir) -and ((Get-ChildItem -LiteralPath $scriptsDir -Force).Count -eq 0)) {
    Remove-Item -LiteralPath $scriptsDir -Force
    Write-Host "Removed empty scripts directory."
}

Write-Host "[OK] Mod removed from $gameDir. Your User Music audio files were kept untouched." -ForegroundColor Green
