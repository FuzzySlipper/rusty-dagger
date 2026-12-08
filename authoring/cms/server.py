#!/usr/bin/env python3
"""Serve the Rusty Dagger authoring workspace on the LAN."""

import argparse
from datetime import datetime, timezone
from http import HTTPStatus
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import shutil
import sqlite3
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import threading
import time
from urllib.parse import unquote, urlsplit

from cache import FileCache
import actors_catalog as actors_catalog_module
from actors_catalog import ActorsCatalogStore
import blocks as blocks_module
from blocks import WorldBlocksStore
import catalog as catalog_module
from catalog import CatalogStore
import concepts as concepts_module
from concepts import MEDIA, ConceptStore
from library import (
    CMS, DEFAULT_CHARACTERS, DEFAULT_CONCEPTS, DEFAULT_MERGES, DEFAULT_NPCS, DEFAULT_REVIEWS, REPO, Library,
)
import locations as locations_module
from locations import LocationsStore
import world_appearance as world_appearance_module
from world_appearance import WorldAppearanceStore
import world_atlas as world_atlas_module
from world_atlas import WorldAtlasStore
import variants as variants_module
from variants import WorldVariantsStore
from packs import PackStore
import people_curation as people_curation_module
import people_pack as people_pack_module
from people_pack import PeoplePackStore
from pipelines import STAGES, stage_row
import puppet_studio as puppet_studio_module
from puppet_studio import PuppetStudioHost
from review_media import revision, stage_assets, stage_info
import reviews as reviews_module
from reviews import ReviewStore, Reviews
from router import Response, Router

WEB = CMS / "web"
_PROCESS_STARTED_AT = datetime.now(timezone.utc).isoformat()
_PROCESS_STARTED_MONO = time.monotonic()


def _git_head(repo: Path) -> tuple[str | None, str | None]:
    if not (repo / ".git").exists():
        return None, None
    try:
        proc = subprocess.run(
            ["git", "log", "-1", "--format=%h%n%s"],
            cwd=repo, capture_output=True, text=True, timeout=5,
        )
    except (OSError, subprocess.SubprocessError):
        return None, None
    if proc.returncode != 0:
        return None, None
    lines = proc.stdout.splitlines()
    return (lines[0].strip() if lines else None), (lines[1].strip() if len(lines) > 1 else None)


def _den_serve_executable() -> str | None:
    found = shutil.which("den-serve")
    if found:
        return found
    candidate = Path.home() / ".local/bin/den-serve"
    return str(candidate) if candidate.is_file() else None


