import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unicodedata

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
USER_MUSIC_DIR = os.path.join(BASE_DIR, "User Music")
REGISTRY_PATH = os.path.join(BASE_DIR, "normalized_tracks.json")
BACKUP_DIR = os.path.join(BASE_DIR, "User Music Backup")
LOCK_PATH = os.path.join(tempfile.gettempdir(), "gtav_user_music_norm.lock")

TARGET_LUFS = -6.00
SUPPORTED_EXTS = {".mp3", ".m4a", ".aac", ".wma", ".wav"}

_TRANSLIT_MAP = str.maketrans({
    "а": "a", "б": "b", "в": "v", "г": "g", "д": "d", "е": "e", "ё": "yo",
    "ж": "zh", "з": "z", "и": "i", "й": "y", "к": "k", "л": "l", "м": "m",
    "н": "n", "о": "o", "п": "p", "р": "r", "с": "s", "т": "t", "у": "u",
    "ф": "f", "х": "kh", "ц": "ts", "ч": "ch", "ш": "sh", "щ": "shch",
    "ъ": "", "ы": "y", "ь": "", "э": "e", "ю": "yu", "я": "ya",
    "А": "A", "Б": "B", "В": "V", "Г": "G", "Д": "D", "Е": "E", "Ё": "Yo",
    "Ж": "Zh", "З": "Z", "И": "I", "Й": "Y", "К": "K", "Л": "L", "М": "M",
    "Н": "N", "О": "O", "П": "P", "Р": "R", "С": "S", "Т": "T", "У": "U",
    "Ф": "F", "Х": "Kh", "Ц": "Ts", "Ч": "Ch", "Ш": "Sh", "Щ": "Shch",
    "Ъ": "", "Ы": "Y", "Ь": "", "Э": "E", "Ю": "Yu", "Я": "Ya",
    "Δ": "A", "∆": "A", "ß": "ss", "ø": "o", "Ø": "O", "æ": "ae", "Æ": "AE",
    "œ": "oe", "Œ": "OE", "ł": "l", "Ł": "L", "đ": "d", "Đ": "D",
})


def clean_filename(raw_name):
    stem = os.path.splitext(raw_name)[0]
    stem = "".join(ch for ch in stem if ord(ch) < 0x10000)
    stem = re.sub(r"\s*\(\s*1\s*\)\s*$", "", stem)
    stem = stem.replace("\u2013", "-").replace("\u2014", "-").replace("_", " ")
    stem = stem.replace("\u2018", "").replace("\u2019", "").replace("'", "")
    stem = stem.replace("\u201c", " ").replace("\u201d", " ")
    stem = stem.replace("&", " and ")
    stem = re.sub(r"(?<=[A-Za-z0-9])\s*\$\s*(?=[A-Za-z0-9])", "S", stem)
    stem = stem.translate(_TRANSLIT_MAP)
    stem = unicodedata.normalize("NFKD", stem).encode("ascii", "ignore").decode("ascii")

    # Drop promotional pipe/slash tails (e.g. "Song - Artist | New Punjabi Song | Label")
    if "|" in stem:
        parts = [p.strip() for p in stem.split("|") if p.strip()]
        kept = []
        for p in parts:
            if re.search(r"(?i)\b(new|latest|hit|viral|official|video|audio|song|songs|punjabi|haryanvi|hindi|music|lyrics|lyrical|series|records|productions|label|clips)\b", p) and len(kept) >= 1:
                continue
            kept.append(p)
            if len(" ".join(kept)) >= 32:
                break
        stem = " ".join(kept) if kept else parts[0]

    patterns = [
        r"(?i)\([^)]*(?:official|full|lyrical|lyrics|8k|4k|1080p|720p|hd|video|audio|bass|remix|mashup|version|status|teaser|savetube|ytshorts)[^)]*\)",
        r"(?i)\[[^\]]*(?:official|full|lyrical|lyrics|8k|4k|1080p|720p|hd|video|audio|bass|remix|mashup|version|status|teaser|savetube|ytshorts)[^\]]*\]",
        r"\(\s*\)|\[\s*\]",
        r"(?i)\b(?:official\s+(?:music\s+)?video|full\s+(?:video|audio)\s+song|music\s+video|latest\s+(?:punjabi|haryanvi|hindi)\s+songs?|new\s+(?:punjabi|haryanvi|hindi)\s+songs?\s*\d*|hit\s+(?:punjabi|haryanvi|hindi)\s+song|viral\s+song|full\s+song|lyrical\s+video|full\s+bass|bass\s+boosted|slowed\s*\+?\s*reverb|8k|4k|1080p|720p)\b",
        r"(?i)(?:128-ytshorts\.savetube\.me|savetube\.me|yt1s\.com|mp3juices)",
        r"@\S+",
        r"#\S+",
        r"\b(?:19|20)\d{2}\b",
    ]
    for pat in patterns:
        stem = re.sub(pat, " ", stem)

    # Delete apostrophes cleanly (Beggin' -> Beggin, India's -> Indias)
    stem = stem.replace("'", "")
    # Strictly allow only English letters, digits, and single spaces
    stem = re.sub(r"[^A-Za-z0-9 ]+", " ", stem)
    stem = re.sub(r"\s+", " ", stem).strip()

    # Keep song name concise (max 42 chars) on word boundaries
    max_len = 42
    if len(stem) > max_len:
        cut = stem[:max_len].rsplit(" ", 1)[0].strip()
        stem = cut if len(cut) >= 12 else stem[:max_len].strip()
    stem = re.sub(r"(?i)\s+(?:and|ft|feat|by|with|of|prod)$", "", stem).strip()

    if not stem:
        stem = "Track"
    return stem + ".mp3", stem


