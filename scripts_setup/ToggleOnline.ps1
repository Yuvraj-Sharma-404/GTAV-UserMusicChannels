$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "Common.ps1")

if (Get-Process -Name "GTA5*" -ErrorAction SilentlyContinue) {
    throw "Close GTA V before switching between Singleplayer Modded and GTA Online mode."
}

$found = @(Find-GtaInstallCandidates)
$gameDir = if ($found.Count -ge 1) { $found[0].Path } else { Select-FolderDialog -Description "Select GTA V Install Folder" }
if (-not $gameDir) { throw "Cancelled." }

$dinputOn = Join-Path $gameDir "dinput8.dll"
$dinputOff = Join-Path $gameDir "dinput8.dll.disabled"
$argsOn = Join-Path $gameDir "args.txt"
$argsOff = Join-Path $gameDir "args.txt.disabled"

if (Test-Path -LiteralPath $dinputOn) {
    Move-Item -LiteralPath $dinputOn -Destination $dinputOff -Force
    if (Test-Path -LiteralPath $argsOn) {
        Move-Item -LiteralPath $argsOn -Destination $argsOff -Force
    }
    Write-Host "[ONLINE SAFE MODE ENABLED] Mod loader disabled (dinput8.dll.disabled). BattlEye & GTA Online can run cleanly." -ForegroundColor Green
} elseif (Test-Path -LiteralPath $dinputOff) {
    Move-Item -LiteralPath $dinputOff -Destination $dinputOn -Force
    if (Test-Path -LiteralPath $argsOff) {
        Move-Item -LiteralPath $argsOff -Destination $argsOn -Force
    }
    Write-Host "[SINGLEPLAYER MOD MODE ENABLED] Mod loader enabled for Story Mode custom radio channels." -ForegroundColor Cyan
} else {
    Write-Host "Neither dinput8.dll nor dinput8.dll.disabled was found in $gameDir." -ForegroundColor Yellow
}
