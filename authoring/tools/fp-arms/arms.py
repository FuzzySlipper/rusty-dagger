#!/usr/bin/env python3
"""
The first-person arms. `studio motion arms` builds every set in authoring/specs/fp-arms/arms.json as every Rusty Worlds game
does (asset-studio docs/motion/first-person-standard.md). This puts Dagger's clips in them, and makes the claw arms.

  arms.py parts DIR SKELETON.glb              every set with no clips, as DIR/SET.glb, and their skeleton at rest, with SKELETON.json: its joints
  arms.py old-skeleton OUT.glb                the same arms on the body the lab's first clips were solved on
  arms.py body DIR OUT_DIR                    the set grips are solved on (grips.py), with no clips
  arms.py build DIR CLIPS.glb OUT_DIR         every set with the clips, as OUT_DIR/arms-SET.glb
  arms.py claws SKELETON.glb CLIPS.glb OUT_DIR MESHES   the claw arms build.py grew into MESHES, with the same clips open-handed
  arms.py fit MEASURE.json CONVERT.json CLIPS.glb   turns what build.py measured into the parahuman hand's terms, in place

Needs asset-studio and rusty-parahuman beside this checkout, or ASSET_STUDIO and RUSTY_PARAHUMAN.
"""
import argparse
import io
import json
import math
import os
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
from noise import lattice_noise  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SPEC = ROOT / "authoring/specs/fp-arms/arms.json"
DEFINITION = ROOT / "content/worldrpg/packs/daggerfall.art-replacements/first-person/daggerfall.held.json"
RIG = "fp-view-68"
# The body the lab's first clips were solved on, which their specs still name (lab.py).
OLD_RIG = "mpfb-57-fps"
STUDIO = Path(os.environ.get("ASSET_STUDIO") or ROOT.parent / "asset-studio") / "bin/studio"
PARAHUMAN = Path(os.environ.get("RUSTY_PARAHUMAN") or ROOT.parent / "rusty-parahuman")
FINGERS = ("index", "middle", "ring", "pinky", "thumb")
# How far each joint of a claw arm's fingers curls, knuckle first, and how far the knuckles spread (degrees).
CLAW_CURL, CLAW_SPREAD = (8, 28, 22), 9
CLAW_SETS = ("claws", "claws-boar")
LEG = ("thigh", "calf", "foot", "ball")
# A beast's leg, for its kicks: how far down the thigh it starts, its sides, and its radii (metres) down thigh, knee, shin,
# ankle, ball and toe.
LEG_FROM = .3
BEAST_SIDES, BEAST_LEG = 10, (.1, .085, .07, .075, .055, .065, .035)


def unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)


def about(axis, degrees):
    x, y, z = unit(np.asarray(axis, dtype=float))
    a = np.radians(degrees)
    k = np.array(((0, -z, y), (z, 0, -x), (-y, x, 0)))
    return np.eye(3) + np.sin(a) * k + (1 - np.cos(a)) * k @ k


# Where the camera is on the old body. On the first-person rig it is the root.
OLD_EYE = np.array([0, 1.6836111545562744, 0.13284946978092194])


def run(*command):
    done = subprocess.run([str(c) for c in command], capture_output=True, text=True, env=os.environ | {"RUSTY_PARAHUMAN": str(PARAHUMAN)})
    if done.returncode:
        raise SystemExit(f"{Path(command[0]).name} failed: {(done.stderr or done.stdout)[-800:]}")
    return done.stdout


# The shared skeleton ----------------------------------------------------------------------------------------------------

