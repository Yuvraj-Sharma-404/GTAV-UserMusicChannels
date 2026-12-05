<div align="center">

# GTA V Multi-Channel User Music Radio

**Turn every slot on the GTA V radio wheel into a dedicated custom radio station — without touching game `.rpf` archives.**

[![Edition: GTA V Legacy (Verified)](https://img.shields.io/badge/GTA%20V%20Legacy-Verified-2ea44f?style=for-the-badge)](https://github.com/Yuvraj-Sharma-404/GTAV-UserMusicChannels)
[![Mode: Offline Story Mode Only](https://img.shields.io/badge/Mode-Offline%20%2F%20Story%20Only-d97706?style=for-the-badge)](#-what-could-go-wrong--troubleshooting)
[![Music Pack: 275 Tracks](https://img.shields.io/badge/Curated%20Music%20Pack-275%20Tracks%20(1.35%20GB)-0ea5e9?style=for-the-badge)](https://drive.google.com/file/d/15awgMRaBWsQBch0KkPl2f8DA4C52jf8O/view?usp=drivesdk)
[![Framework: .NET 4.8 + SHVDN v3.7](https://img.shields.io/badge/.NET%204.8-SHVDN%20v3.7%2B-3b82f6?style=for-the-badge)](#how-it-works)
[![License: MIT](https://img.shields.io/badge/License-MIT-8b5cf6?style=for-the-badge)](LICENSE)

[1-Click Install](#-1-click-installation) •
[Radio Wheel Layout](#-21-slot-radio-wheel-layout) •
[Controls](#-in-game-controls) •
[Optional Normalizer](#-optional-auto-loudness--english-naming) •
[Troubleshooting](#-what-could-go-wrong--troubleshooting)

</div>

---

> [!CAUTION]
> **Strictly Offline / Story Mode Only:** Single-player ScriptHookV mods (`dinput8.dll` and `-nobattleye -noBE`) are **not** compatible with GTA Online. Do **not** launch GTA Online while mods are enabled.

> [!IMPORTANT]
> **One-Time Required In-Game Setting:** After installing, open GTA V **Story Mode → Pause Menu → Settings → Audio** and set **Music Volume = `0`**. This keeps vanilla GTA stations silent while your custom channels play externally (all game SFX, engines, dialogue, and calls continue working normally).

---

## ✨ Features

Every extra feature is **optional** — basic multi-channel playback works out of the box with zero Python or FFmpeg dependencies:

- 🎡 **Every Radio Wheel Slot Mapped to a Folder:** Map any or all GTA V station IDs in [UserMusicChannels.ini](mod/scripts/UserMusicChannels.ini) to dedicated folders inside `User Music` (or use `*` to shuffle all tracks).
- 📻 **True Live-Radio Simulation:** Tracks keep advancing virtually while you tune away and resume at elapsed time when you switch back; freshly tuned channels jump in mid-song (`5%–75%`).
- 🏷️ **Custom Wheel & Switch HUD Cards:** Shows sleek two-line channel badges in the center while holding **`Q`** (`ShowWheelLabel=true`) and hides the vanilla radio station banner (`HideVanillaStationBanner=true`).
- ⏭️ **Same-Channel Skip Controls (`,` / `.` / `F10`):** Jump forward/backward inside the active channel starting from `00:00`, with anti-repeat filtering (`MaxPlaysPerVehicle=2`).
- 🗣️ **Auto Dialogue Ducking & Pause Watchdog:** Smoothly ducks radio volume during phone calls or NPC/player speech (`DuckVolume=0.15`) and pauses automatically on game pause, cutscenes, or Alt+Tab.
- 📦 **Two-Package Distribution:** Install cleanly with your own `.mp3` / `.m4a` / `.aac` / `.wma` / `.wav` collection, **or** drop an optional **`UserMusicPack.zip`** alongside the installer for 1-click extraction.
- 🎚️ **Optional Audio Loudness & English Rename Pipeline:** Includes [normalize_new_tracks.py](optional/normalize_new_tracks.py) (`ffmpeg`) to calibrate new songs to `-6.00 LUFS`, transliterate non-English scripts, strip non-alphanumeric symbols (`^[A-Za-z0-9 ]+$`), and sync ID3v2.3 `title` tags.

---

## 🧠 How It Works

```mermaid
flowchart LR
    A["GTA V Vehicle Radio<br/>(Wheel Selection: Q)"] -->|Station ID every 120ms| B["UserMusicEveryChannel.dll<br/>(SHVDN v3.7 Script)"]
    B -->|Lookup StationID| C["UserMusicChannels.ini<br/>(Language • Genre • Folder)"]
    C -->|Audio Pool| D["User Music Subfolders<br/>(.mp3 / .m4a / .wav / .lnk)"]
    B -->|Background STA Thread| E["WPF MediaPlayer<br/>(Ducking + Watchdog + Seek)"]
    B -->|Native HUD Draw| F["Custom Wheel Card &<br/>Track Subtitle"]
    B -.->|Optional F9 / Startup| G["normalize_new_tracks.py<br/>(-6.00 LUFS + English Names)"]
```

| Edition | Support Status | Runtime Required |
| :--- | :--- | :--- |
| **GTA V Legacy (`GTA5.exe`)** | ✅ **Verified & Tested** | `ScriptHookV` + [ScriptHookVDotNet Nightly (`v3.7.0+`)](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases) |
| **GTA V Enhanced (`GTA5_Enhanced.exe`)** | 🧪 **Experimental** | Updated `ScriptHookV` + [ScriptHookVDotNet Enhanced (SHVDNE)](https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced) |

---

## ⚡ 1-Click Installation

1. Download **`GTAV-UserMusicChannels-Mod.zip`** from the **[Releases](https://github.com/Yuvraj-Sharma-404/GTAV-UserMusicChannels/releases)** page.
   - *(Right-click the downloaded `.zip` → **Properties → check Unblock → OK** before extracting, or let `Install.bat` unblock extracted files automatically.)*
2. *(Optional)* Download **[UserMusicPack.zip (Google Drive — 275 Tracks, 1.35 GB)](https://drive.google.com/file/d/15awgMRaBWsQBch0KkPl2f8DA4C52jf8O/view?usp=drivesdk)** (already trimmed, English-named, and loudness-normalized to `-6.00 LUFS`) and save it in the same folder or in `Downloads`.
3. Close GTA V completely and double-click **`Install.bat`**.
   - Auto-detects `GTA5.exe` / `GTA5_Enhanced.exe` (or prompts with a Windows folder picker).
   - Helps install `ScriptHookV.dll` + `dinput8.dll` and auto-fetches Legacy `ScriptHookVDotNet Nightly (v3.7.0+)` from GitHub Releases if missing.
   - Deploys [UserMusicEveryChannel.dll](mod/scripts/UserMusicEveryChannel.dll) + configs into `<GTA V>\scripts\`.
   - Extracts `UserMusicPack.zip` (if selected) **or** creates clean empty preset folders (`21-Slot Pack`, `4-Folder Starter`, or `All-In-One`).
   - Supports storing songs on another drive (`MusicFolder=`) so large packs don't consume C: or OneDrive storage.
4. Launch **GTA V Story Mode** → **Pause Menu → Settings → Audio** → set **Music Volume = `0`**.

<details>
<summary>🛠️ Also included: Uninstaller & GTA Online Safe Toggle</summary>

- **`Uninstall.bat`**: Uses the generated `UserMusicEveryChannel_manifest.json` to cleanly remove installed mod files and restore backups without deleting your music files.
- **`Switch_Singleplayer_Online.bat`**: Safely toggles `dinput8.dll` (`dinput8.dll.disabled`) and `args.txt` (`args.txt.disabled`) if you ever want to temporarily switch back to vanilla GTA Online on the same installation.

</details>

---

## 🎡 21-Slot Radio Wheel Layout

Default clockwise wheel order in [UserMusicChannels.ini](mod/scripts/UserMusicChannels.ini) (starting bottom-left next to *Radio Off*):

| Wheel Slot | Language / Group | Genre Label | Folder Name | Pack Tracks |
| :---: | :--- | :--- | :--- | :---: |
| **1** | **Haryanvi** | Gangster | `01_Haryanvi_Gangster` | `26` |
| **2** | **Haryanvi** | Party & DJ | `02_Haryanvi_Party_DJ` | `16` |
| **3** | **Punjabi** | Gangster | `03_Punjabi_Gangster` | `25` |
| **4** | **Punjabi** | Party | `04_Punjabi_Party` | `18` |
| **5** | **Punjabi** | Romantic | `05_Punjabi_Romantic` | `26` |
| **6** | **Hindi** | Rap & Hip-Hop | `06_Hindi_Rap` | `39` |
| **7** | **Hindi** | Party & Dance | `07_Hindi_Party` | `26` |
| **8** | **Hindi** | Chill | `08_Hindi_Chill` | `32` |
| **9** | **English** | Party | `09_English_Party` | `25` |
| **10** | **English** | Chill | `10_English_Chill` | `31` |
| **11** | **Russian** | Mix | `11_Russian_Mix` | `10` |
| **12** | **English** | Podcast *(Self Radio slot)* | `12_Podcast` | `1` |
| **13–21** | *Unmapped* | Reserved for future stations *(stays silent)* | — | — |

> **Don't need 12 folders?** Pick **Starter 4-Folder Preset** ([UserMusicChannels.starter.ini](presets/UserMusicChannels.starter.ini)) or **All-In-One Preset** ([UserMusicChannels.all-in-one.ini](presets/UserMusicChannels.all-in-one.ini)) during `Install.bat`.

---

## 🎮 In-Game Controls

| Key | Behavior |
| :---: | :--- |
| Hold **`Q`** | Open radio wheel and view custom channel label (`ShowWheelLabel=true`) |
| **`.`** or **`F10`** | Next track on the **same channel** (`00:00` start, random eligible track) |
| **`,`** | Step back through channel history (`00:00` restart, or random if at start) |
| **`[` / `]`** | Adjust custom radio volume (`±10%`, persisted to [UserMusicEveryChannel.ini](mod/scripts/UserMusicEveryChannel.ini)) |
| **`F9`** | Live-reload `.ini` configs, rescan folders, and normalize new tracks (if enabled) |

---

## 🎚️ Optional Auto Loudness & English Naming

If you use your own songs and want uniform volume + clean English track names on the HUD:

1. Install **Python 3** + **`ffmpeg`** (on `PATH` or `pip install imageio-ffmpeg`).
2. During `Install.bat`, allow enabling `AutoNormalizeNew=true` (or run [Normalize_New_Songs.bat](optional/Normalize_New_Songs.bat) manually).
3. Tracks added to any channel folder are:
   - Loudness-calibrated to **`-6.00 LUFS`** (`acompressor` + secant-stepped `alimiter`, `libmp3lame` `192–320 kbps`).
   - Cleaned/transliterated to strictly `^[A-Za-z0-9 ]+$` (`<= 42` chars) on both filenames and ID3v2.3 `title` tags.
   - Tracked in `normalized_tracks.json` `(size, mtime_ns)` so existing tracks are never re-encoded.

*(Users who install `UserMusicPack.zip` do **not** need Python or FFmpeg — all 275 tracks are already pre-normalized and pre-seeded.)*

---

## 🛠️ What Could Go Wrong & Troubleshooting

| Symptom / Error | Cause & Fix |
| :--- | :--- |
| **Vanilla GTA songs play alongside custom songs** | In GTA V **Pause Menu → Settings → Audio**, set **Music Volume = `0`**. |
| **Nothing loads in-game (no notification in car)** | Check `asiloader.log`, `ScriptHookV.log`, and `ScriptHookVDotNet.log` in `<GTA V>\`. Install **Microsoft Visual C++ 2015–2022 Redistributable (x64)** and confirm `ScriptHookV.dll` + `dinput8.dll` match your game patch. |
| **`.dll` security / load error or SmartScreen block** | `Install.bat` automatically runs `Unblock-File`, or right-click the downloaded `.zip` → **Properties → Unblock** before extracting. |
| **`FATAL: Unknown game version` popup** | Rockstar updated GTA V; download the latest `ScriptHookV.dll` from dev-c.com and replace it. |
| **Installer says GTA V is running / file locked** | Close `GTA5.exe` completely before running `Install.bat` or `Uninstall.bat`. |
| **OneDrive storage warning / full `C:` drive** | Re-run `Install.bat` and pick **`[2] Custom folder`** (writes `MusicFolder=` cleanly outside OneDrive). |
| **Station pauses with *"all songs played 2x in this vehicle"*** | Intended anti-repeat limit (`MaxPlaysPerVehicle=2`). Enter another vehicle or raise `MaxPlaysPerVehicle` in `UserMusicEveryChannel.ini`. |

---

## 🧑‍💻 Building From Source

Requires Windows `.NET Framework 4.x` (`csc.exe`) and a reference copy of `ScriptHookVDotNet3.dll`:

```bat
build.bat "C:\Path\To\ScriptHookVDotNet3.dll"
python tools\package_release.py
```

Run `python tools\package_release.py --with-music` locally to also bundle your `User Music` directory into a separate `dist\UserMusicPack.zip`.
