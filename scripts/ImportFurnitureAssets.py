"""Extract all Arknights dorm furniture assets, theme covers, and catalog JSON."""

from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
from hashlib import md5
import io
import json
from pathlib import Path
import re
import subprocess
import sys
from typing import Any
from urllib.error import URLError
from urllib.request import urlopen
from zipfile import ZipFile

REPO_ROOT = Path(__file__).resolve().parents[1]
for extra_lib in (
    REPO_ROOT / "artifacts" / "ark-six-star-work" / "bundle-libs",
    REPO_ROOT / "artifacts" / "ark-six-star-work" / "vendor",
):
    if extra_lib.is_dir() and str(extra_lib) not in sys.path:
        sys.path.insert(0, str(extra_lib))

import lz4.block
import numpy as np
from opencc import OpenCC
from PIL import Image, ImageDraw
from scipy import ndimage
import UnityPy
from UnityPy.enums.BundleFile import CompressionFlags
from UnityPy.helpers import CompressionHelper

TW_BUILDING_DATA_URL = (
    "https://raw.githubusercontent.com/Kengxxiao/ArknightsGameData_YoStar/"
    "main/zh_TW/gamedata/excel/building_data.json"
)
CN_ASSET_BASE_URL = "https://ak.hycdn.cn/assetbundle/official/Android/assets"
STANDALONE_THEME_ID = "furni_set_standalone"

# Common Arknights terminology adjustments after OpenCC s2twp conversion.
TERM_FIXES: list[tuple[str, str]] = [
    ("羅德島", "羅德島"),
    ("干員", "幹員"),
    ("傢具", "家具"),
    ("傢俱", "家具"),
    ("坐便器", "坐便器"),
    ("沙發", "沙發"),
    ("壁紙", "壁紙"),
    ("吊燈", "吊燈"),
    ("壁燈", "壁燈"),
    ("地毯", "地毯"),
    ("掛畫", "掛畫"),
    ("裏", "裡"),
]


def read_extended_length(block: bytearray, offset: int) -> tuple[int, int]:
    length = 0
    while True:
        value = block[offset]
        length += value
        offset += 1
        if value != 255:
            return length, offset


def decompress_lz4ak(data: bytes, size: int) -> bytes:
    block = bytearray(data)
    offset = 0
    written = 0
    while offset < len(block):
        literals, match = block[offset] & 15, block[offset] >> 4
        block[offset] = (literals << 4) | match
        offset += 1
        if literals == 15:
            extra, offset = read_extended_length(block, offset)
            literals += extra
        offset += literals
        written += literals
        if written == size:
            break
        block[offset], block[offset + 1] = block[offset + 1], block[offset]
        offset += 2
        if match == 15:
            extra, offset = read_extended_length(block, offset)
            match += extra
        written += match + 4
    return lz4.block.decompress(block, uncompressed_size=size)


def register_lz4ak() -> None:
    try:
        from arkprts.assets.bundle import decompress_lz4ak as ark_decompress

        CompressionHelper.DECOMPRESSION_MAP[CompressionFlags.LZHAM] = ark_decompress
    except Exception:
        CompressionHelper.DECOMPRESSION_MAP[CompressionFlags.LZHAM] = decompress_lz4ak


def read_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def to_traditional(text: str, converter: OpenCC) -> str:
    if not text:
        return ""
    converted = converter.convert(text)
    for src, dst in TERM_FIXES:
        if src != dst and src in converted:
            converted = converted.replace(src, dst)
    return converted.strip()


def load_tw_building_data(
    explicit_path: Path | None,
    cache_path: Path,
    skip_download: bool,
) -> dict[str, Any] | None:
    if explicit_path is not None and explicit_path.is_file():
        return read_json(explicit_path)
    if cache_path.is_file():
        try:
            return read_json(cache_path)
        except Exception:
            pass
    if skip_download:
        return None
    try:
        print(f"Downloading TW building_data.json from {TW_BUILDING_DATA_URL} ...", flush=True)
        with urlopen(TW_BUILDING_DATA_URL, timeout=20) as response:
            raw = response.read()
        parsed = json.loads(raw.decode("utf-8-sig"))
        cache_path.parent.mkdir(parents=True, exist_ok=True)
        cache_path.write_bytes(raw)
        print("Cached TW building_data.json.", flush=True)
        return parsed
    except (URLError, TimeoutError, OSError, json.JSONDecodeError) as error:
        print(f"TW building_data.json unavailable ({error}); using OpenCC s2twp.", flush=True)
        return None


