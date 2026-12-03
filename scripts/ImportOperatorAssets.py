"""Import CN Arknights operators, building models and voice assets for ArkPet."""

from __future__ import annotations

import argparse
from collections import Counter
from concurrent.futures import ProcessPoolExecutor, as_completed
from hashlib import md5
from http.client import IncompleteRead
from io import BytesIO
import json
from pathlib import Path
import re
from shutil import copyfile
from time import sleep
from urllib.parse import quote
from urllib.request import urlopen
import wave
from zipfile import ZipFile

from opencc import OpenCC


ROOT = Path(__file__).resolve().parents[1]
GAME_DATA = "https://raw.githubusercontent.com/yuanyan3060/ArknightsGameResource"
NETWORK = "https://ak-conf.hypergryph.com/config/prod/official/network_config"
SUBTITLE_SOURCES = {
    "ja": "https://raw.githubusercontent.com/Kengxxiao/ArknightsGameData_YoStar/HEAD/ja_JP",
    "zh-TW": "https://raw.githubusercontent.com/ArknightsAssets/ArknightsGamedata/HEAD/tw",
}
VOICE_FOLDERS = {"voice": "ja", "voice_cn": "zh-CN"}
VOICE_BUNDLE = re.compile(r"audio/sound_beta_2/(voice|voice_cn)/(char_\d+_[a-z0-9]+)(?:\.[a-f0-9]+)?\.ab")
VOICE_LINE = re.compile(r"(char_\d+_[a-z0-9]+)/(CN_\d{3})", re.IGNORECASE)
TIERS = {f"TIER_{stars}": stars for stars in range(1, 7)} | {stars - 1: stars for stars in range(1, 7)}
AMIYA_FORMS = {
    "char_1001_amiya2": ("guard", "近衛"),
    "char_1037_amiya3": ("medic", "醫療"),
}
HOOLHEYAK_OUTFITS = {
    "ambiencesynesthesia-4": ("winds-of-time", "歷世流風"),
    "epoque-50": ("ritual-of-immortality", "恆久祭禮"),
}


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: Path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def download(url: str) -> bytes:
    for retry in range(4):
        try:
            with urlopen(url, timeout=45) as response:
                return response.read()
        except (OSError, IncompleteRead):
            if retry == 3:
                raise
            sleep(2 ** retry)
    raise AssertionError("unreachable")


def read_table(game_data: Path, revision: str | None, name: str):
    relative = f"gamedata/excel/{name}.json"
    return json.loads(download(f"{GAME_DATA}/{revision}/{relative}")) if revision else read_json(game_data / relative)


def client_assets(platform: str):
    config = json.loads(json.loads(download(NETWORK))["content"])
    network = config["configs"][config["funcVer"]]["network"]
    version = json.loads(download(network["hv"].format(platform)))["resVersion"]
    base = f'{network["hu"]}/{platform}/assets/{version}'
    return base, json.loads(download(f"{base}/hot_update_list.json"))["abInfos"]


def unity_bundle(base: str, entry: dict):
    import UnityPy
    from arkprts.assets.bundle import asset_path_to_server_filename, decompress_lz4ak
    from UnityPy.enums.BundleFile import CompressionFlags
    from UnityPy.helpers import CompressionHelper

    name = entry["name"]
    url = f"{base}/{asset_path_to_server_filename(name)}"
    with ZipFile(BytesIO(download(url))) as archive:
        files = archive.infolist()
        if len(files) != 1 or files[0].file_size != entry["abSize"]:
            raise ValueError(f"{name}: unexpected bundle size")
        contents = archive.read(files[0])
    if md5(contents).hexdigest() != entry["md5"]:
        raise ValueError(f"{name}: bundle checksum mismatch")
    CompressionHelper.DECOMPRESSION_MAP[CompressionFlags.LZHAM] = decompress_lz4ak
    return UnityPy.load(contents)


def pack_id(character: str) -> str:
    return "hoolheyak" if character == "char_4027_heyak" else character.removeprefix("char_").replace("_", "-")


def copy_model(models: Path, descriptor: tuple[str, dict], destination: Path):
    key, files = descriptor
    source = models / "models" / key
    destination.mkdir(parents=True, exist_ok=True)
    for source_name, target in ((files[".skel"], "model.skel"), (files[".atlas"], "model.atlas"), (files[".png"], files[".png"])):
        copyfile(source / source_name, destination / target)