def write_skeleton(out, model, eye=None, scale=1):
    """`model`'s joints at rest as a GLB with no mesh, grown about `eye`, and as OUT.json."""
    doc, blob = glb.read(model)
    skin, names = doc["skins"][0], [n.get("name") for n in doc["nodes"]]
    binds = glb.values(doc, blob, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(float)
    eye = np.zeros(3) if eye is None else eye
    at = {names[j]: (np.linalg.inv(m)[:3, 3] - eye) * scale + eye for j, m in zip(skin["joints"], binds)}
    turns = {names[j]: turn for j, turn in glb.rest_turns(doc, blob).items()}
    order = list(at)
    parent = {names[c]: n["name"] for n in doc["nodes"] for c in n.get("children", []) if names[c] in at and n["name"] in at}
    # The studio reads where the eye was on the body, to stand the arms back on the floor and solve on them.
    extras = {k: v for k, v in doc["asset"].get("extras", {}).items() if k in ("rigProfile", "firstPerson")}
    made, builder = {"asset": {"version": "2.0", "generator": "arms.py", "extras": extras}, "scene": 0}, glb.Builder()
    add_skeleton(made, builder, order, parent, at, turns)
    made["scenes"] = [{"nodes": [i for i, name in enumerate(order) if name not in parent]}]
    made["bufferViews"], made["accessors"] = builder.views, builder.accessors
    glb.write(out, made, builder.blob)
    out.with_suffix(".json").write_text(json.dumps({"joints": {n: at[n].tolist() for n in order}, "turns": {n: turns[n].tolist() for n in order}, "parents": parent}, indent=1))


def make_parts(out, skeleton):
    run(STUDIO, "motion", "arms", SPEC, "--out-dir", out)
    write_skeleton(skeleton, out / f"{json.loads(SPEC.read_text())['skeleton']}.glb")


def write_old_skeleton(out):
    """The skeleton set's body as parahuman exports it, standing on the floor: no rig the studio still makes arms on."""
    spec = json.loads(SPEC.read_text())
    chosen = spec["sets"][spec["skeleton"]]
    recipe = spec["base"] | {k: spec["base"][k] | chosen.get(k, {}) for k in ("params", "wardrobe")}
    tool = next((p for p in (PARAHUMAN / "target/release/parahuman", PARAHUMAN / "target/debug/parahuman") if p.is_file()), None)
    if tool is None:
        raise SystemExit(f"no parahuman CLI in {PARAHUMAN}/target: run `cargo build --release` there")
    with tempfile.TemporaryDirectory() as td:
        config, body = Path(td) / "body.json", Path(td) / "body.glb"
        config.write_text(json.dumps(recipe))
        run(tool, "export", PARAHUMAN / "data", config, body, "--headless", "--profile", "first-person")
        write_skeleton(out, body, OLD_EYE, spec["scale"])


def add_skeleton(doc, builder, order, parent, at, turn):
    """The joints as nodes at rest, each on its own axes, and their skin."""
    doc["nodes"] = []
    for name in order:
        above = parent.get(name)
        base = turn[above].T if above else np.eye(3)
        doc["nodes"].append({"name": name, "translation": (base @ (at[name] - (at[above] if above else 0))).tolist(), "rotation": glb.quaternion_of(base @ turn[name]).tolist()})
    for name, above in parent.items():
        doc["nodes"][order.index(above)].setdefault("children", []).append(order.index(name))
    binds = np.tile(np.eye(4, dtype=np.float32), (len(order), 1, 1))
    binds[:, :3, :3] = [turn[name].T for name in order]
    binds[:, :3, 3] = [-turn[name].T @ at[name] for name in order]
    doc["skins"] = [{"joints": list(range(len(order))), "inverseBindMatrices": builder.add(binds.transpose(0, 2, 1).reshape(-1, 16), "MAT4")}]


class Skeleton:
    def __init__(self, path):
        found = json.loads(path.with_suffix(".json").read_text())
        self.parent = found["parents"]
        self.at = {name: np.array(at) for name, at in found["joints"].items()}
        self.turn = {name: np.array(turn) for name, turn in found["turns"].items()}
        self.order = list(self.at)
        # Which rig it is and where its eye was, as the studio reads them from a GLB.
        self.extras = glb.read(path)[0]["asset"].get("extras", {})

    def stored(self, joint, turn):
        """A joint's turn from rest in its parent (3x3, or a row of them), as its node stores it."""
        above = self.parent.get(joint)
        return (self.turn[above].T if above else np.eye(3)) @ turn @ self.turn[joint]


def png(image):
    out = io.BytesIO()
    Image.fromarray((np.clip(image, 0, 1) * 255).round().astype(np.uint8)).save(out, "PNG", optimize=True)
    return out.getvalue()


def add_clips(doc, builder, clips, fingers=None):
    """Every clip onto the arms in `doc`, their fingers held at `fingers` if given."""
    node, copied = {n["name"]: i for i, n in enumerate(doc["nodes"])}, {}

    def copy(index):
        if index not in copied:
            accessor = clips.doc["accessors"][index]
            copied[index] = builder.track(glb.values(clips.doc, clips.blob, index), accessor["type"], bounds=accessor["type"] == "SCALAR")
        return copied[index]

    doc["animations"] = []
    held = {joint: builder.add(np.array([turn], dtype=np.float32), "VEC4") for joint, turn in (fingers or {}).items()}
    start = builder.add(np.zeros((1, 1), dtype=np.float32), "SCALAR", bounds=True) if held else None
    for clip in clips.clips.values():
        if held and "@" in clip["name"]:
            continue  # A weapon's own (grips.py), and these hands hold nothing.
        samplers, channels = [], []
        for channel in clip["channels"]:
            joint, path = clips.names[channel["target"]["node"]], channel["target"]["path"]
            if joint not in node or joint in held:
                continue
            sampler = clip["samplers"][channel["sampler"]]
            channels.append({"sampler": len(samplers), "target": {"node": node[joint], "path": path}})
            samplers.append({"input": copy(sampler["input"]), "output": copy(sampler["output"]), "interpolation": "LINEAR"})
        for joint, turn in held.items():
            channels.append({"sampler": len(samplers), "target": {"node": node[joint], "path": "rotation"}})
            samplers.append({"input": start, "output": turn, "interpolation": "LINEAR"})
        doc["animations"].append({"name": clip["name"], "samplers": samplers, "channels": channels})


def write_arms(out, skeleton, mesh, image, clips, name, fingers):
    """One GLB: the skeleton, `mesh` on it drawn with `image`, and every clip, its fingers held at `fingers`."""
    doc, builder = {"asset": {"version": "2.0", "generator": "authoring/tools/fp-arms/arms.py", "extras": skeleton.extras}, "scene": 0}, glb.Builder()
    add_skeleton(doc, builder, skeleton.order, skeleton.parent, skeleton.at, skeleton.turn)
    top = np.argsort(-mesh["weights"], axis=1)[:, :4]
    weights = np.take_along_axis(mesh["weights"], top, axis=1)
    weights = (weights / weights.sum(axis=1, keepdims=True)).astype(np.float32)
    attributes = {"POSITION": builder.add(mesh["at"].astype(np.float32), "VEC3", bounds=True), "NORMAL": builder.add(unit(mesh["normal"]).astype(np.float32), "VEC3"),
                  "TEXCOORD_0": builder.add(mesh["uv"].astype(np.float32), "VEC2"), "JOINTS_0": builder.add(top.astype(np.uint16), "VEC4"),
                  "WEIGHTS_0": builder.add(weights, "VEC4")}
    primitive = {"attributes": attributes, "indices": builder.add(mesh["faces"].astype(np.uint32).ravel(), "SCALAR"), "material": 0}
    doc["meshes"] = [{"name": name, "primitives": [primitive]}]
    doc["nodes"].append({"name": name, "mesh": 0, "skin": 0})
    doc["images"] = [{"name": f"{name}-paint", "mimeType": "image/png", "bufferView": builder.view(png(image))}]
    doc["samplers"] = [{"magFilter": 9728, "minFilter": 9728}]
    doc["textures"] = [{"sampler": 0, "source": 0}]
    doc["materials"] = [{"name": name, "doubleSided": True, "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "metallicFactor": 0, "roughnessFactor": .85}}]
    doc["scenes"] = [{"nodes": [skeleton.order.index(n) for n in skeleton.order if n not in skeleton.parent] + [len(doc["nodes"]) - 1]}]
    add_clips(doc, builder, clips, fingers)
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    glb.write(out, doc, builder.blob)


def build_set(name, parts, clips_path, out):
    """One set the studio built, playing every clip."""
    doc, blob = glb.read(parts / f"{name}.glb")
    builder = glb.Builder()
    builder.blob, builder.views, builder.accessors = bytearray(blob), doc["bufferViews"], doc["accessors"]
    add_clips(doc, builder, glb.Clips(clips_path))
    glb.write(out / f"arms-{name}.glb", doc, builder.blob)
    return f"arms-{name}: {len(doc['animations'])} clips"


def copy_body(parts, out):
    """The arms grips are solved on, with no clips: the set the rig was measured on."""
    definition = json.loads(DEFINITION.read_text())
    name = next(n for n, files in definition["armSets"].items() if files["model"] == definition["rig"]["model"])
    out.mkdir(parents=True, exist_ok=True)
    shutil.copy(parts / f"{name}.glb", out / f"arms-{name}.glb")


def open_hand(skeleton):
    """The claw arms' fingers, by joint: each curled a little toward the palm and spread, whatever a clip's hands grip."""
    held = {}
    for side in "lr":
        chain = lambda finger: [skeleton.at[f"{finger}_0{i}_{side}"] for i in (1, 2, 3)]
        bends = [unit(b[2] - b[1]) - unit(b[1] - b[0]) for b in (chain(f) for f in FINGERS[:4])]
        for finger in FINGERS:
            joints = chain(finger)
            bend = unit(sum(bends)) if finger != "thumb" else unit(unit(joints[2] - joints[1]) - unit(joints[1] - joints[0]))
            for i, curl in enumerate(CLAW_CURL):
                ahead = unit(joints[min(i, 1) + 1] - joints[min(i, 1)])
                turn = about(np.cross(ahead, bend), curl)
                if i == 0 and finger != "middle":
                    turn = turn @ about(np.cross(ahead, joints[0] - chain("middle")[0]), CLAW_SPREAD)
                joint = f"{finger}_0{i + 1}_{side}"
                held[joint] = glb.quaternion_of(skeleton.stored(joint, turn))
    return held


def beast_legs(skeleton):
    """A beast's legs as rings of fur down the leg's joints, their coordinates on a sheet of their own."""
    at, normal, uv, weights = [], [], [], []
    for side in "lr":
        thigh, calf, foot, ball = (f"{n}_{side}" for n in LEG)
        hip, knee, ankle, toes = (skeleton.at[n] for n in (thigh, calf, foot, ball))
        rings = [(hip + (knee - hip) * LEG_FROM, (thigh,)), (hip + (knee - hip) * .7, (thigh,)), (knee, (thigh, calf)), (knee + (ankle - knee) * .45, (calf,)),
                 (ankle, (calf, foot)), (toes, (foot, ball)), (toes + unit(toes - ankle) * .1, (ball,))]
        points, outs, holds = [], [], []
        for i, ((centre, follow), radius) in enumerate(zip(rings, BEAST_LEG)):
            ahead = unit(rings[min(i + 1, len(rings) - 1)][0] - rings[max(i - 1, 0)][0])
            across = unit(np.cross(ahead, (0, 0, 1) if abs(ahead[2]) < .9 else (0, 1, 0)))
            turn = np.arange(BEAST_SIDES + 1)[:, None] / BEAST_SIDES * 2 * np.pi
            out = across * np.cos(turn) + np.cross(ahead, across) * np.sin(turn)
            points.append(centre + out * radius)
            outs.append(out)
            held = np.zeros(len(skeleton.order))
            held[[skeleton.order.index(n) for n in follow]] = 1 / len(follow)
            holds.append(held)
        for i in range(len(rings) - 1):
            for j in range(BEAST_SIDES):
                for a, b in ((i, j), (i, j + 1), (i + 1, j + 1), (i, j), (i + 1, j + 1), (i + 1, j)):
                    at.append(points[a][b])
                    normal.append(outs[a][b])
                    uv.append((b / BEAST_SIDES, a / (len(rings) - 1)))
                    weights.append(holds[a])
    return {"at": np.array(at), "normal": np.array(normal), "uv": np.array(uv), "weights": np.array(weights)}


def build_claws(skeleton_path, clips_path, out, meshes):
    """The claw arms build.py grew on the shared skeleton, as they were painted there, with a beast's legs and the clips."""
    skeleton, clips = Skeleton(skeleton_path), glb.Clips(clips_path)
    legs = beast_legs(skeleton)
    for name in CLAW_SETS:
        grown = np.load(meshes / f"{name}.npz")
        image = grown["image"]
        size = len(image)
        # The legs' fur goes in a strip under the arms' sheet: a stretch of the arms' own colours, streaked down the leg.
        used = image[(image.sum(axis=2) > 0)]
        streaks = lattice_noise(np.stack(np.meshgrid(np.arange(size) / 5, np.arange(size // 4) / 6, [0.]), axis=-1).reshape(-1, 3), np.ones(3), 5)
        tones = used[np.argsort(used.sum(axis=1), kind="stable")]
        fur = tones[(np.clip(streaks * 1.1 - .05, 0, .999) * len(tones)).astype(int)].reshape(size // 4, size, 3)
        sheet = np.concatenate([image, fur])
        weights = np.zeros((len(grown["at"]), len(skeleton.order)))
        weights[:, [skeleton.order.index(j) for j in grown["joints"]]] = grown["weights"]
        tall = len(sheet)
        uv = np.concatenate([grown["uv"] * (1, size / tall), legs["uv"] * (.98, .96 * (tall - size) / tall) + (.01, (size + 2) / tall)])
        mesh = {"at": np.concatenate([grown["at"], legs["at"]]), "normal": np.concatenate([grown["normal"], legs["normal"]]), "uv": uv,
                "weights": np.concatenate([weights, legs["weights"]])}
        rows = np.concatenate([mesh["at"], mesh["normal"], mesh["uv"]], axis=1)
        _, first, back = np.unique(rows.round(6), axis=0, return_index=True, return_inverse=True)
        mesh = {key: value[first] for key, value in mesh.items()} | {"faces": back.reshape(-1, 3)}
        write_arms(out / f"arms-{name}.glb", skeleton, mesh, sheet, clips, f"arms-{name}", open_hand(skeleton))
        half = sheet.reshape(tall // 2, 2, size // 2, 2, 3).mean(axis=(1, 3))
        write_arms(out / f"arms-{name}-retro.glb", skeleton, mesh, half, clips, f"arms-{name}", open_hand(skeleton))
        print(f"arms-{name}: {len(mesh['faces'])} triangles")


# What the definition is fitted with --------------------------------------------------------------------------------------

def turned(degrees):
    """HeldFrames.Turn: yaw about Y, then pitch about X, then roll about Z."""
    x, y, z = degrees
    return about((0, 1, 0), y) @ about((1, 0, 0), x) @ about((0, 0, 1), z)


def degrees_of(turn):
    x, y, z = turn.T
    return [round(math.degrees(a), 2) for a in (math.asin(np.clip(-z[1], -1, 1)), math.atan2(z[0], z[2]), math.atan2(x[1], y[1]))]


def reseat(seat, hand):
    """A seat on the pack's hand joint, which is in cm, as one on the parahuman's: `hand` is where the pack's sits in it."""
    turn = glb.turn_of(hand["quaternion"])
    return {"at": (np.array(hand["position"]) + turn @ np.array(seat["at"]) / 100).round(4).tolist(),
            "turn": degrees_of(turn @ turned(seat["turn"])), "scale": round(seat["scale"] / 100, 4)}


def shoulder_of(clips, definition):
    """Where the right upper arm sits from the eye as the rig's clip starts. The game puts it at `arms.shoulder`, and every
    clip goes with it, so if the two differ the whole view is off by as much."""
    # The body faces +Z and the camera -Z.
    return (clips.world(definition["rig"]["clip"], [0])["upperarm_r"][0, :3, 3] * (-1, 1, -1)).round(4).tolist()


def fit(measure_path, convert_path, clips_path):
    measure, hands = json.loads(measure_path.read_text()), json.loads(convert_path.read_text())["hands"]
    clips = glb.Clips(clips_path)
    definition = json.loads(DEFINITION.read_text())
    measure["shoulder"] = shoulder_of(clips, definition)
    measure["palm"][1] = round(measure["palm"][1] - hands["r"]["sourceKnuckleM"] + hands["r"]["targetKnuckleM"], 4)
    measure["bowSeat"] = reseat(measure["bowSeat"], hands["l"]["sourceHandInTarget"])
    measure["handInParahuman"] = hands
    measure_path.write_text(json.dumps(measure, indent=1))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("action", choices=("parts", "old-skeleton", "body", "build", "claws", "fit"))
    parser.add_argument("paths", nargs="+", type=Path)
    args = parser.parse_args()
    if args.action == "parts":
        make_parts(*args.paths)
    elif args.action == "old-skeleton":
        write_old_skeleton(*args.paths)
    elif args.action == "body":
        copy_body(*args.paths)
    elif args.action == "fit":
        fit(*args.paths)
    elif args.action == "claws":
        build_claws(*args.paths)
    else:
        with ProcessPoolExecutor(5) as pool:
            for line in pool.map(build_set, sets := list(json.loads(SPEC.read_text())["sets"]), *([p] * len(sets) for p in args.paths)):
                print(line)


if __name__ == "__main__":
    main()