def download_bundle(entry: dict[str, Any], version_id: str, bundle_dir: Path) -> tuple[str, Path, str]:
    name: str = entry["name"]
    filename = Path(name).name
    target = bundle_dir / filename
    expected_md5: str = entry["md5"]
    expected_size: int = entry["abSize"]

    if target.is_file():
        data = target.read_bytes()
        if len(data) == expected_size and md5(data).hexdigest() == expected_md5:
            return name, target, "cached"

    encoded = name.removesuffix(".ab").replace("/", "_").replace("#", "__") + ".dat"
    url = f"{CN_ASSET_BASE_URL}/{version_id}/{encoded}"
    request = subprocess.run(
        [
            "curl.exe",
            "-fsSL",
            "--retry",
            "3",
            "--retry-all-errors",
            "--connect-timeout",
            "15",
            "--max-time",
            "180",
            url,
        ],
        capture_output=True,
        check=False,
    )
    if request.returncode != 0:
        raise RuntimeError(f"{name}: curl failed ({request.stderr.decode(errors='replace').strip()})")

    with ZipFile(io.BytesIO(request.stdout)) as archive:
        names = archive.namelist()
        if len(names) != 1:
            raise ValueError(f"{name}: unexpected zip entries {names}")
        blob = archive.read(names[0])

    if len(blob) != expected_size or md5(blob).hexdigest() != expected_md5:
        raise ValueError(f"{name}: checksum or size mismatch")

    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(blob)
    return name, target, "downloaded"


def extract_sprites(bundle_paths: list[Path]) -> dict[str, Image.Image]:
    sprites: dict[str, Image.Image] = {}
    for path in bundle_paths:
        env = UnityPy.load(str(path))
        for obj in env.objects:
            if obj.type.name != "Sprite":
                continue
            parsed = obj.parse_as_object()
            name = getattr(parsed, "m_Name", None) or obj.peek_name()
            if not name:
                continue
            img = parsed.image
            if img is not None:
                sprites[name] = img.convert("RGBA")
    return sprites


