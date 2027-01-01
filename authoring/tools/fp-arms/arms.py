#!/usr/bin/env python3
"""
The first-person arms: parahumans cut down to arms and legs, painted as flat texels, all on one skeleton: Asset Studio's
first-person rig, whose root is the eye (asset-studio docs/motion/FIRST_PERSON_RIG_CONTRACT.md).

  arms.py skeleton OUT.glb                    the shared skeleton, at rest, and OUT.json: its joints
  arms.py old-skeleton OUT.glb                the same arms on the body the lab's first clips were solved on
  arms.py build SKELETON.glb CLIPS.glb DIR    every set in authoring/specs/fp-arms/arms.json as DIR/arms-SET.glb
  arms.py body SKELETON.glb DIR               the set grips are solved on (grips.py), with no clips
  arms.py claws SKELETON.glb CLIPS.glb DIR MESHES   the claw arms build.py grew into MESHES, with the same clips open-handed
  arms.py fit MEASURE.json CONVERT.json CLIPS.glb   turns what build.py measured into the parahuman hand's terms, in place

Bodies come from rusty-parahuman (`parahuman export`, its checkout beside this one or in RUSTY_PARAHUMAN), and
`studio motion convert-rig` (ASSET_STUDIO) puts each on the rig. Every set is moved onto the skeleton set's joints, so one clip pack, one rig and one palm fit them all.
"""
import argparse
import io
import json
import math
import os
import subprocess
import sys
import tempfile
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
import paint  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SPEC = ROOT / "authoring/specs/fp-arms/arms.json"
DEFINITION = ROOT / "content/worldrpg/packs/daggerfall.art-replacements/first-person/daggerfall.held.json"
RIG = "fp-view-68"
# The body the lab's first clips were solved on, which their specs still name (lab.py).
OLD_RIG = "mpfb-57-fps"
STUDIO = Path(os.environ.get("ASSET_STUDIO") or ROOT.parent / "asset-studio") / "bin/studio"
PARAHUMAN = Path(os.environ.get("RUSTY_PARAHUMAN") or ROOT.parent / "rusty-parahuman")
ATLAS = 512
# How much coarser than the arms the legs are painted: a kick shows them for a moment and at a distance.
COARSER = {"legs": 3, "boots": 2.5}
FINGERS = ("index", "middle", "ring", "pinky", "thumb")
UPPER = ("upperarm", "upperarm_twist_01", "upperarm_twist_02")
FORE = ("lowerarm", "lowerarm_twist_01", "lowerarm_twist_02")
PALM = ("hand", *(f"{f}_metacarpal" for f in FINGERS[:4]))
ARM = (*UPPER, *FORE, *PALM, *(f"{f}_0{i}" for f in FINGERS for i in (1, 2, 3)))
LEG = ("thigh", "calf", "foot", "ball")
# Where the meshes start: this far down the upper arm and the thigh, out of any clip's view.
FROM = {"upperarm": .12, "thigh": .3}
# How far the skin runs on under a cuff (metres): the rest of it is never seen and would poke through the sleeve.
UNDER_CUFF = .035
# What a glove without fingertips covers.
GLOVE = (*PALM, *FORE, *(f"{f}_01" for f in FINGERS))
# How far each joint of a claw arm's fingers curls, knuckle first, and how far the knuckles spread (degrees).
CLAW_CURL, CLAW_SPREAD = (8, 28, 22), 9
CLAW_SETS = ("claws", "claws-boar")
# A beast's leg, for its kicks: rings of this many sides, their radii (metres) down thigh, knee, shin, ankle, ball and toe.
BEAST_SIDES, BEAST_LEG = 10, (.1, .085, .07, .075, .055, .065, .035)


def unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)


def about(axis, degrees):
    x, y, z = unit(np.asarray(axis, dtype=float))
    a = np.radians(degrees)
    k = np.array(((0, -z, y), (z, 0, -x), (-y, x, 0)))
    return np.eye(3) + np.sin(a) * k + (1 - np.cos(a)) * k @ k