class Workspace:
    """Composition root connecting the local library, caches, pack I/O, and domain stores."""

    def __init__(self, library, links, merges, review_store=None, concept_store=None, cache=None, packs=None, restart_runner=None):
        self.library = library
        self.links = links
        self.merges = merges
        self.review_store = review_store
        self.concept_store = concept_store
        self.cache = cache if cache is not None else FileCache()
        self.packs = packs if packs is not None else PackStore(self.cache)
        self._restart_runner = restart_runner
        self._launch_commit, self._launch_subject = _git_head(library.repo)
        self.catalog_store = CatalogStore(library, links, self.cache, self.packs)
        self.people_pack = PeoplePackStore(library, self.cache, self.packs)
        self.actors_catalog = ActorsCatalogStore(library, self.cache, self.packs, self.people_pack)
        self.world_blocks = WorldBlocksStore(library, self.cache, self.people_pack)
        self.locations = LocationsStore(library, self.cache, self.world_blocks, self.people_pack)
        self.world_appearance = WorldAppearanceStore(library, self.cache)
        self.world_atlas = WorldAtlasStore(library, self.cache, self.locations, self.people_pack)
        self.world_variants = WorldVariantsStore(library, self.cache, self.packs)
        self.puppet_studio = PuppetStudioHost(library.repo, library.character_root, library.pipeline)

    def catalog(self):
        return self.catalog_store.catalog()

    def concept_subject(self, catalog, key):
        id = catalog.resolve(key)
        row = catalog.subjects.get(id)
        if not row:
            return None
        # Concept art filed under any earlier id of the character stays its own.
        aliases = tuple(old for old, target in catalog.aliases.items() if target == id and old != id)
        subject = catalog.summary(id, row)
        return {key: subject[key] for key in ("id", "name", "classic", "classicUrl")}, aliases

    def character(self, key):
        catalog = self.catalog()
        subject = catalog.get(key)
        if subject and self.concept_store:
            _, aliases = self.concept_subject(catalog, subject["id"])
            stage = self.concept_store.stage(subject["id"], aliases)
            subject["conceptStage"] = {"count": len(stage["candidates"]), "approved": stage["approved"],
                                      "conflict": stage["conflict"]}
        if subject and subject.get("category") == "people":
            subject["peoplePack"] = self.people_pack.usage_for_npc(subject["id"], catalog, self.concept_store)
            subject["factionUsage"] = people_curation_module.faction_usage_for(subject["id"], catalog, subject.get("aliases") or ())
        if subject and subject.get("category") in ("people", "creatures"):
            subject["actorRecords"] = self.actors_catalog.usage_for_art(subject["id"], catalog)
        return subject

    def concept_stage(self, key):
        resolved = self.concept_subject(self.catalog(), key)
        if resolved:
            subject, aliases = resolved
            return self.concept_store.stage(subject["id"], aliases) | subject
        return None

    def concept_stages(self):
        """Every character's concept stage under its current id, with art filed under its earlier ids."""
        catalog = self.catalog()
        stages = {}
        for key in self.concept_store.subjects() if self.concept_store else ():
            resolved = self.concept_subject(catalog, key)
            if resolved and resolved[0]["id"] not in stages:
                subject, aliases = resolved
                stages[subject["id"]] = self.concept_store.stage(subject["id"], aliases) | subject
        return list(stages.values())

    def concept_action(self, key, action, body):
        resolved = self.concept_subject(self.catalog(), key)
        if not resolved:
            raise ValueError("Unknown character.")
        subject, aliases = resolved
        id = subject["id"]
        if action == "candidates":
            return self.concept_store.submit(id, body, aliases=aliases)
        if not isinstance(body, dict):
            raise ValueError("Choose one candidate to approve.")
        if action == "unapprove":
            return self.concept_store.unapprove(id, aliases, body.get("view")) | subject
        return self.concept_store.approve(id, aliases, body.get("candidate"), body.get("view", "front")) | subject

    def reviews(self):
        return Reviews(self.review_store, self.catalog().aliases, lambda category, id: revision(self.library, category, id))

    def overview(self):
        catalog = self.catalog()
        concepts = [{"id": stage["id"], "name": stage["name"], "count": len(stage["candidates"]),
                     "approved": stage["approved"]["name"] if stage["approved"] else None}
                    for stage in self.concept_stages()]
        overview = self.catalog_store.overview()
        overview["people"] = people_curation_module.enrich_people_rows(
            overview["people"], catalog, self.concept_store, self.people_pack,
        )
        return overview | {
            "reviews": self.reviews().list(),
            "conceptStages": concepts,
            "peoplePack": self.people_pack.summary_counts(catalog, self.concept_store),
            "worldBlocks": self.world_blocks.summary_counts(),
            "locations": self.locations.summary_counts(),
        }

    def stage_review(self, pipeline, stage):
        info = stage_info(self.library, pipeline, stage)
        if not info:
            return None
        character, state = info
        return {
            "pipeline": pipeline, "character": character.get("name", pipeline),
            "stage": stage_row(stage, STAGES[stage], state) | {"revision": state.get("updated") or "unrecorded"},
            "assets": stage_assets(self.library, pipeline, stage, state),
        }

    def update_links(self, key, body):
        identity = self.catalog_store.update_links(key, body)
        return self.character(identity)

    def run_npc_ledger_action(self, candidate):
        with TemporaryDirectory(prefix="dagger-authoring-merge-") as directory:
            file = Path(directory) / "npc-merge-candidate.json"
            file.write_text(json.dumps(candidate), encoding="utf-8")
            process = subprocess.run(
                ["python3", str(self.library.merge_script), str(file),
                 "--output", str(self.library.npcs), "--merges", str(self.merges)],
                cwd=self.library.repo, capture_output=True, text=True,
            )
        if process.returncode:
            raise ValueError((process.stderr or process.stdout).strip() or "The NPC chart rebuild failed.")
        self.cache.invalidate()
        return {"message": "NPC chart updated."}

    def merge_npcs(self, candidate):
        self.run_npc_ledger_action(candidate)
        return {"message": "NPC merge applied."}

    def authoring_git_status(self):
        """Report uncommitted changes on git-tracked files the CMS edits directly."""
        repo = self.library.repo
        if not (repo / ".git").exists():
            return {"gitAvailable": False, "modified": []}
        tracked_targets = []
        for path in (self.library.people_pack, self.library.packs_root, self.links, self.merges):
            try:
                rel = path.resolve().relative_to(repo.resolve()).as_posix()
                if rel not in tracked_targets:
                    tracked_targets.append(rel)
            except ValueError:
                continue
        if not tracked_targets:
            return {"gitAvailable": True, "modified": []}
        try:
            proc = subprocess.run(
                ["git", "status", "--porcelain", "--", *tracked_targets],
                cwd=repo, capture_output=True, text=True, timeout=5,
            )
        except (OSError, subprocess.SubprocessError):
            return {"gitAvailable": False, "modified": []}
        if proc.returncode != 0:
            return {"gitAvailable": False, "modified": []}
        modified = []
        for line in proc.stdout.splitlines():
            if len(line) >= 4:
                code = line[:2].strip() or "M"
                file_path = line[3:].strip()
                modified.append({"status": code, "path": file_path})
        return {"gitAvailable": True, "modified": modified}

    def _den_serve_project(self) -> tuple[str | None, str | None, Path]:
        cms_dir = self.library.repo / "authoring/cms"
        config_path = cms_dir / ".den-serve.json"
        den_serve = _den_serve_executable()
        if not den_serve or not config_path.is_file():
            return None, None, cms_dir
        try:
            cfg = json.loads(config_path.read_text(encoding="utf-8"))
            project = cfg.get("project") if isinstance(cfg, dict) else None
            if isinstance(project, str) and project.strip():
                return den_serve, project.strip(), cms_dir
        except (OSError, ValueError):
            pass
        return None, None, cms_dir

    def service_status(self):
        current_commit, current_subject = _git_head(self.library.repo)
        den_serve, project, cms_dir = self._den_serve_project()
        stale = bool(self._launch_commit and current_commit and self._launch_commit != current_commit)
        return {
            "service": "Rusty Dagger Authoring",
            "pid": os.getpid(),
            "startedAt": _PROCESS_STARTED_AT,
            "uptimeSeconds": round(max(0.0, time.monotonic() - _PROCESS_STARTED_MONO), 1),
            "launchCommit": self._launch_commit,
            "launchSubject": self._launch_subject,
            "currentCommit": current_commit,
            "currentSubject": current_subject,
            "stale": stale,
            "restartStrategy": "den-serve" if (den_serve and project) else "exec",
            "denServeProject": project,
            "repoRoot": str(self.library.repo),
            "cmsRoot": str(cms_dir),
            "git": self.authoring_git_status(),
        }

    def trigger_restart(self):
        pid = os.getpid()
        if self._restart_runner is not None:
            self._restart_runner()
            return {
                "restarting": True,
                "strategy": "custom",
                "pid": pid,
                "message": "Restart scheduled.",
            }

        den_serve, project, cms_dir = self._den_serve_project()
        if den_serve and project:
            def _run_den_serve():
                subprocess.Popen(
                    [den_serve, "restart", project, "-repo", str(cms_dir)],
                    cwd=str(cms_dir),
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                    start_new_session=True,
                )

            timer = threading.Timer(0.25, _run_den_serve)
            timer.daemon = True
            timer.start()
            return {
                "restarting": True,
                "strategy": "den-serve",
                "pid": pid,
                "message": f"Scheduled restart via den-serve ({project}).",
            }

        def _run_exec():
            os.execv(sys.executable, [sys.executable, *sys.argv])

        timer = threading.Timer(0.25, _run_exec)
        timer.daemon = True
        timer.start()
        return {
            "restarting": True,
            "strategy": "exec",
            "pid": pid,
            "message": "Scheduled in-place server restart.",
        }