def find_ffmpeg():
    ff = shutil.which("ffmpeg")
    if ff:
        return ff
    import imageio_ffmpeg
    return imageio_ffmpeg.get_ffmpeg_exe()


def probe_info(ffmpeg, path):
    res = subprocess.run(
        [ffmpeg, "-hide_banner", "-nostats", "-i", path, "-af", "ebur128=peak=true", "-f", "null", "NUL"],
        capture_output=True, text=True, encoding="utf-8", errors="replace", check=True,
    )
    bit_rate = 192
    sample_rate = 44100
    m_aud = re.search(r"Audio:.*?,\s*(\d+)\s*Hz,.*?,\s*(\d+)\s*kb/s", res.stderr)
    if m_aud:
        sample_rate = int(m_aud.group(1))
        bit_rate = int(m_aud.group(2))
    else:
        m_br = re.search(r"bitrate:\s*(\d+)\s*kb/s", res.stderr)
        if m_br:
            bit_rate = int(m_br.group(1))
    m_i = re.findall(r"Integrated loudness:\s*\r?\n\s*I:\s*([-\d.]+)\s*LUFS", res.stderr)
    in_i = float(m_i[-1]) if m_i else -14.0
    return in_i, bit_rate, sample_rate


def measure_ebur128_filtered(ffmpeg, path, filt):
    res = subprocess.run(
        [ffmpeg, "-hide_banner", "-nostats", "-i", path, "-af", f"{filt},ebur128=peak=true", "-f", "null", "NUL"],
        capture_output=True, text=True, encoding="utf-8", errors="replace", check=True,
    )
    m_i = re.findall(r"Integrated loudness:\s*\r?\n\s*I:\s*([-\d.]+)\s*LUFS", res.stderr)
    return float(m_i[-1]) if m_i else TARGET_LUFS


def iter_track_paths(root_dir):
    results = []
    for cur_root, dirs, files in os.walk(root_dir):
        rel_dir = os.path.relpath(cur_root, root_dir)
        depth = 0 if rel_dir == "." else rel_dir.count(os.sep) + 1
        if depth > 3:
            dirs[:] = []
            continue
        dirs.sort()
        for name in sorted(files):
            if ".normtmp." in name.lower() or ".trimtmp." in name.lower():
                continue
            if os.path.splitext(name)[1].lower() not in SUPPORTED_EXTS:
                continue
            full = os.path.join(cur_root, name)
            rel_key = os.path.relpath(full, root_dir).replace("\\", "/")
            results.append((rel_key, full))
    return results