def build_background_plate(
    sprites_lower: dict[str, Image.Image],
    furnitures: dict[str, dict[str, Any]],
) -> np.ndarray:
    standard_icons: list[str] = []
    seen: set[str] = set()
    for item in furnitures.values():
        if item.get("category") != "FURNITURE":
            continue
        icon_key = (item.get("iconId") or item["id"]).lower()
        if icon_key in seen or icon_key not in sprites_lower:
            continue
        img = sprites_lower[icon_key]
        if img.size == (226, 169):
            seen.add(icon_key)
            standard_icons.append(icon_key)

    if not standard_icons:
        raise RuntimeError("No 226x169 standard furniture sprites found to model background plate.")

    step = max(1, len(standard_icons) // 500)
    sampled = standard_icons[::step][:500]
    stack = np.stack([np.asarray(sprites_lower[i].convert("RGB"), dtype=np.uint8) for i in sampled], axis=0)

    # The shared background plate is neutral gray-white (including its subtle top-right watermark).
    # Use the median of neutral pixels with gray >= 140 per (y, x) to recover the exact plate
    # including the watermark while ignoring darker/colored furniture pixels.
    sat = np.max(stack, axis=3) - np.min(stack, axis=3)
    gray = np.mean(stack, axis=3)
    valid = (sat <= 6) & (gray >= 140)

    # For each pixel, compute the mode (quantized to 2-level bins) among valid pixels,
    # falling back to nanmedian, so the exact constant background plate wins cleanly.
    bg = np.percentile(stack, 90, axis=0).astype(np.uint8)
    for c in range(3):
        channel = stack[:, :, :, c].astype(np.float32)
        masked = np.where(valid, channel, np.nan)
        with np.errstate(all="ignore"):
            med = np.nanmedian(masked, axis=0)
        ok = ~np.isnan(med)
        bg[:, :, c] = np.where(ok, np.round(med), bg[:, :, c]).astype(np.uint8)
    return bg


def is_full_bleed_icon(img: Image.Image, bg: np.ndarray, category: str) -> bool:
    if category in ("WALL", "FLOOR"):
        return True
    if img.size != (bg.shape[1], bg.shape[0]):
        return True
    arr = np.asarray(img, dtype=np.int16)
    rgb = arr[:, :, :3]
    alpha = arr[:, :, 3]
    if np.mean(alpha < 16) > 0.05:
        return False
    bg_i = bg.astype(np.int16)
    border_diffs = np.concatenate(
        [
            np.max(np.abs(rgb[0, :, :] - bg_i[0, :, :]), axis=1),
            np.max(np.abs(rgb[-1, :, :] - bg_i[-1, :, :]), axis=1),
            np.max(np.abs(rgb[:, 0, :] - bg_i[:, 0, :]), axis=1),
            np.max(np.abs(rgb[:, -1, :] - bg_i[:, -1, :]), axis=1),
        ]
    )
    return float(np.median(border_diffs)) > 10.0


def remove_background_and_crop(
    img: Image.Image,
    bg: np.ndarray,
    full_bleed: bool,
) -> tuple[Image.Image, int, int]:
    if full_bleed:
        rgba = img.convert("RGBA")
        return rgba, rgba.width, rgba.height

    arr = np.asarray(img.convert("RGBA"), dtype=np.uint8)
    h, w, _ = arr.shape
    rgb = arr[:, :, :3].astype(np.int16)
    orig_alpha = arr[:, :, 3]
    bg_i = bg.astype(np.int16)

    diff_signed = bg_i - rgb  # positive when pixel is darker than background
    abs_diff = np.abs(diff_signed)
    max_diff = np.max(abs_diff, axis=2)

    # 1. Outer background flood-fill from image borders.
    bg_candidate = (max_diff <= 14) | (orig_alpha < 16)
    labels, num_labels = ndimage.label(bg_candidate)
    border_labels = set(np.unique(labels[0, :]))
    border_labels.update(np.unique(labels[-1, :]))
    border_labels.update(np.unique(labels[:, 0]))
    border_labels.update(np.unique(labels[:, -1]))
    border_labels.discard(0)

    outer_bg = np.isin(labels, list(border_labels)) if border_labels else np.zeros((h, w), dtype=bool)

    # 2. Enclosed background cutouts (e.g., gaps between chair/table legs) that strictly match the gradient plate.
    cutout_bg = np.zeros((h, w), dtype=bool)
    strict_candidate = (max_diff <= 8) & (~outer_bg)
    c_labels, c_num = ndimage.label(strict_candidate)
    if c_num > 0:
        counts = np.bincount(c_labels.ravel())
        for cid in range(1, c_num + 1):
            if counts[cid] < 16:
                continue
            comp = c_labels == cid
            mean_d = float(np.mean(max_diff[comp]))
            if mean_d <= 4.2:
                cutout_bg |= comp

    clear_bg = outer_bg | cutout_bg

    # 3. Soft neutral drop shadows & anti-aliased fringe connected to outer background.
    rgb_f = arr[:, :, :3].astype(np.float32)
    bg_f = bg.astype(np.float32)
    lum_i = 0.299 * rgb_f[:, :, 0] + 0.587 * rgb_f[:, :, 1] + 0.114 * rgb_f[:, :, 2]
    lum_b = np.maximum(0.299 * bg_f[:, :, 0] + 0.587 * bg_f[:, :, 1] + 0.114 * bg_f[:, :, 2], 1.0)
    shadow_alpha = np.clip(1.0 - (lum_i / lum_b), 0.0, 1.0)

    sat_i = np.max(rgb, axis=2) - np.min(rgb, axis=2)
    diff_spread = np.max(diff_signed, axis=2) - np.min(diff_signed, axis=2)
    is_darker_neutral = (
        (np.min(diff_signed, axis=2) >= -3)
        & (sat_i <= 14)
        & (diff_spread <= 12)
        & (~clear_bg)
    )

    # Connected soft shadow region touching outer_bg (stops at dark outlines where shadow_alpha > 0.52).
    soft_shadow_cand = is_darker_neutral & (shadow_alpha <= 0.52)
    s_labels, _ = ndimage.label(soft_shadow_cand | outer_bg)
    touching_outer = np.unique(s_labels[outer_bg])
    touching_outer = touching_outer[touching_outer != 0]
    connected_shadow = np.isin(s_labels, touching_outer) & soft_shadow_cand

    # Also treat immediate 1-2px neutral anti-aliased fringe adjacent to clear_bg.
    fringe = ndimage.binary_dilation(clear_bg, iterations=2) & (~clear_bg) & is_darker_neutral & (shadow_alpha < 0.72)
    shadow_pixels = connected_shadow | fringe

    out = arr.copy()
    out[clear_bg, 3] = 0

    # Filter out faint haze (< 0.12) and convert remaining shadow/fringe pixels to clean black semi-transparent alpha.
    faint_haze = shadow_pixels & (shadow_alpha < 0.12)
    out[faint_haze, 3] = 0

    kept_shadow = shadow_pixels & (shadow_alpha >= 0.12)
    out[kept_shadow, 0] = 0
    out[kept_shadow, 1] = 0
    out[kept_shadow, 2] = 0
    out[kept_shadow, 3] = np.clip(np.round(shadow_alpha[kept_shadow] * 255.0), 0, 255).astype(np.uint8)

    # 4. Tight crop based on visible pixels (alpha >= 24) with 1px safety margin.
    visible = out[:, :, 3] >= 24
    if np.any(visible):
        ys, xs = np.nonzero(visible)
        y0 = max(0, int(ys.min()) - 1)
        y1 = min(h, int(ys.max()) + 2)
        x0 = max(0, int(xs.min()) - 1)
        x1 = min(w, int(xs.max()) + 2)
        cropped = Image.fromarray(out[y0:y1, x0:x1], mode="RGBA")
    else:
        cropped = Image.fromarray(out, mode="RGBA")

    return cropped, cropped.width, cropped.height


def estimate_rest_anchor_ratio(item: dict[str, Any], name_tw: str) -> float:
    ftype = int(item.get("type", 6))
    sub_type = int(item.get("subType", 0))
    fid = item["id"].lower()
    if ftype == 2:  # Seating
        if "toilet" in fid or "坐便" in name_tw or "馬桶" in name_tw:
            return 0.48
        if sub_type == 3:  # Barstool
            return 0.46
        return 0.38
    if ftype == 3:  # Bedding
        return 0.35
    return 0.0


def build_preview_grid(
    output_items_dir: Path,
    catalog_items: list[dict[str, Any]],
    preview_path: Path,
) -> None:
    preferred_ids = [
        "furni_prison_toilet_01",
        "furni_warehouse_chair_01",
        "furni_warehouse_boxes_02",
        "furni_warehouse_bed_01",
        "furni_warehouse_storageshelf_01",
        "furni_warehouse_attendance_01",
    ]
    by_id = {item["id"]: item for item in catalog_items}
    chosen: list[dict[str, Any]] = [by_id[i] for i in preferred_ids if i in by_id]

    # Pick diverse types (seating, bedding, table, cabinet, lamp, walldeco, carpet, wallpaper, floor).
    wanted_types = [2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 8, 8, 9, 10, 11, 1, 7, 0]
    used_ids = {item["id"] for item in chosen}
    for t in wanted_types:
        if len(chosen) >= 24:
            break
        for item in catalog_items:
            if item["type"] == t and item["id"] not in used_ids:
                chosen.append(item)
                used_ids.add(item["id"])
                break

    cols = 6
    rows = 4
    cell_w, cell_h = 240, 190
    canvas = Image.new("RGBA", (cols * cell_w, rows * cell_h), (24, 30, 38, 255))
    draw = ImageDraw.Draw(canvas)

    def make_checker(w: int, h: int, c1: tuple[int, int, int], c2: tuple[int, int, int]) -> Image.Image:
        tile = Image.new("RGBA", (w, h))
        td = ImageDraw.Draw(tile)
        step = 12
        for y in range(0, h, step):
            for x in range(0, w, step):
                c = c1 if ((x // step + y // step) % 2 == 0) else c2
                td.rectangle([x, y, x + step - 1, y + step - 1], fill=c + (255,))
        return tile

    dark_bg = make_checker(cell_w // 2, cell_h - 24, (32, 38, 46), (48, 56, 66))
    light_bg = make_checker(cell_w // 2, cell_h - 24, (215, 220, 226), (240, 243, 247))

    for idx, item in enumerate(chosen[: cols * rows]):
        r, c = divmod(idx, cols)
        x0, y0 = c * cell_w, r * cell_h
        canvas.paste(dark_bg, (x0, y0))
        canvas.paste(light_bg, (x0 + cell_w // 2, y0))

        icon_id = item.get("iconId") or item["id"]
        sprite_path = output_items_dir / f"{icon_id}.png"
        if sprite_path.is_file():
            sprite = Image.open(sprite_path).convert("RGBA")
            max_w, max_h = cell_w - 20, cell_h - 38
            scale = min(max_w / max(sprite.width, 1), max_h / max(sprite.height, 1), 1.5)
            resized = sprite.resize(
                (max(1, int(round(sprite.width * scale))), max(1, int(round(sprite.height * scale)))),
                Image.Resampling.LANCZOS,
            )
            px = x0 + (cell_w - resized.width) // 2
            py = y0 + (cell_h - 24 - resized.height) // 2
            canvas.alpha_composite(resized, (px, py))

        draw.rectangle([x0, y0 + cell_h - 24, x0 + cell_w - 1, y0 + cell_h - 1], fill=(16, 24, 32, 255))
        draw.text((x0 + 6, y0 + cell_h - 19), f"{item['id']} (t={item['type']})", fill=(210, 230, 240, 255))

    preview_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.convert("RGB").save(preview_path, optimize=True)


def main() -> None:
    parser = argparse.ArgumentParser(description="Import Arknights dorm furniture assets for ArkPet.")
    parser.add_argument(
        "--building-data",
        type=Path,
        default=REPO_ROOT / "ArknightsGameResource" / "gamedata" / "excel" / "building_data.json",
    )
    parser.add_argument("--tw-building-data", type=Path, default=None)
    parser.add_argument("--skip-tw-download", action="store_true")
    parser.add_argument(
        "--hot-json",
        type=Path,
        default=REPO_ROOT / "artifacts" / "ark-six-star-work" / "cn-hot.json",
    )
    parser.add_argument(
        "--bundle-dir",
        type=Path,
        default=REPO_ROOT / "local-data" / "furniture-bundles",
    )
    parser.add_argument(
        "--output-images",
        type=Path,
        default=REPO_ROOT / "local-data" / "release-images" / "furniture",
    )
    parser.add_argument(
        "--output-catalog",
        type=Path,
        default=REPO_ROOT / "src" / "ArkPet" / "Media" / "FurnitureCatalog.json",
    )
    args = parser.parse_args()

    register_lz4ak()
    converter = OpenCC("s2twp")

    bd = read_json(args.building_data)
    custom = bd["customData"]
    cn_themes: dict[str, dict[str, Any]] = custom["themes"]
    cn_furnitures: dict[str, dict[str, Any]] = custom["furnitures"]
    cn_subtypes: dict[str, dict[str, Any]] = custom["subTypes"]

    tw_data = load_tw_building_data(
        args.tw_building_data,
        args.bundle_dir / "tw_building_data.json",
        args.skip_tw_download,
    )
    tw_custom = (tw_data or {}).get("customData", {})
    tw_themes: dict[str, dict[str, Any]] = tw_custom.get("themes", {})
    tw_furnitures: dict[str, dict[str, Any]] = tw_custom.get("furnitures", {})
    tw_subtypes: dict[str, dict[str, Any]] = tw_custom.get("subTypes", {})

    subtype_name_by_id: dict[int, str] = {}
    for key, st in cn_subtypes.items():
        st_id = int(st["subType"])
        tw_st = tw_subtypes.get(key)
        raw_name = (tw_st or {}).get("name") or st.get("name", "")
        subtype_name_by_id[st_id] = raw_name if tw_st and tw_st.get("name") else to_traditional(raw_name, converter)

    # 1. Download or verify AssetBundles.
    hot = read_json(args.hot_json)
    version_id: str = hot["versionId"]
    target_entries = [
        entry
        for entry in hot["abInfos"]
        if re.fullmatch(r"spritepack/(fur_icon_\d+|building_diy_theme_ui_h1_0)\.ab", entry["name"])
    ]
    print(f"Preparing {len(target_entries)} furniture/theme AssetBundles...", flush=True)
    args.bundle_dir.mkdir(parents=True, exist_ok=True)

    icon_bundles: list[Path] = []
    theme_bundles: list[Path] = []
    with ThreadPoolExecutor(max_workers=6) as executor:
        futures = [
            executor.submit(download_bundle, entry, version_id, args.bundle_dir)
            for entry in target_entries
        ]
        for future in as_completed(futures):
            name, path, status = future.result()
            print(f"  [{status}] {name}", flush=True)
            if "theme_ui" in name:
                theme_bundles.append(path)
            else:
                icon_bundles.append(path)

    # 2. Extract sprites.
    print("Extracting theme cover sprites...", flush=True)
    theme_sprites = extract_sprites(sorted(theme_bundles))
    print(f"  Extracted {len(theme_sprites)} theme sprites.", flush=True)

    print("Extracting furniture icon sprites...", flush=True)
    item_sprites = extract_sprites(sorted(icon_bundles))
    item_sprites_lower = {k.lower(): v for k, v in item_sprites.items()}
    print(f"  Extracted {len(item_sprites)} furniture sprites.", flush=True)

    # 3. Model background plate.
    print("Modeling shared 226x169 background plate...", flush=True)
    bg_plate = build_background_plate(item_sprites_lower, cn_furnitures)

    # 4. Export theme covers.
    themes_out_dir = args.output_images / "themes"
    items_out_dir = args.output_images / "items"
    themes_out_dir.mkdir(parents=True, exist_ok=True)
    items_out_dir.mkdir(parents=True, exist_ok=True)

    theme_sprites_lower = {k.lower(): v for k, v in theme_sprites.items()}
    theme_count = 0
    missing_themes: list[str] = []
    for theme_id in cn_themes:
        sprite = theme_sprites.get(theme_id) or theme_sprites_lower.get(theme_id.lower())
        if sprite is None:
            missing_themes.append(theme_id)
            continue
        sprite.convert("RGB").save(themes_out_dir / f"{theme_id}.png", optimize=True)
        theme_count += 1
    print(f"Exported {theme_count} theme covers (missing: {len(missing_themes)}).", flush=True)
    if missing_themes:
        print(f"  Missing theme covers: {missing_themes[:10]}", flush=True)

    # 5. Process and export unique furniture icons.
    icon_category: dict[str, str] = {}
    for item in cn_furnitures.values():
        icon_id = item.get("iconId") or item["id"]
        if icon_id not in icon_category:
            icon_category[icon_id] = item.get("category", "FURNITURE")

    icon_meta: dict[str, tuple[int, int, bool]] = {}
    missing_icons: list[str] = []

    def lookup_icon_sprite(icon_id: str) -> Image.Image | None:
        sprite = item_sprites.get(icon_id) or item_sprites_lower.get(icon_id.lower())
        if sprite is not None:
            return sprite
        # Fallback for minor numbered variant typo (e.g. furni_fNearl_banner2_01 -> furni_fNearl_banner_01).
        alt = re.sub(r"2(_\d+)$", r"\1", icon_id)
        if alt != icon_id:
            return item_sprites.get(alt) or item_sprites_lower.get(alt.lower())
        return None

    def process_one_icon(icon_id: str) -> tuple[str, int, int, bool] | None:
        sprite = lookup_icon_sprite(icon_id)
        if sprite is None:
            return None
        category = icon_category[icon_id]
        full_bleed = is_full_bleed_icon(sprite, bg_plate, category)
        processed, cw, ch = remove_background_and_crop(sprite, bg_plate, full_bleed)
        out_path = items_out_dir / f"{icon_id}.png"
        processed.save(out_path, optimize=True)
        return icon_id, cw, ch, full_bleed

    print(f"Processing {len(icon_category)} unique furniture icons...", flush=True)
    with ThreadPoolExecutor(max_workers=8) as executor:
        futures = {executor.submit(process_one_icon, icon_id): icon_id for icon_id in icon_category}
        done = 0
        for future in as_completed(futures):
            icon_id = futures[future]
            result = future.result()
            done += 1
            if result is None:
                missing_icons.append(icon_id)
            else:
                _, cw, ch, fb = result
                icon_meta[icon_id] = (cw, ch, fb)
            if done % 500 == 0 or done == len(icon_category):
                print(f"  Processed {done}/{len(icon_category)} icons...", flush=True)

    print(f"Exported {len(icon_meta)} furniture icons (missing: {len(missing_icons)}).", flush=True)
    if missing_icons:
        print(f"  Missing icons: {missing_icons[:10]}", flush=True)

    # 6. Build catalog JSON.
    theme_entries: list[dict[str, Any]] = []
    sorted_themes = sorted(cn_themes.values(), key=lambda t: (int(t.get("sortId", 999999)), t["id"]))
    for theme in sorted_themes:
        tid = theme["id"]
        tw_t = tw_themes.get(tid)
        name = (tw_t or {}).get("name") or to_traditional(theme.get("name", ""), converter)
        desc = (tw_t or {}).get("desc") or to_traditional(theme.get("desc", ""), converter)
        # Preserve official theme furniture order, keeping only valid IDs and deduplicating.
        seen_f: set[str] = set()
        fids: list[str] = []
        for fid in theme.get("furnitures", []):
            if fid in cn_furnitures and fid not in seen_f:
                seen_f.add(fid)
                fids.append(fid)
        theme_entries.append(
            {
                "id": tid,
                "name": name,
                "desc": desc,
                "type": theme.get("themeType", "NORMAL"),
                "sort": int(theme.get("sortId", 0)),
                "items": fids,
            }
        )

    # Collect standalone items (themeId empty or not in cn_themes) and any items not listed in their theme.
    assigned_to_theme: set[str] = set()
    for t_entry in theme_entries:
        assigned_to_theme.update(t_entry["items"])

    standalone_ids: list[str] = []
    for fid, item in sorted(cn_furnitures.items(), key=lambda kv: (int(kv[1].get("sortId", 999999)), kv[0])):
        tid = item.get("themeId") or ""
        if tid and tid in cn_themes:
            if fid not in assigned_to_theme:
                for t_entry in theme_entries:
                    if t_entry["id"] == tid:
                        t_entry["items"].append(fid)
                        assigned_to_theme.add(fid)
                        break
        else:
            standalone_ids.append(fid)

    theme_entries.append(
        {
            "id": STANDALONE_THEME_ID,
            "name": "散件與紀念家具",
            "desc": "未歸屬特定主題系列的獨立家具、危機合約旗幟、剿滅作戰獎章與活動紀念品。",
            "type": "STANDALONE",
            "sort": 999999,
            "items": standalone_ids,
        }
    )

    furniture_entries: list[dict[str, Any]] = []
    for fid, item in sorted(cn_furnitures.items(), key=lambda kv: (int(kv[1].get("sortId", 999999)), kv[0])):
        tw_f = tw_furnitures.get(fid)
        name = (tw_f or {}).get("name") or to_traditional(item.get("name", ""), converter)
        desc = (tw_f or {}).get("description") or to_traditional(item.get("description", ""), converter)
        icon_id = item.get("iconId") or fid
        cw, ch, fb = icon_meta.get(icon_id, (226, 169, False))
        tid = item.get("themeId") or ""
        if tid not in cn_themes:
            tid = STANDALONE_THEME_ID
        sub_type = int(item.get("subType", 0))
        entry: dict[str, Any] = {
            "id": fid,
            "name": name,
            "desc": desc,
            "theme": tid,
            "type": int(item.get("type", 6)),
            "subType": sub_type,
            "loc": item.get("location", "FLOOR"),
            "cat": item.get("category", "FURNITURE"),
            "w": int(item.get("width", 1)),
            "d": int(item.get("depth", 1)),
            "h": int(item.get("height", 1)),
            "comfort": int(item.get("comfort", 0)),
            "sort": int(item.get("sortId", 0)),
            "cw": cw,
            "ch": ch,
        }
        if icon_id != fid:
            entry["icon"] = icon_id
        if fb:
            entry["fb"] = True
        anchor = estimate_rest_anchor_ratio(item, name)
        if anchor > 0:
            entry["anchor"] = anchor
        furniture_entries.append(entry)

    catalog = {
        "version": 1,
        "subTypes": {str(k): v for k, v in sorted(subtype_name_by_id.items())},
        "themes": theme_entries,
        "items": furniture_entries,
    }

    args.output_catalog.parent.mkdir(parents=True, exist_ok=True)
    catalog_text = json.dumps(catalog, ensure_ascii=False, separators=(",", ":"))
    args.output_catalog.write_text(catalog_text, encoding="utf-8")
    catalog_kb = len(catalog_text.encode("utf-8")) / 1024.0
    print(
        f"Wrote {args.output_catalog} ({catalog_kb:.1f} KB): "
        f"{len(theme_entries)} themes, {len(furniture_entries)} items.",
        flush=True,
    )

    # 7. Generate visual inspection preview grid.
    preview_path = args.bundle_dir / "preview-grid.png"
    build_preview_grid(items_out_dir, furniture_entries, preview_path)
    print(f"Wrote preview grid to {preview_path}", flush=True)


if __name__ == "__main__":
    main()