def create_router(workspace: Workspace) -> Router:
    """Assemble the CMS route table from each domain module."""
    router = Router()

    router.get("/health", lambda _req: {"service": "Rusty Dagger Authoring"})
    router.get("/api/workspace/status", lambda _req: workspace.authoring_git_status())
    router.get("/api/workspace/service", lambda _req: workspace.service_status())
    router.post(
        "/api/workspace/restart",
        lambda _req: Response(
            json.dumps(workspace.trigger_restart()).encode("utf-8"),
            HTTPStatus.ACCEPTED,
            "application/json; charset=utf-8",
        ),
    )

    def npc_chart_html(_req):
        page = (workspace.library.npcs / "index.html").read_text(encoding="utf-8")
        page = page.replace("<body>", '<body data-merge-endpoint="/api/npcs/merge">', 1)
        page = page.replace("<header>", '<header><nav><a href="/#people">Authoring workspace</a></nav>', 1)
        return Response(page.encode("utf-8"), HTTPStatus.OK, "text/html; charset=utf-8")

    def npc_chart_script(_req):
        return Response(workspace.library.npc_chart_script.read_bytes(), HTTPStatus.OK, "application/javascript; charset=utf-8")

    router.get("/media/npc/", npc_chart_html)
    router.get("/media/npc/index.html", npc_chart_html)
    router.get("/media/npc/filter.js", npc_chart_script)

    catalog_module.register_routes(router, workspace)
    reviews_module.register_routes(router, workspace)
    concepts_module.register_routes(router, workspace)
    people_pack_module.register_routes(router, workspace)
    actors_catalog_module.register_routes(router, workspace)
    people_curation_module.register_routes(router, workspace)
    blocks_module.register_routes(router, workspace)
    locations_module.register_routes(router, workspace)
    world_appearance_module.register_routes(router, workspace)
    world_atlas_module.register_routes(router, workspace)
    variants_module.register_routes(router, workspace)
    puppet_studio_module.register_routes(router, workspace.puppet_studio)
    return router