class ClientModels:
    """Read Windows client bundles when the Ark-Models snapshot lacks a model."""

    def __init__(self):
        self.base = None
        self.entries = {}
        self.models = {}

    def load(self, character: str, folder: str):
        if self.base is None:
            self.base, entries = client_assets("Windows")
            self.entries = {entry["name"]: entry for entry in entries}
        key = f"{folder}/{character}.ab"
        if key not in self.models:
            entry = self.entries.get(key)
            self.models[key] = ({
                asset.peek_name().lower(): asset
                for asset in unity_bundle(self.base, entry).objects
                if asset.type.name in ("TextAsset", "Texture2D")
                and asset.container and asset.container.startswith("dyn/building/vault/characters/")
            } if entry else {})
        return self.models[key]

    def export(self, character: str, building_id: str, destination: Path):
        from PIL import Image

        stem = f"build_{building_id}"
        for folder in ("chararts", "skinpack"):
            assets = self.load(character, folder)
            if stem + ".skel" not in assets:
                continue
            skeleton = assets[stem + ".skel"].read().m_Script.encode("utf-8", errors="surrogateescape")
            atlas = assets[stem + ".atlas"].read().m_Script
            texture = atlas.lstrip("\ufeff\r\n").splitlines()[0].strip()
            if Path(texture).name != texture or Path(texture).suffix.lower() != ".png":
                raise ValueError(f"{building_id}: unexpected texture path {texture}")
            destination.mkdir(parents=True, exist_ok=True)
            (destination / "model.skel").write_bytes(skeleton)
            (destination / "model.atlas").write_text(atlas, encoding="utf-8", newline="\n")
            image = assets[Path(texture).stem.lower()].read().image.convert("RGBA").convert("RGBa")
            # ArkPet expects the on-disk texture bytes to already be premultiplied.
            Image.frombytes("RGBA", image.size, image.tobytes()).save(destination / texture)
            return
        raise ValueError(f"{character}: building model {building_id} is unavailable")


def copy_portrait(game_data, revision, portrait_id, destination):
    source = game_data / "portrait" / (portrait_id + ".png")
    destination.parent.mkdir(parents=True, exist_ok=True)
    if source.is_file():
        copyfile(source, destination)
        return
    if not revision:
        raise FileNotFoundError(source)
    destination.write_bytes(download(f"{GAME_DATA}/{revision}/portrait/{quote(portrait_id, safe='')}.png"))


def import_models(args, operators):
    skins = read_table(args.game_data, args.resource_revision, "skin_table")["charSkins"]
    records = read_json(args.ark_models / "models_data.json")["data"]
    local_models = {
        record["assetId"].removeprefix("build_").lower(): (key, record["assetList"])
        for key, record in records.items()
        if record["type"] == "Operator" and record["style"] in ("BuildingDefault", "BuildingSkin")
    }
    cosmetics = {}
    for skin in skins.values():
        if "@" in skin["skinId"] and skin.get("buildingId"):
            cosmetics.setdefault(skin["skinId"].split("@", 1)[0], []).append(skin)

    client = ClientModels()
    counts = Counter()
    for character, info in sorted(operators.items()):
        identifier = pack_id(character)
        directory = args.character_directory / identifier
        outfits = []
        built = {}

        def add_outfit(outfit_id, label, portrait_id, model_owner, building_id):
            building_id = building_id.lower()
            if building_id not in built:
                destination = directory / "models" / outfit_id
                if building_id in local_models:
                    copy_model(args.ark_models, local_models[building_id], destination)
                else:
                    client.export(model_owner, building_id, destination)
                built[building_id] = outfit_id
            copy_portrait(args.game_data, args.resource_revision, portrait_id, directory / "portraits" / (outfit_id + ".png"))
            outfits.append({"id": outfit_id, "displayName": label, "modelId": built[building_id]})

        add_outfit("default", "預設造型", skins[character + "#1"]["portraitId"], character, character)
        if elite := skins.get(character + "#2"):
            add_outfit("elite-2", "精英二立繪", elite["portraitId"], character, character)

        forms = AMIYA_FORMS if character == "char_002_amiya" else {}
        for form, (outfit_id, label) in forms.items():
            skin = skins[form + "#2"]
            add_outfit(outfit_id, label, skin["portraitId"], form, skin["buildingId"])

        for owner in (character, *forms):
            for skin in sorted(cosmetics.get(owner, []), key=lambda entry: entry["buildingId"]):
                building_id = skin["buildingId"]
                suffix = building_id.removeprefix(owner + "_").lower()
                outfit_id = re.sub(r"[^a-z0-9]+", "-", suffix).strip("-")
                display = skin["displaySkin"]
                label = display["skinName"] or display["skinGroupName"]
                if identifier == "hoolheyak":
                    outfit_id, label = HOOLHEYAK_OUTFITS.get(outfit_id, (outfit_id, label))
                add_outfit(outfit_id, label, skin["portraitId"], owner, building_id)

        ids = {outfit["id"] for outfit in outfits}
        if len(ids) != len(outfits) or len(outfits) > 16 or not all(re.fullmatch(r"[a-z0-9][a-z0-9-]{0,39}", key) for key in ids):
            raise ValueError(f"{character}: invalid outfit identifiers or count")
        write_json(directory / "character.json", {
            "schemaVersion": 2, "id": identifier, "displayName": "霍爾海雅" if identifier == "hoolheyak" else info["name"],
            "defaultOutfitId": "default", "rarity": TIERS[info["rarity"]], "outfits": outfits,
        })
        counts.update({"characters": 1, "outfits": len(outfits), "models": len(built)})
    print(dict(counts), flush=True)


