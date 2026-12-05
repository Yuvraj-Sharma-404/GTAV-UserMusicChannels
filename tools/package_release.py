import argparse
import os
import zipfile

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DIST_DIR = os.path.join(REPO_ROOT, "dist")

MOD_INCLUDE_FILES = [
    "Install.bat",
    "Uninstall.bat",
    "Switch_Singleplayer_Online.bat",
    "build.bat",
    "LICENSE",
    "README.md",
]

MOD_INCLUDE_DIRS = [
    "mod",
    "optional",
    "presets",
    "scripts_setup",
    "src",
]


def build_mod_zip(out_zip):
    os.makedirs(os.path.dirname(out_zip), exist_ok=True)
    count = 0
    with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
        for fname in MOD_INCLUDE_FILES:
            fp = os.path.join(REPO_ROOT, fname)
            if os.path.isfile(fp):
                zf.write(fp, arcname=os.path.join("GTAV-UserMusicChannels", fname))
                count += 1
        for dname in MOD_INCLUDE_DIRS:
            dp = os.path.join(REPO_ROOT, dname)
            if not os.path.isdir(dp):
                continue
            for root, dirs, files in os.walk(dp):
                dirs[:] = [d for d in dirs if d != "__pycache__"]
                for f in sorted(files):
                    if f.endswith(".pyc") or f.endswith(".pdb"):
                        continue
                    fp = os.path.join(root, f)
                    rel = os.path.relpath(fp, REPO_ROOT)
                    zf.write(fp, arcname=os.path.join("GTAV-UserMusicChannels", rel))
                    count += 1
    return count, os.path.getsize(out_zip)


def build_music_pack_zip(user_music_dir, out_zip):
    os.makedirs(os.path.dirname(out_zip), exist_ok=True)
    exts = {".mp3", ".m4a", ".aac", ".wma", ".wav"}
    count = 0
    # MP3s are already compressed; ZIP_STORED avoids wasted CPU time and keeps exact fast extraction
    with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_STORED) as zf:
        for root, dirs, files in os.walk(user_music_dir):
            dirs.sort()
            for f in sorted(files):
                if ".tmp" in f.lower():
                    continue
                if os.path.splitext(f)[1].lower() not in exts:
                    continue
                fp = os.path.join(root, f)
                rel = os.path.relpath(fp, user_music_dir)
                zf.write(fp, arcname=rel)
                count += 1
    return count, os.path.getsize(out_zip)


def main():
    parser = argparse.ArgumentParser(description="Package mod release zip and optional music pack zip.")
    parser.add_argument("--with-music", action="store_true", help="Also bundle User Music into dist/UserMusicPack.zip")
    parser.add_argument(
        "--music-dir",
        default=os.path.join(os.path.expanduser("~"), "Documents", "Rockstar Games", "GTA V", "User Music"),
    )
    args = parser.parse_args()

    mod_zip = os.path.join(DIST_DIR, "GTAV-UserMusicChannels-Mod.zip")
    m_cnt, m_bytes = build_mod_zip(mod_zip)
    print(f"[OK] Built {mod_zip} ({m_cnt} files, {m_bytes / 1024:.1f} KB)")

    if args.with_music:
        if not os.path.isdir(args.music_dir):
            raise FileNotFoundError(f"Music directory not found: {args.music_dir}")
        pack_zip = os.path.join(DIST_DIR, "UserMusicPack.zip")
        p_cnt, p_bytes = build_music_pack_zip(args.music_dir, pack_zip)
        print(f"[OK] Built {pack_zip} ({p_cnt} tracks, {p_bytes / (1024 * 1024):.1f} MB)")


if __name__ == "__main__":
    main()
