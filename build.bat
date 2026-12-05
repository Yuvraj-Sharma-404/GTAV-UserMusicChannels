@echo off
setlocal enabledelayedexpansion
set "ROOT=%~dp0"
set "SRC=%ROOT%src\UserMusicEveryChannel.cs"
set "OUT=%ROOT%mod\scripts\UserMusicEveryChannel.dll"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] .NET Framework 4.x csc.exe not found.
    exit /b 1
)

set "SHVDN3=%~1"
if not "%SHVDN3%"=="" if exist "%SHVDN3%\ScriptHookVDotNet3.dll" set "SHVDN3=%SHVDN3%\ScriptHookVDotNet3.dll"
if "%SHVDN3%"=="" if exist "%ROOT%deps\ScriptHookVDotNet3.dll" set "SHVDN3=%ROOT%deps\ScriptHookVDotNet3.dll"
if "%SHVDN3%"=="" if defined GTAV_DIR if exist "%GTAV_DIR%\ScriptHookVDotNet3.dll" set "SHVDN3=%GTAV_DIR%\ScriptHookVDotNet3.dll"
if "%SHVDN3%"=="" (
    for %%D in (
        "%ProgramFiles(x86)%\Steam\steamapps\common\Grand Theft Auto V"
        "%ProgramFiles%\Rockstar Games\Grand Theft Auto V"
        "%ProgramFiles%\Epic Games\GTAV"
        "%USERPROFILE%\Documents\games\Grand Theft Auto V"
    ) do (
        if "!SHVDN3!"=="" if exist "%%~D\ScriptHookVDotNet3.dll" set "SHVDN3=%%~D\ScriptHookVDotNet3.dll"
    )
)
if not exist "%SHVDN3%" (
    echo [ERROR] Could not locate ScriptHookVDotNet3.dll.
    echo Usage: build.bat "C:\Path\To\ScriptHookVDotNet3.dll"
    exit /b 1
)

set "WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
if not exist "%WPF%\PresentationCore.dll" set "WPF=C:\Windows\Microsoft.NET\Framework\v4.0.30319\WPF"

if not exist "%ROOT%mod\scripts" mkdir "%ROOT%mod\scripts"
"%CSC%" /nologo /target:library /optimize+ /warn:4 /warnaserror ^
    /out:"%OUT%" ^
    /reference:"%SHVDN3%" ^
    /reference:System.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Windows.Forms.dll ^
    /reference:"%WPF%\WindowsBase.dll" ^
    /reference:"%WPF%\PresentationCore.dll" ^
    "%SRC%"

if errorlevel 1 (
    echo [ERROR] Compilation failed.
    exit /b 1
)
echo [OK] Built "%OUT%"
exit /b 0