def voice_lines(table: dict):
    lines = {}
    for entry in table["charWords"].values():
        match = VOICE_LINE.fullmatch(entry.get("voiceAsset") or "")
        subtitle = (entry.get("voiceText") or "").strip()
        if match and subtitle:
            character, line = match.groups()
            lines.setdefault(character, {})[line.lower()] = subtitle
    return lines


def import_subtitles(operators, voice_directory, cn_table):
    cn = voice_lines(cn_table)
    localized = {
        language: voice_lines(json.loads(download(f"{base}/gamedata/excel/charword_table.json")))
        for language, base in SUBTITLE_SOURCES.items()
    }
    traditional = OpenCC("s2twp")
    for character in operators:
        official_tw = localized["zh-TW"].get(character, {})
        tw = {line: traditional.convert(value) for line, value in cn.get(character, {}).items() if line not in official_tw}
        for language, lines in (("zh-TW", tw | official_tw), ("ja", localized["ja"].get(character, {}))):
            if lines:
                write_json(voice_directory / pack_id(character) / language / "subtitles.json", dict(sorted(lines.items())))


def import_voice(base: str, entry: dict, language: str, directory: Path):
    import lameenc

    directory.mkdir(parents=True, exist_ok=True)
    marker = directory / ".bundle.json"
    if marker.is_file():
        previous = read_json(marker)
        if previous["md5"] == entry["md5"] and all((directory / name).is_file() for name in previous["files"]):
            return len(previous["files"])
    clips = {}
    for asset in unity_bundle(base, entry).objects:
        if asset.type.name != "AudioClip":
            continue
        clip = asset.read()
        line = clip.m_Name.lower()
        if not re.fullmatch(r"cn_\d{3}", line):
            continue
        (sample,) = clip.samples.values()
        with wave.open(BytesIO(sample), "rb") as wav:
            if wav.getsampwidth() != 2 or line in clips:
                raise ValueError(f'{entry["name"]}: invalid audio for {line}')
            channels = wav.getnchannels()
            encoder = lameenc.Encoder()
            encoder.set_bit_rate(64 if channels == 1 else 112)
            encoder.set_in_sample_rate(wav.getframerate())
            encoder.set_channels(channels)
            encoder.set_quality(2)
            clips[line + ".mp3"] = encoder.encode(wav.readframes(wav.getnframes())) + encoder.flush()
    if not clips:
        raise ValueError(f'{entry["name"]}: no ArkPet-compatible clips in {language}')
    for name, data in clips.items():
        (directory / name).write_bytes(data)
    if marker.is_file():
        for obsolete in set(previous["files"]) - clips.keys():
            (directory / obsolete).unlink(missing_ok=True)
    write_json(marker, {"md5": entry["md5"], "files": sorted(clips)})
    return len(clips)