def normalize_file(ffmpeg, src_path, backup_dir=None):
    orig_name = os.path.basename(src_path)
    dst_dir = os.path.dirname(src_path)
    clean_name, clean_title = clean_filename(orig_name)
    dst_path = os.path.join(dst_dir, clean_name)
    if os.path.abspath(src_path).lower() != os.path.abspath(dst_path).lower() and os.path.exists(dst_path):
        stem = os.path.splitext(clean_name)[0]
        idx = 2
        while True:
            suffix = f" {idx}"
            base = stem[: max(1, 42 - len(suffix))].strip()
            candidate = f"{base}{suffix}"
            if not os.path.exists(os.path.join(dst_dir, candidate + ".mp3")):
                clean_title = candidate
                clean_name = candidate + ".mp3"
                dst_path = os.path.join(dst_dir, clean_name)
                break
            idx += 1
    tmp_path = os.path.join(dst_dir, os.path.splitext(clean_name)[0] + ".normtmp.mp3")

    if backup_dir:
        os.makedirs(backup_dir, exist_ok=True)
        b_path = os.path.join(backup_dir, orig_name)
        if not os.path.exists(b_path):
            shutil.copy2(src_path, b_path)

    in_i, bit_rate, sample_rate = probe_info(ffmpeg, src_path)
    pre_gain = TARGET_LUFS - in_i
    trim_db = 0.0
    prev_trim = None
    prev_err = None
    for _ in range(6):
        trim_db = max(-8.0, min(16.0, trim_db))
        filt = (
            f"volume={pre_gain:.2f}dB,"
            f"acompressor=threshold=-12dB:ratio=2.5:attack=5:release=80,"
            f"volume={trim_db:.2f}dB,"
            f"alimiter=limit=0.99:attack=2:release=40:asc=1:level=0"
        )
        sim_i = measure_ebur128_filtered(ffmpeg, src_path, filt)
        err = TARGET_LUFS - sim_i
        if abs(err) <= 0.15:
            break
        if prev_err is not None and abs(prev_err - err) > 0.03:
            slope = (trim_db - prev_trim) / (prev_err - err)
            step = err * max(0.8, min(5.0, slope))
        else:
            step = err * 1.35
        prev_trim, prev_err = trim_db, err
        trim_db += step

    kbps = max(192, min(320, ((bit_rate + 31) // 32) * 32))
    sr = sample_rate if sample_rate in (44100, 48000) else 44100

    for encode_try in range(2):
        trim_db = max(-8.0, min(14.0, trim_db))
        final_filt = (
            f"volume={pre_gain:.2f}dB,"
            f"acompressor=threshold=-12dB:ratio=2.5:attack=5:release=80,"
            f"volume={trim_db:.2f}dB,"
            f"alimiter=limit=0.99:attack=2:release=40:asc=1:level=0"
        )
        subprocess.run(
            [
                ffmpeg, "-y", "-hide_banner", "-nostats", "-i", src_path,
                "-vn", "-map_metadata", "-1",
                "-af", final_filt,
                "-ar", str(sr),
                "-ac", "2",
                "-c:a", "libmp3lame",
                "-b:a", f"{kbps}k",
                "-id3v2_version", "3",
                "-metadata", f"title={clean_title}",
                tmp_path,
            ],
            capture_output=True, text=True, encoding="utf-8", errors="replace", check=True,
        )
        if encode_try == 0:
            post_i, _, _ = probe_info(ffmpeg, tmp_path)
            post_err = TARGET_LUFS - post_i
            if abs(post_err) <= 0.20:
                break
            trim_db += post_err * 1.10

    if os.path.abspath(src_path).lower() != os.path.abspath(dst_path).lower():
        try:
            os.remove(src_path)
        except OSError:
            if os.path.exists(tmp_path):
                os.remove(tmp_path)
            return None

    try:
        os.replace(tmp_path, dst_path)
    except OSError:
        if os.path.exists(tmp_path):
            os.remove(tmp_path)
        return None
    return dst_path


def load_registry(reg_path=REGISTRY_PATH):
    if not os.path.isfile(reg_path):
        return {}
    try:
        with open(reg_path, "r", encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return {}


def save_registry(reg, reg_path=REGISTRY_PATH):
    with open(reg_path, "w", encoding="utf-8") as f:
        json.dump(reg, f, indent=2, ensure_ascii=False)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--seed", action="store_true")
    parser.add_argument("--silent", action="store_true")
    parser.add_argument("--music-dir", default="")
    parser.add_argument("--no-backup", action="store_true")
    args = parser.parse_args()

    music_dir = os.path.abspath(args.music_dir) if args.music_dir else USER_MUSIC_DIR
    parent_dir = os.path.dirname(music_dir)
    reg_path = os.path.join(parent_dir, "normalized_tracks.json") if args.music_dir else REGISTRY_PATH
    backup_dir = None if args.no_backup else (os.path.join(parent_dir, "User Music Backup") if args.music_dir else BACKUP_DIR)

    if not os.path.isdir(music_dir):
        return

    if args.seed:
        reg = {}
        for rel_key, full in iter_track_paths(music_dir):
            st = os.stat(full)
            reg[rel_key] = {"size": st.st_size, "mtime_ns": st.st_mtime_ns}
        save_registry(reg, reg_path)
        if not args.silent:
            print(f"Seeded {len(reg)} normalized tracks in {reg_path}")
        return

    # Single-instance guard (clear stale lock older than 10 minutes)
    if os.path.exists(LOCK_PATH):
        try:
            if (os.path.getmtime(LOCK_PATH) + 600) < __import__("time").time():
                os.remove(LOCK_PATH)
        except OSError:
            pass
    try:
        fd = os.open(LOCK_PATH, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        os.close(fd)
    except FileExistsError:
        return

    try:
        reg = load_registry(reg_path)
        candidates = []
        for rel_key, full in iter_track_paths(music_dir):
            st = os.stat(full)
            rec = reg.get(rel_key)
            if rec and rec.get("size") == st.st_size and rec.get("mtime_ns") == st.st_mtime_ns:
                continue
            candidates.append((rel_key, full))

        if not candidates:
            if not args.silent:
                print("All tracks are already normalized.")
            return

        ffmpeg = find_ffmpeg()
        for rel_key, src in candidates:
            if not args.silent:
                print(f"Normalizing: {rel_key} ...")
            out_path = normalize_file(ffmpeg, src, backup_dir=backup_dir)
            if out_path and os.path.isfile(out_path):
                out_rel = os.path.relpath(out_path, music_dir).replace("\\", "/")
                st = os.stat(out_path)
                if rel_key != out_rel and rel_key in reg:
                    del reg[rel_key]
                reg[out_rel] = {"size": st.st_size, "mtime_ns": st.st_mtime_ns}
                save_registry(reg, reg_path)
                if not args.silent:
                    print(f"  -> {out_rel}")
    finally:
        try:
            os.remove(LOCK_PATH)
        except OSError:
            pass


if __name__ == "__main__":
    main()
