Set-StrictMode -Version Latest

function Get-RepoRoot {
    return (Split-Path -Parent $PSScriptRoot)
}

function Find-GtaInstallCandidates {
    $candidates = New-Object System.Collections.Generic.List[string]
    $regPaths = @(
        "HKLM:\SOFTWARE\WOW6432Node\Rockstar Games\Grand Theft Auto V",
        "HKLM:\SOFTWARE\WOW6432Node\Rockstar Games\GTAV Enhanced",
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 271590",
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 3240220",
        "HKCU:\SOFTWARE\Valve\Steam"
    )
    foreach ($rp in $regPaths) {
        if (Test-Path -LiteralPath $rp) {
            try {
                $props = Get-ItemProperty -LiteralPath $rp -ErrorAction SilentlyContinue
                foreach ($key in @("InstallFolder", "InstallLocation", "SteamPath")) {
                    $val = $props.$key
                    if ($val -and ($key -eq "SteamPath")) {
                        $val = Join-Path $val "steamapps\common\Grand Theft Auto V"
                    }
                    if ($val -and (Test-Path -LiteralPath $val) -and (-not $candidates.Contains($val))) {
                        $candidates.Add($val)
                    }
                }
            } catch {}
        }
    }

    $common = @(
        "$env:ProgramFiles\Rockstar Games\Grand Theft Auto V",
        "$env:ProgramFiles\Rockstar Games\GTAV Enhanced",
        "${env:ProgramFiles(x86)}\Steam\steamapps\common\Grand Theft Auto V",
        "${env:ProgramFiles(x86)}\Steam\steamapps\common\Grand Theft Auto V Enhanced",
        "$env:ProgramFiles\Epic Games\GTAV",
        "$env:ProgramFiles\Epic Games\GTAVEnhanced",
        (Join-Path $env:USERPROFILE "Documents\games\Grand Theft Auto V"),
        "D:\Games\Grand Theft Auto V",
        "E:\Games\Grand Theft Auto V"
    )
    foreach ($dir in $common) {
        if ((Test-Path -LiteralPath $dir) -and (-not $candidates.Contains($dir))) {
            $candidates.Add($dir)
        }
    }

    $valid = @()
    foreach ($dir in $candidates) {
        $legacyExe = Join-Path $dir "GTA5.exe"
        $enhExe = Join-Path $dir "GTA5_Enhanced.exe"
        if ((Test-Path -LiteralPath $legacyExe) -or (Test-Path -LiteralPath $enhExe)) {
            $edition = if (Test-Path -LiteralPath $enhExe) { "Enhanced" } else { "Legacy" }
            $valid += [PSCustomObject]@{ Path = $dir; Edition = $edition }
        }
    }
    return $valid
}

function Select-FolderDialog {
    param([string]$Description, [string]$InitialPath = "")
    Add-Type -AssemblyName System.Windows.Forms
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = $Description
    if ($InitialPath -and (Test-Path -LiteralPath $InitialPath)) {
        $dlg.SelectedPath = $InitialPath
    }
    $dlg.ShowNewFolderButton = $true
    $res = $dlg.ShowDialog()
    if ($res -eq [System.Windows.Forms.DialogResult]::OK) {
        return $dlg.SelectedPath
    }
    return $null
}

function Select-FileDialog {
    param([string]$Title, [string]$Filter = "Zip Files (*.zip)|*.zip", [string]$InitialDir = "")
    Add-Type -AssemblyName System.Windows.Forms
    $dlg = New-Object System.Windows.Forms.OpenFileDialog
    $dlg.Title = $Title
    $dlg.Filter = $Filter
    if ($InitialDir -and (Test-Path -LiteralPath $InitialDir)) {
        $dlg.InitialDirectory = $InitialDir
    }
    $res = $dlg.ShowDialog()
    if ($res -eq [System.Windows.Forms.DialogResult]::OK) {
        return $dlg.FileName
    }
    return $null
}

function Get-ManifestPath {
    param([string]$GameDir)
    return (Join-Path $GameDir "UserMusicEveryChannel_manifest.json")
}

function Set-IniKeyValue {
    param([string]$IniPath, [string]$Key, [string]$Value)
    $lines = if (Test-Path -LiteralPath $IniPath) { [System.Collections.Generic.List[string]](Get-Content -LiteralPath $IniPath) } else { New-Object System.Collections.Generic.List[string] }
    if ($lines.Count -eq 0) { $lines.Add("[Settings]") }
    $found = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $t = $lines[$i].Trim()
        if ($t -match ("^" + [regex]::Escape($Key) + "\s*=")) {
            $lines[$i] = "$Key=$Value"
            $found = $true
            break
        }
    }
    if (-not $found) {
        $lines.Add("$Key=$Value")
    }
    [System.IO.File]::WriteAllLines($IniPath, $lines, [System.Text.UTF8Encoding]::new($false))
}

function Get-PythonwPath {
    $localPy = Join-Path $env:LOCALAPPDATA "Programs\Python"
    foreach ($ver in @("Python313", "Python312", "Python311", "Python310")) {
        $cand = Join-Path $localPy "$ver\pythonw.exe"
        if (Test-Path -LiteralPath $cand) { return $cand }
    }
    $cmd = Get-Command "pythonw.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Seed-NormalizedTracksJson {
    param([string]$MusicDir, [string]$JsonPath)
    $exts = @(".mp3", ".m4a", ".aac", ".wma", ".wav")
    $map = [ordered]@{}
    if (Test-Path -LiteralPath $MusicDir) {
        $epoch = [DateTime]::new(1970, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
        Get-ChildItem -LiteralPath $MusicDir -Recurse -File | Sort-Object FullName | ForEach-Object {
            if ($exts -contains $_.Extension.ToLowerInvariant()) {
                $rel = $_.FullName.Substring($MusicDir.Length).TrimStart('\', '/').Replace('\', '/')
                $mtimeNs = ([long]($_.LastWriteTimeUtc - $epoch).Ticks) * 100L
                $map[$rel] = [ordered]@{
                    size = $_.Length
                    mtime_ns = $mtimeNs
                }
            }
        }
    }
    $json = $map | ConvertTo-Json -Depth 3
    if (-not $json) { $json = "{}" }
    [System.IO.File]::WriteAllText($JsonPath, $json, [System.Text.UTF8Encoding]::new($false))
    return $map.Count
}