def import_voices(operators, voice_directory, workers):
    base, entries = client_assets("Android")
    jobs = []
    coverage = {language: set() for language in VOICE_FOLDERS.values()}
    for entry in entries:
        match = VOICE_BUNDLE.fullmatch(entry["name"])
        if match and match[2] in operators:
            language = VOICE_FOLDERS[match[1]]
            jobs.append((entry, language, voice_directory / pack_id(match[2]) / language))
            coverage[language].add(match[2])
    print(f"Importing {len(jobs)} voice bundles from {base}.", flush=True)
    counts = Counter()
    errors = []
    with ProcessPoolExecutor(max_workers=workers) as pool:
        futures = {pool.submit(import_voice, base, entry, language, path): (entry["name"], language)
                   for entry, language, path in jobs}
        for index, future in enumerate(as_completed(futures), 1):
            name, language = futures[future]
            try:
                counts[language] += future.result()
            except Exception as error:
                errors.append(name)
                print(f"{name}: {error}", flush=True)
            if index % 50 == 0 or index == len(jobs):
                print(f"{index}/{len(jobs)} bundles, {dict(counts)} clips", flush=True)
    if errors:
        raise RuntimeError(f"Failed to process {len(errors)} voice bundles")
    for language, characters in coverage.items():
        print(f"{language}: {len(characters)} operators have audio bundles")


def supplement_voices(operators, voice_directory, previous_release, mirrors):
    ids = {pack_id(character) for character in operators}
    counts = Counter()
    for language in VOICE_FOLDERS.values():
        sources = []
        if previous_release:
            sources.append((previous_release / f"ArtPet-voice-{language}.zip", False))
        if language in mirrors:
            sources.append((mirrors[language], True))
        for path, mirror in sources:
            with ZipFile(path) as archive:
                for member in archive.infolist():
                    parts = member.filename.split("/")
                    if mirror and len(parts) == 3 and parts[1] in operators:
                        identifier, name = pack_id(parts[1]), parts[2]
                    elif not mirror and len(parts) == 4 and parts[0] == "voices" and parts[2] == language:
                        identifier, name = parts[1], parts[3]
                    else:
                        continue
                    if identifier not in ids or not re.fullmatch(r"cn_\d{3}\.mp3", name):
                        continue
                    target = voice_directory / identifier / language / name
                    if target.is_file():
                        continue
                    data = archive.read(member)
                    if len(data) < 10 or not (data.startswith(b"ID3") or (data[0] == 255 and data[1] & 224 == 224)):
                        raise ValueError(f"{path}: invalid MP3 {member.filename}")
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(data)
                    counts[language] += 1
    if counts:
        print(f"Supplementary clips: {dict(counts)}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-data", type=Path, default=ROOT / "ArknightsGameResource")
    parser.add_argument("--resource-revision", help="Read the source tables and missing portraits from this Git revision.")
    parser.add_argument("--ark-models", type=Path, default=ROOT / "Ark-Models")
    parser.add_argument("--character-directory", type=Path, default=ROOT / "local-data/release-characters")
    parser.add_argument("--voice-directory", type=Path, default=ROOT / "local-data/voices")
    parser.add_argument("--previous-release", type=Path, help="Reuse additional clips from the previous ArkPet release.")
    parser.add_argument("--voice-mirror", action="append", nargs=2, default=[], metavar=("LANGUAGE", "ZIP"),
                        help="Fill missing clips from an upstream voice ZIP, for ja or zh-CN.")
    parser.add_argument("--only", choices=("models", "voices"))
    parser.add_argument("--workers", type=int, default=12, help="Number of parallel voice import workers.")
    args = parser.parse_args()
    if args.workers < 1:
        parser.error("--workers must be positive")
    mirrors = {language: Path(path) for language, path in args.voice_mirror}
    if mirrors.keys() - set(VOICE_FOLDERS.values()):
        parser.error("--voice-mirror language must be ja or zh-CN")
    table = read_table(args.game_data, args.resource_revision, "character_table")
    operators = {key: value for key, value in table.items()
                 if key.startswith("char_") and value["rarity"] in TIERS and not value.get("isNotObtainable")}
    print(dict(sorted(Counter(TIERS[info["rarity"]] for info in operators.values()).items())), flush=True)
    if args.only != "voices":
        import_models(args, operators)
    if args.only != "models":
        import_voices(operators, args.voice_directory, args.workers)
        supplement_voices(operators, args.voice_directory, args.previous_release, mirrors)
        import_subtitles(operators, args.voice_directory, read_table(args.game_data, args.resource_revision, "charword_table"))


if __name__ == "__main__":
    main()
