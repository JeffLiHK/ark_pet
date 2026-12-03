"""Import the Ark-Models enemy roster into ArkPet's Spine character packs."""

from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
import re
from shutil import copyfile

from opencc import OpenCC

ROOT = Path(__file__).resolve().parents[1]
ENEMY_ID = re.compile(r"enemy_[a-z0-9_]+")


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def model_source(folder: Path, record: dict) -> tuple[Path, Path]:
    files = record.get("assetList", {})
    atlas = folder / files.get(".atlas", "")
    if not atlas.is_file():
        (atlas,) = folder.glob("*.atlas")
    skeleton = files.get(".skel")
    if isinstance(skeleton, list):
        # Some bundles include a secondary skeleton for an effect, without its own atlas.
        skeleton = atlas.with_suffix(".skel").name
        if skeleton not in files[".skel"]:
            raise ValueError(f"{folder}: no skeleton matching {atlas.name}")
    if not skeleton:
        (skeleton_path,) = folder.glob("*.skel")
        return atlas, skeleton_path
    return atlas, folder / skeleton


def copy_model(source: tuple[Path, Path], destination: Path, alternate_texture: Path | None = None):
    atlas, skeleton = source
    contents = atlas.read_text(encoding="utf-8-sig")
    lines = contents.splitlines()
    pages = [line.strip() for index, line in enumerate(lines)
             if line.strip() and (index == 0 or not lines[index - 1].strip())]
    if not pages or any(Path(page).name != page or not page.lower().endswith(".png") for page in pages):
        raise ValueError(f"{atlas}: invalid texture pages")

    destination.mkdir(parents=True, exist_ok=True)
    for page in pages:
        texture = alternate_texture if alternate_texture is not None and page == atlas.with_suffix(".png").name else atlas.parent / page
        copyfile(texture, destination / page)
    copyfile(skeleton, destination / "model.skel")
    (destination / "model.atlas").write_text(contents, encoding="utf-8")


def game_value(data: dict, field: str):
    value = data.get(field, {})
    return value.get("m_value") if value.get("m_defined") else None


def import_enemies(models: Path, game_data: Path, destination: Path):
    index = read_json(models / "models_data.json")
    model_root = models / index["storageDirectory"]["Enemy"]
    records = {record["assetId"].lower(): record for record in index["data"].values() if record["type"] == "Enemy"}
    data = read_json(game_data / "gamedata/levels/enemydata/enemy_database.json")
    database = {entry["key"].lower(): entry["value"][0]["enemyData"] for entry in data["enemies"]}
    handbook = read_json(game_data / "gamedata/excel/enemy_handbook_table.json")["enemyData"]
    translation = OpenCC("s2twp")

    # Some model folders are present in Ark-Models but absent from its index.
    sources = {f"enemy_{atlas.parent.name.lower()}": model_source(
        atlas.parent, records.get(f"enemy_{atlas.parent.name.lower()}", {}))
        for atlas in model_root.glob("*/*.atlas")}
    if not sources:
        raise ValueError(f"No enemy models found in {model_root}")
    alternate_textures = {}
    if "enemy_1286_dumcy" in sources and "enemy_1286_dumcy_2" not in sources:
        # The squad leader shares the soldier's atlas coordinates with its own texture and skeleton.
        atlas, _ = sources["enemy_1286_dumcy"]
        alternate = atlas.with_name(atlas.stem + "$0")
        if alternate.with_suffix(".skel").is_file() and alternate.with_suffix(".png").is_file():
            sources["enemy_1286_dumcy_2"] = (atlas, alternate.with_suffix(".skel"))
            alternate_textures["enemy_1286_dumcy_2"] = alternate.with_suffix(".png")

    counts = Counter()
    for enemy_id in sorted(records.keys() | database.keys() | sources.keys()):
        if not ENEMY_ID.fullmatch(enemy_id):
            raise ValueError(f"Invalid enemy ID: {enemy_id}")
        game_entry = database.get(enemy_id, {})
        prefab = enemy_id
        visited = set()
        while prefab and prefab not in sources and prefab not in visited:
            visited.add(prefab)
            prefab = (game_value(database.get(prefab, {}), "prefabKey") or "").lower()
        if prefab not in sources:
            counts["no Spine model"] += 1
            continue

        base_id = sources[prefab][0].stem
        entry = handbook.get(enemy_id, {})
        name = (entry.get("name") or game_value(game_entry, "name") or records.get(enemy_id, {}).get("name")
                or records.get(base_id, {}).get("name") or enemy_id)
        if level := entry.get("enemyLevel"):
            is_boss = level == "BOSS"
        elif (level_type := game_value(game_entry, "levelType")) is not None:
            is_boss = level_type == 2
        else:
            is_boss = records.get(enemy_id, records.get(base_id, {})).get("skinGroupId") == "EnemyBoss"

        character_id = enemy_id.replace("_", "-")
        directory = destination / character_id
        copy_model(sources[prefab], directory / "models" / "default", alternate_textures.get(prefab))
        for portrait_id in dict.fromkeys((enemy_id, prefab, base_id)):
            portrait = game_data / "enemy" / f"{portrait_id}.png"
            if portrait.is_file():
                target = directory / "portraits" / "default.png"
                target.parent.mkdir(parents=True, exist_ok=True)
                copyfile(portrait, target)
                break

        unit_type = "enemy-boss" if is_boss else "enemy-other"
        definition = {
            "schemaVersion": 2,
            "id": character_id,
            "displayName": translation.convert(name),
            "defaultOutfitId": "default",
            "unitType": unit_type,
            "outfits": [{"id": "default", "displayName": "預設造型", "modelId": "default"}],
        }
        (directory / "character.json").write_text(
            json.dumps(definition, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        counts[unit_type] += 1
    print(dict(counts))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ark-models", type=Path, default=ROOT / "Ark-Models")
    parser.add_argument("--game-data", type=Path, default=ROOT / "ArknightsGameResource")
    parser.add_argument("--character-directory", type=Path, default=ROOT / "local-data/enemy-characters")
    args = parser.parse_args()
    import_enemies(args.ark_models, args.game_data, args.character_directory)


if __name__ == "__main__":
    main()
