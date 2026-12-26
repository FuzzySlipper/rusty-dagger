"""Local sources and browser URLs for the authoring catalog."""

import json
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import quote, unquote

CMS = Path(__file__).resolve().parent
REPO = CMS.parents[1]
BASE_PAYLOAD = REPO / "content/worldrpg/packs/daggerfall.base/payload.json"
MODEL_CATEGORIES = CMS / "model-categories.json"
DEFAULT_NPCS = REPO / "local/art/reference/npc"
DEFAULT_MERGES = REPO / "src/Daggerfall.Source.Tool/ReferenceExports/NpcReferenceMerges.json"
CHARACTERS_PATH = "local/art/generated/people/dagger-characters"
STAGE_MOUNT = "/generated/people/dagger-characters/"
# The finished card-and-mesh bodies splat-finals.py packs for the game, a folder npc-NNN each.
SPLAT_FINALS = Path("/mnt/den-nas-backup/data/rusty-dagger/assets/splat-people-finals")
FINALS_MOUNT = "/media/splat-finals/"
ART_PACK_MOUNT = "/media/art-pack/"
# The plugin module Studio loads (`uiModule` in asset-studio.json), built by the server from web/.
PLUGIN_MOUNT = "/plugin/"
# Where web/'s `npm run build` writes that module (generated, git-ignored), beside this code whatever data --repo names.
PLUGIN_MODULE = REPO / "local/authoring/cms-plugin"
ART_PACK_PATH = "worldrpg/packs/daggerfall.art-replacements/"


def read_json(path, default):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8"))
    except FileNotFoundError:
        return default


@dataclass(frozen=True)
class Library:
    npcs: Path
    character_root: Path | None = None
    repo: Path = REPO
    people_pack_root: Path | None = None
    world_blocks_root: Path | None = None
    world_shared_root: Path | None = None
    world_classic_shared_root: Path | None = None
    imported_payload_path: Path | None = None
    art_pack_dir: Path | None = None
    packs_dir: Path | None = None
    arena2_dir: Path | None = None
    atlas_dir: Path | None = None
    maps_dir: Path | None = None
    splat_finals: Path | None = None

    @property
    def atlas_root(self):
        return self.atlas_dir or (self.repo / "local/build/import/staging/worldrpg/media/atlas")

    @property
    def maps_root(self):
        return self.maps_dir or (self.repo / "local/build/import/staging/worldrpg/media/maps")

    @property
    def packs_root(self):
        return self.packs_dir or (self.repo / "content/worldrpg/packs")

    @property
    def arena2(self):
        return self.arena2_dir or (self.repo / "local/inputs/arena2")

    @property
    def base_payload(self):
        return self.repo / "content/worldrpg/packs/daggerfall.base/payload.json"

    @property
    def imported_payload(self):
        return self.imported_payload_path or (self.repo / "local/build/import/staging/worldrpg/payloads/daggerfall.imported.json")

    @property
    def art_pack_root(self):
        return self.art_pack_dir or (self.repo / "content/worldrpg/packs/daggerfall.art-replacements")

    @property
    def people_pack(self):
        return self.people_pack_root or (self.repo / "content/worldrpg/packs/daggerfall.people")

    @property
    def world_blocks(self):
        return self.world_blocks_root or (self.repo / "local/build/import/staging/worldrpg/imports/world-blocks")

    @property
    def world_shared(self):
        return self.world_shared_root or (self.repo / "local/build/import/staging/worldrpg/imports/shared")

    @property
    def world_classic_shared(self):
        return self.world_classic_shared_root or (self.repo / "local/build/import/classic-art/worldrpg/imports/shared")

    @property
    def mobiles(self):
        return self.repo / "local/art/reference/daggerfall-mobile-idle-unmirrored-r01"

    @property
    def flora(self):
        return self.repo / "local/art/review/flora"

    @property
    def scenery(self):
        return self.repo / "local/art/reference/scenery"

    @property
    def surfaces(self):
        return self.repo / "local/art/reference/surfaces"

    @property
    def art_payload(self):
        return self.art_pack_root / "payload.json"

    @property
    def model_notes(self):
        return self.repo / "authoring/ledger/models-notes.json"

    @property
    def music_sources(self):
        return self.repo / "authoring/tools/music/sources.tsv"

    @property
    def classic_media(self):
        return self.repo / "local/build/import/staging/worldrpg/imports/shared/media/classic/manifest.json"

    @property
    def npc_chart_script(self):
        return self.repo / "src/Daggerfall.Source.Tool/ReferenceExports/NpcReferenceChart.js"

    @property
    def merge_script(self):
        return self.repo / "scripts/apply-npc-merges.py"


    @property
    def characters(self):
        return self.character_root or self.repo / CHARACTERS_PATH

    @property
    def turnarounds(self):
        """One turnaround reference per classic character (mobile-N, its video and orbit views)."""
        return self.repo / "local/art/reference/dagger-character"

    @property
    def mounts(self):
        return {
            "/media/npc/": self.npcs,
            "/media/classic/": self.mobiles,
            "/media/flora/": self.flora,
            "/media/scenery/": self.scenery,
            "/media/surfaces/": self.surfaces,
            STAGE_MOUNT: self.characters,
            **({FINALS_MOUNT: self.splat_finals} if self.splat_finals else {}),
            "/media/turnarounds/": self.turnarounds,
            "/media/world-geometry/": (self.world_shared / "geometry", self.world_classic_shared / "geometry"),
            "/media/world-materials/": (
                self.world_shared / "media/dungeon/materials",
                self.world_classic_shared / "media/dungeon/materials",
            ),
            "/media/world-billboards/": (
                self.world_shared / "media/dungeon/billboards",
                self.world_classic_shared / "media/dungeon/billboards",
            ),
            "/media/world-terrain/": (
                self.world_shared / "media/dungeon/terrain",
                self.world_classic_shared / "media/dungeon/terrain",
            ),
            ART_PACK_MOUNT: self.art_pack_root,
            "/media/atlas/": self.atlas_root,
            PLUGIN_MOUNT: PLUGIN_MODULE,
            "/media/maps/": self.maps_root,
        }


def asset_url(mount, relative):
    return mount + quote(str(relative), safe="/")


def art_pack_file(url):
    """An art pack mount URL as the project path Studio's catalog names the file by."""
    return "content/" + ART_PACK_PATH + unquote(url.removeprefix(ART_PACK_MOUNT))


def art_pack_url(path):
    """A payload path (worldrpg/packs/daggerfall.art-replacements/...) under the CMS's art pack mount."""
    if not path or not isinstance(path, str):
        return None
    return asset_url(ART_PACK_MOUNT, path.removeprefix(ART_PACK_PATH).lstrip("/"))


def file_link(root, mount, relative):
    if not relative:
        return None
    file = (root / relative).resolve()
    if file.is_relative_to(root.resolve()) and file.is_file():
        return asset_url(mount, relative)
    return None
