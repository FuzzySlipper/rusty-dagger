#!/usr/bin/env python3
"""The townspeople's wardrobe: authoring/specs/people/wardrobe.json says who wears what, parahuman-bodies.json (the Studio's
Body Library) what each body is, and this builds them.

  wardrobe.py list                 who is built, and whose recipe has changed since
  wardrobe.py make ID... | --stale  recipe -> clothed body -> painted light -> the game's mesh -> pictures

A build starts from the recipe alone, so changing a body, a cut or a dye repaints that person by the same rules."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
BOOK = ROOT / "authoring/specs/people/wardrobe.json"
BODIES = ROOT / "parahuman-bodies.json"
OUT = ROOT / "local/art/generated/people/wardrobe"
CLIPS = Path("/data/assets/splat-characters/wardrobe-clips")
STUDIO = Path(os.environ.get("ASSET_STUDIO_ROOT") or Path.home() / "dev/asset-studio")
PYTHON = ROOT / "local/build/wardrobe/venv/bin/python"
# Three people at once fill the workstation and leave its other users room.
AT_ONCE = 3


def recipe(book, who):
    """what a person is made from: their own page, their body in the project's Body Library, and the shared parts of the book"""
    who = book["people"][who]
    body = next((b for b in json.loads(BODIES.read_text())["custom"] if b["key"] == who["body"]), None)
    return {k: v for k, v in book.items() if k != "people"} | {"who": who, "body": body}


def rules():
    h = hashlib.sha256()
    for f in sorted([*HERE.glob("dress/*"), *HERE.glob("finish/*.py"), *HERE.glob("finish/*.mjs")]):
        h.update(f.read_bytes())
    return h.hexdigest()[:16]


def state(book, who):
    f = OUT / who / "built.json"
    if not f.exists():
        return "not built"
    built = json.loads(f.read_text())
    if built["recipe"] != recipe(book, who):
        return "recipe changed"
    return "built" if built["rules"] == rules() else "rules changed"


def python():
    if not PYTHON.exists():
        subprocess.run([sys.executable, "-m", "venv", PYTHON.parents[1]], check=True)
        subprocess.run([PYTHON, "-m", "pip", "install", "-q", "-r", HERE / "requirements.txt"], check=True)
    return PYTHON


def make(book, who, py):
    out = OUT / who
    out.mkdir(parents=True, exist_ok=True)
    made = {"recipe": recipe(book, who), "rules": rules()}
    env = os.environ | {"ASSET_STUDIO": str(STUDIO), "WARDROBE_CLIPS": str(CLIPS), "WARDROBE_BODIES": str(BODIES), "OMP_NUM_THREADS": "4"}
    steps = {
        "dress": ["node", "--max-old-space-size=5500", HERE / "dress/run.mjs", who, BOOK, out, "full"],
        "remains": [py, HERE / "finish/remains.py", who, BOOK, out],
        "beast": [py, HERE / "finish/beast.py", who, BOOK, out],
        "light": [py, HERE / "finish/light.py", who, BOOK, out],
        "finish": [py, HERE / "finish/finish.py", who, BOOK, out],
        "pictures": [sys.executable, HERE / "view/pictures.py", out / f"{who}.glb", out],
    }
    took = []
    with (out / "build.log").open("w") as log:
        for name, command in steps.items():
            if name in ("remains", "beast") and name not in book["people"][who]:
                continue
            t = time.time()
            print(f"== {name}", file=log, flush=True)
            # the dresser reads the Studio's data from where it stands
            cwd = STUDIO if name == "dress" else ROOT
            if subprocess.run(command, cwd=cwd, env=env, stdout=log, stderr=log).returncode:
                print(f"{who}: {name} failed, see {out / 'build.log'}", flush=True)
                return False
            took.append(f"{name} {time.time() - t:.0f}s")
    (out / "built.json").write_text(json.dumps(made | {"at": time.strftime("%Y-%m-%dT%H:%M:%S%z")}) + "\n")
    print(f"{who} {book['people'][who]['name']}: {', '.join(took)}", flush=True)
    return True


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="do", required=True)
    ls = sub.add_parser("list")
    ls.add_argument("--json", action="store_true")
    mk = sub.add_parser("make")
    mk.add_argument("who", nargs="*")
    mk.add_argument("--stale", action="store_true", help="everyone not built from the recipe as it stands")
    a = ap.parse_args()
    book = json.loads(BOOK.read_text())
    states = {who: state(book, who) for who in book["people"]}
    if a.do == "list":
        if a.json:
            print(json.dumps(states))
        else:
            for who, s in states.items():
                print(f"{who:5} {s:15} {book['people'][who]['name']}")
        return 0
    who = [w for w, s in states.items() if s != "built"] if a.stale else a.who
    if unknown := set(who) - set(book["people"]):
        ap.error("no recipe for " + ", ".join(sorted(unknown)))
    py = python() if who else None
    with ThreadPoolExecutor(AT_ONCE) as pool:
        return 0 if all(list(pool.map(lambda w: make(book, w, py), who))) else 1


if __name__ == "__main__":
    sys.exit(main())