class Handler(SimpleHTTPRequestHandler):
    workspace: Workspace
    router: Router

    def end_headers(self):
        self.send_header("Cache-Control", "no-cache")
        super().end_headers()

    def send_data(self, data, content_type, status=HTTPStatus.OK, headers=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(data)

    def json_response(self, data, status=HTTPStatus.OK):
        self.send_data(json.dumps(data).encode("utf-8"), "application/json; charset=utf-8", status)

    def translate_path(self, path):
        path = unquote(urlsplit(path).path)
        mounts = dict(self.workspace.library.mounts)
        if self.workspace.concept_store is not None:
            mounts[MEDIA] = self.workspace.concept_store.images
        for mount, roots in mounts.items():
            if path.startswith(mount):
                rel = path.removeprefix(mount)
                candidates = roots if isinstance(roots, (tuple, list)) else (roots,)
                fallback = WEB / "missing"
                for root in candidates:
                    root_resolved = root.resolve()
                    file = (root_resolved / rel).resolve()
                    if not file.is_relative_to(root_resolved):
                        return str(WEB / "missing")
                    if file.exists():
                        return str(file)
                    fallback = file
                return str(fallback)
        file = (WEB / path.lstrip("/")).resolve()
        return str(file if file.is_relative_to(WEB) else WEB / "missing")

    def _read_body(self):
        raw_length = self.headers.get("Content-Length")
        if not raw_length:
            return b""
        try:
            length = int(raw_length)
        except ValueError:
            return b""
        return self.rfile.read(max(0, length))

    def _handle(self, method: str, allow_static: bool = False):
        try:
            url_path = urlsplit(self.path).path
            if url_path == "/puppet-studio" or url_path.startswith("/puppet-studio/"):
                body = None if method in ("GET", "HEAD", "OPTIONS") else self._read_body()
                response = self.workspace.puppet_studio.proxy(method, self.path, dict(self.headers.items()), body)
                payload, content_type = response.encode()
                self.send_data(payload, content_type, response.status, response.headers)
                return
            body = None if method == "GET" else self._read_body()
            response = self.router.dispatch(method, self.path, body)
            if response is None and allow_static:
                super().do_GET()
                return
            if response is None:
                self.json_response({"error": "Not found."}, HTTPStatus.NOT_FOUND)
                return
            payload, content_type = response.encode()
            self.send_data(payload, content_type, response.status, response.headers)
        except FileNotFoundError:
            self.send_error(HTTPStatus.NOT_FOUND)
        except (OSError, sqlite3.Error) as error:
            self.json_response({"error": str(error)}, HTTPStatus.INTERNAL_SERVER_ERROR)

    def do_GET(self):
        self._handle("GET", allow_static=True)

    def do_POST(self):
        self._handle("POST")

    def do_PUT(self):
        self._handle("PUT")

    def do_DELETE(self):
        self._handle("DELETE")


# The Asset Studio viewers the CMS pages embed (web/src/components/StudioViewers.tsx).
STUDIO_EMBEDS = "mesh,media,splat"


def export_studio_embeds(target: Path) -> None:
    """Copy the installed Asset Studio's viewer bundles in, so the CMS serves the viewers of the Studio it runs beside."""
    try:
        run = subprocess.run(["studio", "export-embed", str(target), "--only", STUDIO_EMBEDS],
                             capture_output=True, text=True, timeout=60)
    except (OSError, subprocess.SubprocessError) as error:
        print(f"Asset Studio viewers unavailable: {error}", file=sys.stderr, flush=True)
        return
    if run.returncode:
        print(f"Asset Studio viewers unavailable: {(run.stderr or run.stdout).strip()}", file=sys.stderr, flush=True)


def make_server(host: str, port: int, workspace: Workspace, router: Router | None = None) -> ThreadingHTTPServer:
    """Create a ThreadingHTTPServer bound to a specific workspace and router without global state collisions."""
    bound_router = router if router is not None else create_router(workspace)

    class BoundHandler(Handler):
        pass

    BoundHandler.workspace = workspace
    BoundHandler.router = bound_router
    return ThreadingHTTPServer((host, port), BoundHandler)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8784)
    parser.add_argument("--repo", type=Path, default=REPO)
    parser.add_argument("--asset-pipeline", type=Path, default=os.getenv("ASSET_PIPELINE", REPO.parent / "asset-pipeline"))
    parser.add_argument("--npc-root", type=Path, default=DEFAULT_NPCS)
    parser.add_argument("--npc-merges", type=Path, default=DEFAULT_MERGES)
    parser.add_argument("--links", type=Path, default=CMS / "links.json")
    parser.add_argument("--reviews", type=Path, default=DEFAULT_REVIEWS)
    parser.add_argument("--concept-root", type=Path, default=DEFAULT_CONCEPTS)
    parser.add_argument("--characters", type=Path, default=os.getenv("DAGGER_CHAR_ROOT"),
                        help="override the repo-local character stage root")
    parser.add_argument("--people-pack", type=Path, default=None,
                        help="override the daggerfall.people content pack directory")
    parser.add_argument("--packs-root", type=Path, default=None,
                        help="override the content/worldrpg/packs directory for variant authoring")
    args = parser.parse_args()
    character_root = args.characters or DEFAULT_CHARACTERS
    library = Library(
        args.npc_root.resolve(),
        args.asset_pipeline.resolve(),
        character_root.resolve() if args.characters or character_root.is_dir() else None,
        repo=args.repo.resolve(),
        people_pack_root=args.people_pack.resolve() if args.people_pack else None,
        packs_dir=args.packs_root.resolve() if args.packs_root else None,
    )
    workspace = Workspace(
        library,
        args.links.resolve(),
        args.npc_merges.resolve(),
        ReviewStore(args.reviews.resolve()),
        ConceptStore(args.concept_root.resolve()),
    )
    export_studio_embeds(library.studio_embeds)
    with make_server(args.host, args.port, workspace) as server:
        print(f"Rusty Dagger Authoring at http://{args.host}:{server.server_port}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