class Body:
    """One exported parahuman at rest: its joints and its parts."""

    def __init__(self, path):
        self.doc, self.blob = glb.read(path)
        skin = self.doc["skins"][0]
        self.joints = [self.doc["nodes"][j]["name"] for j in skin["joints"]]
        bind = glb.values(self.doc, self.blob, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
        self.at = {name: np.linalg.inv(m)[:3, 3] for name, m in zip(self.joints, bind.astype(float))}
        turns = glb.rest_turns(self.doc, self.blob)
        self.turn = {self.doc["nodes"][j]["name"]: turns[j] for j in skin["joints"]}
        self.parts = []
        for mesh in self.doc["meshes"]:
            for primitive in mesh["primitives"]:
                read = lambda name: glb.values(self.doc, self.blob, primitive["attributes"][name])
                weights = np.zeros((len(read("POSITION")), len(self.joints)))
                for column in range(4):
                    np.add.at(weights, (np.arange(len(weights)), read("JOINTS_0")[:, column].astype(int)), read("WEIGHTS_0")[:, column])
                material = self.doc["materials"][primitive["material"]]
                self.parts.append({"name": material["name"], "at": read("POSITION").astype(float), "normal": read("NORMAL").astype(float),
                                   "uv": read("TEXCOORD_0").astype(float), "weights": weights, "value": self.value(material),
                                   "faces": glb.values(self.doc, self.blob, primitive["indices"]).reshape(-1, 3).astype(int)})

    def value(self, material):
        """How light the material's own texture is, 0 to 1."""
        texture = material.get("pbrMetallicRoughness", {}).get("baseColorTexture")
        if texture is None:
            return np.full((1, 1), .5)
        view = self.doc["bufferViews"][self.doc["images"][self.doc["textures"][texture["index"]]["source"]]["bufferView"]]
        start = view.get("byteOffset", 0)
        return np.asarray(Image.open(io.BytesIO(self.blob[start:start + view["byteLength"]])).convert("L"), dtype=float) / 255


def export(recipe, work, name, old=False):
    """The parahuman `recipe` as a Body on the first-person rig, which sits at its eye, or as it was before that, standing on the floor."""
    tool = next((p for p in (PARAHUMAN / "target/release/parahuman", PARAHUMAN / "target/debug/parahuman") if p.is_file()), None)
    if tool is None:
        raise SystemExit(f"no parahuman CLI in {PARAHUMAN}/target: run `cargo build --release` there")
    config, out, rigged = work / f"{name}.json", work / f"{name}.glb", work / f"{name}-rigged.glb"
    config.write_text(json.dumps(recipe))
    run = subprocess.run([tool, "export", PARAHUMAN / "data", config, out, "--headless", "--profile", "first-person"], capture_output=True, text=True)
    if run.returncode:
        raise SystemExit(f"{name}: parahuman export failed: {run.stderr[-800:]}")
    report = json.loads(run.stdout)
    if report.get("warnings"):
        raise SystemExit(f"{name}: {report['warnings']}")
    run = subprocess.run([STUDIO, "motion", "convert-rig", out, "--rig", RIG, "--eye-anchor", ",".join(map(str, report["eyeAnchorRest"])), "--out", rigged], capture_output=True, text=True)
    if run.returncode:
        raise SystemExit(f"{name}: studio motion convert-rig failed: {(run.stderr or run.stdout)[-800:]}")
    return Body(out if old else rigged)


# Where the camera is on that body: the lab's own (authoring/motion/fps-context.json).
OLD_EYE = np.array(json.loads((ROOT / "authoring/motion/fps-context.json").read_text())["camera"]["eyeAnchorM"])


def recipe_of(spec, name):
    recipe = json.loads(json.dumps(spec["base"]))
    chosen = spec["sets"][name]
    recipe["params"] |= chosen.get("params", {})
    recipe["wardrobe"] |= chosen.get("wardrobe", {})
    return recipe


# The shared skeleton ----------------------------------------------------------------------------------------------------

def write_skeleton(out, old=False):
    spec = json.loads(SPEC.read_text())
    with tempfile.TemporaryDirectory() as td:
        body = export(recipe_of(spec, spec["skeleton"]), Path(td), spec["skeleton"], old)
    eye = OLD_EYE if old else np.zeros(3)
    scaled = {name: (at - eye) * spec["scale"] + eye for name, at in body.at.items()}
    parents = {c: n["name"] for n in body.doc["nodes"] for c in n.get("children", [])}
    order = [body.doc["nodes"][j]["name"] for j in body.doc["skins"][0]["joints"]]
    parent = {body.doc["nodes"][c]["name"]: name for c, name in parents.items() if body.doc["nodes"][c]["name"] in scaled}
    # The studio reads where the eye was on the body, to stand the arms back on the floor and solve on them.
    extras = {k: v for k, v in body.doc["asset"].get("extras", {}).items() if k in ("rigProfile", "firstPerson")}
    doc, builder = {"asset": {"version": "2.0", "generator": "arms.py", "extras": extras}, "scene": 0}, glb.Builder()
    add_skeleton(doc, builder, order, parent, scaled, body.turn)
    doc["scenes"] = [{"nodes": [i for i, name in enumerate(order) if name not in parent]}]
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    glb.write(out, doc, builder.blob)
    out.with_suffix(".json").write_text(json.dumps({"joints": {n: scaled[n].tolist() for n in order}, "turns": {n: body.turn[n].tolist() for n in order}, "parents": parent}, indent=1))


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

    def back(self, side):
        """Out of the back of a hand at rest, and toward its thumb."""
        wrist, index, middle, pinky = (self.at[f"{n}_{side}"] for n in ("hand", "index_01", "middle_01", "pinky_01"))
        along, across = unit(middle - wrist), index - pinky
        thumb = unit(across - along * across.dot(along))
        out = np.cross(along, thumb)
        return (-out if side == "l" else out), thumb


# A set's mesh -----------------------------------------------------------------------------------------------------------

def share(body, part, names):
    """How much of each vertex follows the joints `names`, on either side."""
    return part["weights"][:, [i for i, j in enumerate(body.joints) if j[:-2] in names and j[-2:] in ("_l", "_r")]].sum(axis=1)


def down(body, at, side, top, end):
    """How far down a bone each point lies, 0 at its top joint and 1 at its end."""
    a, b = body.at[f"{top}_{side}"], body.at[f"{end}_{side}"]
    return (at - a) @ (b - a) / (b - a).dot(b - a)


def cut(body, part, kind, cuff):
    """The faces of `part` that a first-person view can need, its vertices bound to the limb alone."""
    limb, top, end = (LEG, "thigh", "calf") if kind in ("legs", "boots") else (ARM, "upperarm", "lowerarm")
    left = part["at"][:, 0] > 0
    along = np.where(left, down(body, part["at"], "l", top, end), down(body, part["at"], "r", top, end))
    keep = (share(body, part, limb) > .5) & ((along > FROM[top]) | (share(body, part, UPPER if top == "upperarm" else (top,)) < .5))
    if kind == "skin":
        fore = np.where(left, down(body, part["at"], "l", "lowerarm", "hand"), down(body, part["at"], "r", "lowerarm", "hand"))
        length = np.linalg.norm(body.at["hand_l"] - body.at["lowerarm_l"])
        keep &= (fore > cuff - UNDER_CUFF / length) & (share(body, part, UPPER) < .5)
    faces = part["faces"][keep[part["faces"]].all(axis=1)]
    used, faces = np.unique(faces, return_inverse=True)
    weights = part["weights"][used]
    wrong = [i for i, j in enumerate(body.joints) if not (j[:-2] in limb and j[-2:] in ("_l", "_r"))]
    weights[:, wrong] = 0
    return {"kind": kind, "value": part["value"], "faces": faces.reshape(-1, 3), "weights": weights / weights.sum(axis=1, keepdims=True),
            "at": part["at"][used], "normal": part["normal"][used], "uv": part["uv"][used]}


KIND_OF = (("skin", "skin"), ("garment/trousers", "legs"), ("garment/", "sleeve"), ("bracers/", "bracers"), ("boots/", "boots"))


def pieces_of(body, painted):
    kinds = [next(kind for start, kind in KIND_OF if part["name"].startswith(start)) for part in body.parts]
    cuff = 0
    for part, kind in zip(body.parts, kinds):
        if kind == "sleeve":
            arm = share(body, part, (*FORE, *PALM)) > .5
            cuff = np.quantile(down(body, part["at"][arm & (part["at"][:, 0] > 0)], "l", "lowerarm", "hand"), .98)
    pieces = []
    for part, kind in zip(body.parts, kinds):
        if kind == "skin":
            piece = cut(body, part, kind, cuff)
            piece["glove"] = piece["weights"][:, [i for i, j in enumerate(body.joints) if j[:-2] in GLOVE]].sum(axis=1) if "glove" in painted else None
        else:
            piece = cut(body, part, kind, cuff)
        if len(piece["faces"]):
            pieces.append(piece)
    return pieces


def charts(piece):
    """Each face's texture island, by the vertices the faces share."""
    label = np.arange(len(piece["at"]))
    while True:
        low = label[piece["faces"]].min(axis=1)
        new = label.copy()
        np.minimum.at(new, piece["faces"].ravel(), np.repeat(low, 3))
        new = new[new]
        if (new == label).all():
            return label[piece["faces"][:, 0]]
        label = new


def atlas(pieces):
    """
    Lays every island on one square sheet at one size of texel, tallest first in rows; returns the texel in metres. An
    island keeps the shape its own texture gave it.
    """
    islands = []
    for piece in pieces:
        piece["sheet"] = np.zeros((len(piece["faces"]), 3, 2))
        height = piece["value"].shape
        for chart in np.unique(marks := charts(piece)):
            faces = np.flatnonzero(marks == chart)
            uv = piece["uv"][piece["faces"][faces]] * (height[1], height[0]) / max(height)
            corner = piece["at"][piece["faces"][faces]]
            real = np.linalg.norm(np.cross(corner[:, 1] - corner[:, 0], corner[:, 2] - corner[:, 0]), axis=1).sum()
            e, f = uv[:, 1] - uv[:, 0], uv[:, 2] - uv[:, 0]
            flat = np.abs(e[:, 0] * f[:, 1] - e[:, 1] * f[:, 0]).sum()
            uv = (uv - uv.min(axis=(0, 1))) * np.sqrt(real / max(flat, 1e-12)) / COARSER.get(piece["kind"], 1)
            if (size := uv.max(axis=(0, 1)))[0] > size[1]:
                uv = uv[..., ::-1]
            islands.append((piece, faces, uv, uv.max(axis=(0, 1))))
    islands.sort(key=lambda island: -island[3][1])

    def packed(texel):
        x = y = row = 0
        places = []
        for *_, size in islands:
            wide, high = np.ceil(size / texel).astype(int) + 3
            if x + wide > ATLAS:
                x, y, row = 0, y + row, 0
            if wide > ATLAS or y + high > ATLAS:
                return None
            places.append((x + 1.5, y + 1.5))
            x, row = x + wide, max(row, high)
        return places

    small, large = 5e-4, 2e-2
    for _ in range(24):
        middle = (small + large) / 2
        small, large = (small, middle) if packed(middle) else (middle, large)
    for (piece, faces, uv, _), place in zip(islands, packed(large)):
        piece["sheet"][faces] = uv / large + place
    return large


def sampled(image, uv):
    high, wide = image.shape
    return image[(np.floor(uv[:, 1] * high) % high).astype(int), (np.floor(uv[:, 0] * wide) % wide).astype(int)]


def painted_sheet(pieces, painted, light_of):
    """The sheet's paint: every texel's material, light and detail, drawn face by face."""
    kinds = np.full((ATLAS, ATLAS), "", dtype=object)
    light, detail, along = np.zeros((ATLAS, ATLAS)), np.zeros((ATLAS, ATLAS)), np.zeros((ATLAS, ATLAS, 3))
    for piece in pieces:
        lit = (unit(piece["normal"]) * light_of(piece)).sum(axis=1)
        for face, corners in zip(piece["faces"], piece["sheet"]):
            low, high = np.floor(corners.min(axis=0)).astype(int) - 1, np.ceil(corners.max(axis=0)).astype(int) + 1
            xs, ys = np.meshgrid(np.arange(max(low[0], 0), min(high[0], ATLAS)), np.arange(max(low[1], 0), min(high[1], ATLAS)))
            a, b, c = corners
            area = (b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1])
            if abs(area) < 1e-9:
                continue
            px, py = xs + .5, ys + .5
            wb = ((px - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (py - a[1])) / area
            wc = ((b[0] - a[0]) * (py - a[1]) - (px - a[0]) * (b[1] - a[1])) / area
            slack = .6 / np.sqrt(abs(area))
            here = (wb >= -slack) & (wc >= -slack) & (1 - wb - wc >= -slack)
            shares = np.clip(np.stack([1 - wb[here] - wc[here], wb[here], wc[here]], axis=1), 0, 1)
            shares /= shares.sum(axis=1, keepdims=True)
            rows, columns = ys[here], xs[here]
            light[rows, columns] = shares @ lit[face]
            detail[rows, columns] = sampled(piece["value"], shares @ piece["uv"][face])
            along[rows, columns] = shares @ piece["along"][face]
            kinds[rows, columns] = painted[piece["kind"]]
            if piece.get("glove") is not None:
                gloved = shares @ piece["glove"][face] > .5
                kinds[rows[gloved], columns[gloved]] = painted["glove"]
    return paint.paint(kinds.astype(str), light, detail, along)


def fitted(body, piece, skeleton, scale):
    """The piece's vertices with each of its joints moved, unturned, onto the shared skeleton's."""
    at = np.zeros_like(piece["at"])
    for i, joint in enumerate(body.joints):
        weight = piece["weights"][:, i:i + 1]
        if weight.any():
            at += weight * ((piece["at"] - body.at[joint]) * scale + skeleton.at[joint])
    return at


def down_limb(piece, skeleton):
    """Each vertex in a frame along its own limb (metres, the last axis down it), which the cloth folds across."""
    out = np.zeros_like(piece["at"])
    for sign, side in ((1, "l"), (-1, "r")):
        a, b = (skeleton.at[f"{n}_{side}"] for n in (("thigh", "foot") if piece["kind"] in ("legs", "boots") else ("lowerarm", "hand")))
        down = unit(b - a)
        across = unit(np.cross(down, (0, 0, 1)))
        here = piece["at"][:, 0] * sign > 0
        out[here] = (piece["at"][here] - a) @ np.stack([across * sign, np.cross(down, across), down], axis=1)
    return out


def png(image):
    out = io.BytesIO()
    Image.fromarray((np.clip(image, 0, 1) * 255).round().astype(np.uint8)).save(out, "PNG", optimize=True)
    return out.getvalue()


def write_arms(out, skeleton, mesh, image, clips, name, fingers=None):
    """One GLB: the skeleton, `mesh` on it drawn with `image`, and every clip, its fingers held at `fingers` if given."""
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
    copied = {}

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
            if joint not in skeleton.at or joint in held:
                continue
            sampler = clip["samplers"][channel["sampler"]]
            channels.append({"sampler": len(samplers), "target": {"node": skeleton.order.index(joint), "path": path}})
            samplers.append({"input": copy(sampler["input"]), "output": copy(sampler["output"]), "interpolation": "LINEAR"})
        for joint, turn in held.items():
            channels.append({"sampler": len(samplers), "target": {"node": skeleton.order.index(joint), "path": "rotation"}})
            samplers.append({"input": start, "output": turn, "interpolation": "LINEAR"})
        doc["animations"].append({"name": clip["name"], "samplers": samplers, "channels": channels})
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    glb.write(out, doc, builder.blob)


def split(pieces, body, skeleton):
    """The pieces as one mesh, a vertex cut wherever its islands on the sheet part."""
    joined = {"at": [], "normal": [], "uv": [], "weights": [], "faces": []}
    base = 0
    order = [body.joints.index(name) if name in body.joints else None for name in skeleton.order]
    for piece in pieces:
        corners = np.concatenate([piece["faces"].reshape(-1, 1), np.round(piece["sheet"].reshape(-1, 2) * 64)], axis=1)
        _, first, back = np.unique(corners, axis=0, return_index=True, return_inverse=True)
        source = piece["faces"].ravel()[first]
        joined["at"].append(piece["fitted"][source])
        joined["normal"].append(piece["normal"][source])
        joined["weights"].append(np.stack([piece["weights"][source, i] if i is not None else np.zeros(len(source)) for i in order], axis=1))
        joined["uv"].append(piece["sheet"].reshape(-1, 2)[first] / ATLAS)
        joined["faces"].append(back.reshape(-1, 3) + base)
        base += len(first)
    return {key: np.concatenate(rows) for key, rows in joined.items()}


def build_set(name, skeleton_path, clips_path, out):
    spec, skeleton = json.loads(SPEC.read_text()), Skeleton(skeleton_path)
    painted = spec["sets"][name]["paint"]
    with tempfile.TemporaryDirectory() as td:
        body = export(recipe_of(spec, name), Path(td), name)
    pieces = pieces_of(body, painted)
    for piece in pieces:
        piece["fitted"] = fitted(body, piece, skeleton, spec["scale"])
        piece["at"] = piece["fitted"]
        piece["along"] = down_limb(piece, skeleton)
    texel = atlas(pieces)
    lights = {side: unit(back + thumb * .35) for side in "lr" for back, thumb in [skeleton.back(side)]}

    def light_of(piece):
        if piece["kind"] in ("legs", "boots"):
            return np.tile(unit(np.array((0, .6, .8))), (len(piece["at"]), 1))
        return np.where(piece["at"][:, :1] > 0, lights["l"], lights["r"])

    mesh = split(pieces, body, skeleton)
    write_arms(out / f"arms-{name}.glb", skeleton, mesh, painted_sheet(pieces, painted, light_of), glb.Clips(clips_path), f"arms-{name}")
    return f"arms-{name}: {len(mesh['faces'])} triangles, {texel * 1000:.1f} mm texels"


def build_body(skeleton_path, out):
    """The arms grips are solved on, with no clips: the set the rig was measured on."""
    definition = json.loads(DEFINITION.read_text())
    name = next(n for n, files in definition["armSets"].items() if files["model"] == definition["rig"]["model"])
    build_set(name, skeleton_path, skeleton_path, out)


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
        rings = [(hip + (knee - hip) * FROM["thigh"], (thigh,)), (hip + (knee - hip) * .7, (thigh,)), (knee, (thigh, calf)), (knee + (ankle - knee) * .45, (calf,)),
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
        streaks = paint.lattice_noise(np.stack(np.meshgrid(np.arange(size) / 5, np.arange(size // 4) / 6, [0.]), axis=-1).reshape(-1, 3), np.ones(3), 5)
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
    parser.add_argument("action", choices=("skeleton", "old-skeleton", "body", "build", "claws", "fit"))
    parser.add_argument("paths", nargs="+", type=Path)
    args = parser.parse_args()
    if args.action == "skeleton":
        write_skeleton(*args.paths)
    elif args.action == "old-skeleton":
        write_skeleton(*args.paths, old=True)
    elif args.action == "body":
        build_body(*args.paths)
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
