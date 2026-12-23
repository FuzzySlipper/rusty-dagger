#!/usr/bin/env python3
"""
The first-person animation lab: the game's arms, weapons and holds in Asset Studio, from the held definition alone.

  lab.py setup                               the FPS context and a weapon rig for every held item, in local/build/fp-arms/lab
  lab.py preview ITEM ACTION [--out PNG]     the game's view of an attack at its beats: idle, cocked, strike, held, back
  lab.py trace ITEM CLIP [--out SPEC]        a draft camera-space spec that follows a clip the arms already play
  lab.py bake [CLIP...]                      the lab's own clips onto the arms' skeleton
  lab.py merge CLIPS.glb                     puts them in place of the clips they are named after (build.sh runs it)

ITEM is an item template (113 is the dagger, 120 the longsword) and ACTION one of its family's strikes (fastA, powerOut,
kick). A clip made in the lab is a motion spec whose `name` is the clip it replaces and whose `heldItem` is the item it was made with.
Ours are tracked in authoring/motion/fps. A spec that `trace` drafted from a bought clip is derived from it and must stay
in local/authoring/fp-lab, which Git ignores, until its keys are reworked into our own.

A weapon key takes one thing the studio doesn't know: `forearm`, the way the arm runs from hand to elbow as
[right, up, forward]. It decides how much sleeve the view shows. Without it the arm goes where a body's would.

The game's arms are drawn larger than life (`scale` in authoring/specs/fp-arms/arms.json), which no solver with a body behind it
can reach through. So the lab holds everything at life size, weapon included. Shrunk about the eye it is the same picture,
and only `merge` brings a finished clip up to the game's size.
"""
import argparse
import json
import os
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
from arms import ROOT, SPEC, Skeleton, turned  # noqa: E402

ART = ROOT / "content/worldrpg/packs/daggerfall.art-replacements"
DEFINITION = ART / "first-person/daggerfall.held.json"
WORK = ROOT / "local/build/fp-arms"
LAB = WORK / "lab"
ARMS = WORK / "staging/first-person"
SPECS = (ROOT / "authoring/motion/fps", ROOT / "local/authoring/fp-lab")
CONTEXT = ROOT / "authoring/motion/fps-context.json"
STUDIO = Path(os.environ.get("ASSET_STUDIO") or ROOT.parent / "asset-studio") / "bin/studio"
# Which of the lab's grip recipes each family's handles are.
RECIPES = {"dagger": "dagger", "sns": "sword", "longsword": "sword", "halberd": "staff"}
TWO_HANDED = ("longsword", "halberd")
SETS = ("male-leather", "male-cloth", "male-chainmail", "female-leather", "female-cloth")
# How close a traced draft stays to the clip it follows: metres, and degrees of the weapon's own axes.
CLOSE, CLOSE_TURN = .025, 12


def definition():
    return json.loads(DEFINITION.read_text())


def larger():
    """How much larger than life the game's arms are."""
    return json.loads(SPEC.read_text())["scale"]


def look_of(held, item):
    """An item's family, model, and where and how the hand holds it."""
    entry = held["items"][item]
    family = held["families"][entry["family"]]
    return entry["family"], entry.get("model") or family["look"]["model"], entry.get("grip") or family["look"]["grip"], entry.get("hold") or family["look"]["hold"]


def canonical_rest(skeleton):
    """The Engine's hand frame at rest: +Y from the wrist to the middle knuckle, +X toward the little finger."""
    wrist, index, middle, pinky = (skeleton.at[f"{n}_r"] for n in ("hand", "index_01", "middle_01", "pinky_01"))
    y = (middle - wrist) / np.linalg.norm(middle - wrist)
    x = pinky - index
    x = x - y * x.dot(y)
    x /= np.linalg.norm(x)
    return np.stack([x, y, np.cross(x, y)], axis=1)


def socket(held, skeleton, item):
    """Where the game puts an item on the hand joint: a turn and a place (metres)."""
    _, _, grip, hold = look_of(held, item)
    canonical, turn = canonical_rest(skeleton), turned(hold).T
    return canonical @ turn, canonical @ (np.array(held["rig"]["palm"]) - turn @ np.array(grip))


def reach_of(model):
    """How far a model's blade runs from its grip, and how far its butt sticks out behind: its length lies along -Z."""
    doc, _ = glb.read(ART / model)
    spans = [doc["accessors"][p["attributes"]["POSITION"]] for m in doc["meshes"] for p in m["primitives"]]
    return -min(s["min"][2] for s in spans), max(s["max"][2] for s in spans)


def off_grip(held, clips, family, turn, at):
    """How far behind (+) or ahead (-) of the grip the other hand holds a two-hander, along its handle, in the family's idle."""
    world = clips.world(held["families"][family]["idle"]["clip"], [0])
    hand, knuckle = world["hand_r"][0], world["middle_01_l"][0, :3, 3]
    axes = np.linalg.svd(hand[:3, :3])
    square = axes[0] @ axes[2]
    return float(((square @ turn).T @ (knuckle - hand[:3, 3] - square @ at))[2])


def rig_of(held, skeleton, clips, item):
    family, model, _, _ = look_of(held, item)
    turn, at = socket(held, skeleton, item)
    tip, butt = reach_of(model)
    off = {}
    if family in TWO_HANDED:
        z = round(off_grip(held, clips, family, turn, at), 4)
        off = {"offHand": {"point": [0, 0, z], "axis": [0, 0, -1], "facing": [0, 1, 0], "radiusM": .015, "lengthM": .1}}
    return {
        "schema": "asset-studio.weapon-rig/1", "id": f"item-{item}", "weapon": str(ART / model), "recipe": RECIPES[family], "side": "R", "handBone": "hand_r",
        "socket": {"position": (at / larger()).round(5).tolist(), "quaternion": glb.quaternion_of(turn).round(6).tolist(), "scale": round(1 / larger(), 6)},
        "aim": {"origin": [0, 0, 0], "axis": [0, 0, -1], "up": [0, 1, 0], "muzzle": [0, 0, -tip]},
        "parts": {"primaryGrip": {"point": [0, 0, 0], "axis": [0, 0, -1], "facing": [0, 1, 0], "radiusM": .015, "lengthM": .12}, **off,
                  "tip": {"point": [0, 0, -tip], "dir": [0, 0, -1]}, "pommel": {"point": [0, 0, butt], "dir": [0, 0, 1]},
                  "cuttingEdge": {"start": [0, 0, -.12], "end": [0, 0, -tip], "point": [0, 0, -(tip + .12) / 2], "dir": [0, 1, 0], "planeNormal": [1, 0, 0], "kind": "edge"}},
    }


def held_items(held):
    """The items a hand swings: bows are aimed by clips of their own (build.py) and seated on the other hand."""
    return [item for item, entry in held["items"].items() if entry["family"] in RECIPES]


def listing(held):
    """What the Asset Studio tab (studio-plugins/fps-lab.mjs) offers: every set of arms, and every item with its strikes' clips."""
    near = lambda path: str(path.relative_to(ROOT))
    camera = json.loads(CONTEXT.read_text())["camera"]
    weapons = []
    for item in held_items(held):
        family, model, _, _ = look_of(held, item)
        weapons.append({"id": item, "label": f"{Path(model).stem.replace('-', ' ')} ({item})", "glb": near(ART / model), "weaponRig": near(LAB / f"rigs/{item}.weapon-rig.json"),
                        "recipe": RECIPES[family], "defaultAnimation": held["families"][family]["strikes"]["fastA"]["clip"], "default": item == "120"})
    return {"defaultTab": "fps", "viewportMode": "split", "fpsContext": near(CONTEXT), "camera": {**camera, "crosshair": True, "safeZone": True},
            "characters": [{"id": name, "label": name.replace("-", " "), "glb": near(LAB / f"arms/{name}.glb"), "camera": camera, "default": name == "male-leather"} for name in SETS],
            "weapons": weapons,
            "animations": {"specDir": near(SPECS[0]), "includeEmbedded": True, "embeddedPrefix": "FPP_", "default": held["families"]["sns"]["strikes"]["fastA"]["clip"]}}


def setup():
    held, skeleton, clips = definition(), Skeleton(WORK / "skeleton.glb"), glb.Clips(WORK / "arms-clips.glb")
    (LAB / "rigs").mkdir(parents=True, exist_ok=True)
    (LAB / "arms").mkdir(exist_ok=True)
    glb.resized(WORK / "skeleton.glb", LAB / "skeleton.glb", 1 / larger(), skeleton.eye)
    # Before a first build there are no arms to show, and the skeleton with its clips stands in.
    for name in SETS:
        built = ARMS / f"arms-{name}.glb"
        glb.resized(built if built.exists() else WORK / "arms-clips.glb", LAB / f"arms/{name}.glb", 1 / larger(), skeleton.eye)
    for item in held_items(held):
        (LAB / f"rigs/{item}.weapon-rig.json").write_text(json.dumps(rig_of(held, skeleton, clips, item), indent=1))
    (LAB / "lab.json").write_text(json.dumps(listing(held), indent=1))
    print(f"{LAB}: {len(held_items(held))} weapon rigs")


def studio(*args):
    run = subprocess.run([str(STUDIO), "motion", *map(str, args), "--json"], capture_output=True, text=True)
    if run.returncode:
        raise SystemExit(f"studio motion {args[0]} failed: {(run.stderr or run.stdout)[-1500:]}")
    return json.loads(run.stdout)


def beats(strike, length):
    """The moments that tell an attack: idle, cocked, the strike, its follow-through, and the way back."""
    marks = strike.get("marks") or {"start": 0, "strike": .2, "recover": .4, "end": 1}
    share = [marks["start"], marks["strike"] * .6 + marks["start"] * .4, marks["strike"], (marks["strike"] + marks["recover"]) / 2, marks["recover"], (marks["recover"] + marks["end"]) / 2]
    return [round(s * length, 3) for s in share]


def preview(item, action, out, arms="male-leather"):
    held = definition()
    family, model, _, _ = look_of(held, item)
    strike = strike_of(held, item, action)
    model_path = LAB / f"arms/{arms}.glb"
    times = beats(strike, glb.Clips(model_path).length(strike["clip"]))
    out.parent.mkdir(parents=True, exist_ok=True)
    studio("preview", "--glb", model_path, "--clip", strike["clip"], "--fps-context", CONTEXT, "--prop", ART / model, "--weapon-rig", LAB / f"rigs/{item}.weapon-rig.json",
           "--views", "fps", "--clean", "--times", ",".join(map(str, times)), "--size", 640, "--out", out)
    print(f"{out}: {strike['clip']} at {times}")


def strike_of(held, item, name):
    """The strike an item plays by an action's name, or by its clip's."""
    strikes = held["families"][held["items"][item]["family"]]["strikes"]
    return strikes.get(name) or next((s for s in strikes.values() if s.get("clip") == name), {"clip": name})


def swing(clips, clip, item, times):
    """Where the game's eye sees a clip carry an item: its grip, and the ways its point and its edge face, as [right, up, forward]."""
    rig = json.loads((LAB / f"rigs/{item}.weapon-rig.json").read_text())
    eye = np.array(json.loads(CONTEXT.read_text())["camera"]["eyeAnchorM"])
    hand = clips.world(clip, times)["hand_r"]
    size = np.linalg.norm(hand[:, :3, 0], axis=1)[:, None, None]
    turn = hand[:, :3, :3] / size
    grip = hand[:, :3, 3] + (turn @ np.array(rig["socket"]["position"])) - eye
    turn = turn @ glb.turn_of(np.array([rig["socket"]["quaternion"]], dtype=float))[0]
    sides = np.array([-1, 1, 1])
    return grip * sides, turn @ np.array([0, 0, -1.]) * sides, turn @ np.array([0, 1., 0]) * sides


def trace(item, name, out):
    """A draft spec that takes an item along a converted clip's path, with as few keys as keep to it."""
    held, clips = definition(), glb.Clips(LAB / "arms/male-leather.glb")
    strike = strike_of(held, item, name)
    clip, family = strike["clip"], held["items"][item]["family"]
    length = clips.length(clip)
    times = np.linspace(0, length, max(2, round(length * 60)) + 1)
    paths = swing(clips, clip, item, times)
    joints = clips.world(clip, times)
    forearm = (joints["lowerarm_r"] - joints["hand_r"])[:, :3, 3] * np.array([-1, 1, 1])
    forearm /= np.linalg.norm(forearm, axis=1, keepdims=True)
    marks = strike.get("marks")
    kept = sorted({0, len(times) - 1, *(int(np.abs(times - marks[m] * length).argmin()) for m in ("strike", "recover") if marks)})
    while len(kept) < len(times):
        off = np.zeros(len(times))
        for path, close in zip(paths, (CLOSE, np.radians(CLOSE_TURN), np.radians(CLOSE_TURN))):
            between = np.stack([np.interp(times, times[kept], path[kept, i]) for i in range(3)], axis=1)
            if path is not paths[0]:
                between /= np.linalg.norm(between, axis=1, keepdims=True)
            off = np.maximum(off, np.linalg.norm(path - between, axis=1) / close)
        if off.max() <= 1:
            break
        kept = sorted({*kept, int(off.argmax())})
    keys = []
    for i in kept:
        grip, point, edge = (p[i] for p in paths)
        reach = np.linalg.norm(grip)
        keys.append({"t": round(float(times[i]), 4), "pos": [round(float(v), 3) for v in (*np.degrees([np.arctan2(grip[0], grip[2]), np.arcsin(grip[1] / reach)]), reach)],
                     "aim": [round(float(v), 1) for v in np.degrees([np.arctan2(point[0], point[2]), np.arcsin(np.clip(point[1], -1, 1))])],
                     "edgeDir": edge.round(3).tolist(), "forearm": forearm[i].round(2).tolist(), "ease": "linear"})
    spec = {"schema": "motion-spec/1", "rig": "parahuman-mpfb-123-v1", "id": clip.lower(), "name": clip, "heldItem": item,
            "description": f"DRAFT traced from the bought clip {clip}: derived from it, so never commit it. Rework the keys into our own first.",
            "fps": 60, "duration": round(float(length), 4), "loop": False, "stance": "relaxed"}
    if marks:
        spec["marks"] = {m: round(v * float(length), 4) for m, v in marks.items()}
    spec["layers"] = [{"weaponIk": "R", "curve": "eased", "mode": "set", "leadWith": "cuttingEdge", "elbowDrop": .5, **({"lockOffHand": True} if family in TWO_HANDED else {}), "label": f"Follows {clip}", "keys": keys}]
    out = out or SPECS[1] / f"{clip}.motion.json"
    if out.resolve().is_relative_to(SPECS[0]):
        raise SystemExit(f"{out} is tracked, and a traced clip is derived from the bought one: write it under {SPECS[1]}")
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(spec, indent=1) + "\n")
    print(f"{out}: {len(keys)} keys over {length:.2f} s, item {item}")


def specs():
    """The lab's clips: each spec by the clip it replaces. A draft in the ignored folder wins over a tracked one."""
    found = {}
    for folder in SPECS:
        for path in sorted(folder.glob("*.motion.json")):
            spec = json.loads(path.read_text())
            if "heldItem" not in spec:
                raise SystemExit(f"{path}: no heldItem, the item template it is made with")
            found[spec["name"]] = (path, spec)
    return found


def targets(keys):
    """A weapon layer's keys as times, grips and turns: metres from the eye and matrices, all in the model's own space."""
    right, up, reach = np.array([k["pos"] for k in keys], dtype=float).T
    mirror = np.array([-1, 1, 1])
    toward = lambda yaw, pitch: np.stack([np.cos(pitch) * np.sin(yaw), np.sin(pitch), np.cos(pitch) * np.cos(yaw)], axis=-1) * mirror
    point = toward(*np.radians(np.array([k["aim"][:2] for k in keys], dtype=float)).T)
    edge = np.array([k["edgeDir"] for k in keys], dtype=float) * mirror
    edge -= point * (edge * point).sum(axis=1, keepdims=True)
    edge /= np.linalg.norm(edge, axis=1, keepdims=True)
    # An item runs along its -Z with its edge toward +Y.
    return np.array([k["t"] for k in keys]), toward(np.radians(right), np.radians(up)) * reach[:, None], np.stack([np.cross(edge, -point), edge, -point], axis=2)


def turning(times, at, turns):
    """Turns at some times, carried smoothly to others."""
    q = np.array([glb.quaternion_of(m) for m in turns])
    for k in range(1, len(q)):
        q[k] *= 1 if q[k] @ q[k - 1] >= 0 else -1
    between = np.stack([np.interp(times, at, q[:, i]) for i in range(4)], axis=1)
    return glb.turn_of(between / np.linalg.norm(between, axis=1, keepdims=True))


def lines_of(keys, side, times, solved):
    """The way a forearm runs, hand to elbow, at each time: a key's `forearm` [right, up, forward], or else the solve's."""
    named = [k for k in keys if "forearm" in k]
    if side != "r" or not named:
        return solved
    ways = np.array([k["forearm"] for k in named], dtype=float) * np.array([-1, 1, 1])
    found = np.stack([np.interp(times, [k["t"] for k in named], ways[:, i]) for i in range(3)], axis=1)
    return found / np.linalg.norm(found, axis=1, keepdims=True)


def swung(before, after):
    """The shortest turns that carry unit vectors onto others."""
    q = np.hstack([np.cross(before, after), 1 + (before * after).sum(axis=1, keepdims=True)])
    return glb.turn_of(q / np.linalg.norm(q, axis=1, keepdims=True))


def settle(baked, spec):
    """
    Turns the studio's solve into a clip for arms with no body: the shoulder slides, out of view, so the item meets every
    key exactly; a second hand stays on its handle and the fingers hold as the family's idle has them; and what the spec
    doesn't drive goes on with the idle.
    Returns the furthest a shoulder slid, in metres.
    """
    held, item, name = definition(), str(spec["heldItem"]), spec["name"]
    family = held["items"][item]["family"]
    source, arms = glb.Clips(baked), glb.Clips(LAB / "arms/male-leather.glb")
    clip, idle = next(iter(source.clips)), held["families"][family]["idle"]["clip"]
    length = source.length(clip)
    times = np.linspace(0, length, round(length * 60) + 1)
    names, above = arms.names, {arms.names[c]: arms.names[p] for c, p in arms.parent.items()}
    skin = source.doc["skins"][0]
    binds = glb.values(source.doc, source.blob, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
    solved = source.world(clip, times)
    # The arms' joints are unturned at rest, so a joint's turn from its bind is its turn here.
    turns = {source.names[j]: (solved[source.names[j]] @ m)[:, :3, :3] for j, m in zip(skin["joints"], binds)}
    pelvis = solved["pelvis"][:, :3, 3] - np.linalg.inv(binds[[source.names[j] for j in skin["joints"]].index("pelvis")])[:3, 3]
    rest = {n: m[0][:3, 3] for n, m in arms.world(None, [0]).items()}
    world = arms.world(idle, times % arms.length(idle))
    local = {n: np.linalg.inv(world[above[n]]) @ world[n] if n in above else world[n] for n in turns if n in names}

    def solved_at(joint):
        """Where the solve has a joint, on the arms' own bones."""
        if joint not in above or above[joint] not in turns:
            return rest[joint] + pelvis
        return solved_at(above[joint]) + (turns[above[joint]] @ (rest[joint] - rest[above[joint]]))

    layer = next((x for x in spec["layers"] if x.get("weaponIk") == "R" and x.get("mode", "set") == "set"), None)
    if layer is None:
        raise SystemExit(f"{name}: the lab makes weapon clips, and this spec has no weaponIk layer for the right hand")
    rig = json.loads((LAB / f"rigs/{item}.weapon-rig.json").read_text())
    eye, seat, seated = np.array(json.loads(CONTEXT.read_text())["camera"]["eyeAnchorM"]), np.array(rig["socket"]["position"]), glb.turn_of(np.array(rig["socket"]["quaternion"]))
    at, grips, aims = targets(layer["keys"])
    near = [int(np.abs(times - t).argmin()) for t in at]
    # What the solve misses at each key is made up there, and shared out between keys.
    hand = turning(times, at, (aims @ seated.T) @ np.swapaxes(turns["hand_r"][near], 1, 2)) @ turns["hand_r"]
    reached = solved_at("hand_r") + hand @ seat
    slide = np.stack([np.interp(times, at, (eye + grips - reached[near])[:, i]) for i in range(3)], axis=1)
    wrists = {"r": (hand, solved_at("hand_r") + slide)}
    if layer.get("lockOffHand"):
        off = np.linalg.inv(world["hand_r"][0]) @ world["hand_l"][0]
        wrists["l"] = (hand @ off[:3, :3], wrists["r"][1] + hand @ off[:3, 3])

    placed, placed_turns, slid = dict(world), {}, 0
    for side, (turn, wrist) in wrists.items():
        line = solved_at(f"lowerarm_{side}") - solved_at(f"hand_{side}")
        line /= np.linalg.norm(line, axis=1, keepdims=True)
        swing_by = swung(line, lines_of(layer["keys"], side, times, line))
        placed_turns[f"lowerarm_{side}"] = swing_by @ turns[f"lowerarm_{side}"]
        # The upper arm runs from the elbow back toward the idle's shoulder, so its cut end stays behind the eye.
        reach = solved_at(f"lowerarm_{side}") - solved_at(f"upperarm_{side}")
        length_up = np.linalg.norm(reach, axis=1, keepdims=True)
        elbow = wrist + (swing_by @ (solved_at(f"lowerarm_{side}") - solved_at(f"hand_{side}"))[..., None])[..., 0]
        home = world[f"upperarm_{side}"][:, :3, 3]
        way = (elbow - home) / np.linalg.norm(elbow - home, axis=1, keepdims=True)
        placed_turns[f"upperarm_{side}"] = swung(reach / length_up, way) @ turns[f"upperarm_{side}"]
        shoulder = elbow - way * length_up
        slid = max(slid, np.linalg.norm(shoulder - home, axis=1).max())
        along = rest[f"hand_{side}"] - rest[f"lowerarm_{side}"]
        along /= np.linalg.norm(along)
        # The forearm shares the hand's roll about it, or the cuff would wring.
        q = np.array([glb.quaternion_of(m) for m in np.swapaxes(placed_turns[f"lowerarm_{side}"], 1, 2) @ turn])
        roll = np.unwrap(2 * np.arctan2(q[:, :3] @ along, q[:, 3]))
        roll -= 2 * np.pi * np.round(roll.mean() / (2 * np.pi))
        for joint, share in ((f"upperarm_{side}", 0), (f"lowerarm_{side}", 0), (f"lowerarm_twist_01_{side}", .45), (f"lowerarm_twist_02_{side}", .85), (f"hand_{side}", None)):
            m = np.tile(np.eye(4), (len(times), 1, 1))
            m[:, :3, 3] = wrist + (swing_by @ (solved_at(joint) - solved_at(f"hand_{side}"))[..., None])[..., 0]
            if joint.startswith("upperarm"):
                m[:, :3, 3] = shoulder
            m[:, :3, :3] = placed_turns.get(joint, turn)
            if share:
                half = (roll * share / 2)[:, None]
                m[:, :3, :3] = placed_turns[f"lowerarm_{side}"] @ glb.turn_of(np.hstack([np.sin(half) * along, np.cos(half)]))
            placed[joint] = m
            local[joint] = np.linalg.inv(placed[above[joint]]) @ m

    doc, builder = {"asset": {"version": "2.0", "generator": "lab.py"}, "scene": 0}, glb.Builder()
    order = list(local)
    doc["nodes"] = [{"name": n, "translation": (rest[n] - (rest[above[n]] if above.get(n) in local else 0)).tolist()} for n in order]
    for n in order:
        if above.get(n) in local:
            doc["nodes"][order.index(above[n])].setdefault("children", []).append(order.index(n))
    doc["scenes"] = [{"nodes": [i for i, n in enumerate(order) if above.get(n) not in local]}]
    inverse = np.tile(np.eye(4, dtype=np.float32), (len(order), 1, 1))
    inverse[:, :3, 3] = [-rest[n] for n in order]
    doc["skins"] = [{"joints": list(range(len(order))), "inverseBindMatrices": builder.add(inverse.transpose(0, 2, 1).reshape(-1, 16), "MAT4")}]
    when, channels, samplers = builder.add(times.astype(np.float32), "SCALAR", bounds=True), [], []
    for i, n in enumerate(order):
        rows = np.array([glb.quaternion_of(m) for m in local[n][:, :3, :3]])
        for k in range(1, len(rows)):
            rows[k] *= 1 if rows[k] @ rows[k - 1] >= 0 else -1
        for path, values, kind in (("rotation", rows, "VEC4"), ("translation", local[n][:, :3, 3], "VEC3")):
            if path == "rotation" or np.abs(values - doc["nodes"][i]["translation"]).max() > 1e-5:
                samplers.append({"input": when, "output": builder.add(values.astype(np.float32), kind), "interpolation": "LINEAR"})
                channels.append({"sampler": len(samplers) - 1, "target": {"node": i, "path": path}})
    doc["animations"] = [{"name": name, "channels": channels, "samplers": samplers}]
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    glb.write(baked, doc, builder.blob)
    return float(slid)


def bake(names, out):
    """Bakes lab specs with the weapon and hold the game gives them; returns each clip's GLB."""
    found = specs()
    unknown = [n for n in names if n not in found]
    if unknown:
        raise SystemExit(f"no spec for {', '.join(unknown)}: the lab has {', '.join(found) or 'none'}")

    def one(name):
        path, spec = found[name]
        item = str(spec["heldItem"])
        done = out / f"{name}.glb"
        report = studio("bake", path, "--rig", "mpfb-57-fps", "--fps-context", CONTEXT, "--reference-rig", LAB / "skeleton.glb",
                        "--prop", ART / look_of(definition(), item)[1], "--weapon-rig", LAB / f"rigs/{item}.weapon-rig.json", "--skeleton-only", "--no-diagnostics", "--out", done)
        if not report.get("ok", True):
            raise SystemExit(f"{name}: {json.dumps(report)[:1500]}")
        slid = settle(done, spec)
        print(f"{name}: shoulder slides up to {slid * 100:.0f} cm")
        return name, done

    with ThreadPoolExecutor(4) as pool:
        return dict(pool.map(one, names or list(found)))


def merge(clips_path):
    """Puts the lab's clips into the arms' clip pack under the names the definition plays."""
    names = list(specs())
    if not names:
        return print("no lab clips: every clip is the converted one")
    setup()
    with tempfile.TemporaryDirectory() as td:
        baked = bake(names, Path(td))
        eye = Skeleton(WORK / "skeleton.glb").eye
        for path in baked.values():
            glb.resized(path, path, larger(), eye)
        pack = glb.Clips(clips_path)
        strangers = [n for n in names if n not in pack.clips]
        if strangers:
            raise SystemExit(f"the held definition plays no {', '.join(strangers)}")
        doc, builder, copied = pack.doc, glb.Builder(), {}

        def copy(source, index, tag):
            if (tag, index) not in copied:
                accessor = source.doc["accessors"][index]
                copied[tag, index] = builder.add(glb.values(source.doc, source.blob, index).astype(np.float32), accessor["type"], bounds=accessor["type"] == "SCALAR")
            return copied[tag, index]

        animations = []
        for name, clip in pack.clips.items():
            source = glb.Clips(baked[name]) if name in baked else pack
            clip = next(iter(source.clips.values())) if name in baked else clip
            tag = name if name in baked else ""
            channels = [c for c in clip["channels"] if source.names[c["target"]["node"]] in pack.names]
            animations.append({"name": name, "channels": [{"sampler": i, "target": {"node": pack.names.index(source.names[c["target"]["node"]]), "path": c["target"]["path"]}} for i, c in enumerate(channels)],
                               "samplers": [{"input": copy(source, clip["samplers"][c["sampler"]]["input"], tag), "output": copy(source, clip["samplers"][c["sampler"]]["output"], tag),
                                             "interpolation": "LINEAR"} for c in channels]})
        for skin in doc.get("skins", []):
            if "inverseBindMatrices" in skin:
                skin["inverseBindMatrices"] = copy(pack, skin["inverseBindMatrices"], "")
        doc.pop("meshes", None)
        doc["animations"], doc["bufferViews"], doc["accessors"] = animations, builder.views, builder.accessors
        glb.write(clips_path, doc, builder.blob)
    print(f"lab clips: {', '.join(names)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("setup")
    show = commands.add_parser("preview")
    show.add_argument("item")
    show.add_argument("action")
    show.add_argument("--arms", default="male-leather")
    show.add_argument("--out", type=Path)
    follow = commands.add_parser("trace")
    follow.add_argument("item")
    follow.add_argument("clip", help="an action (fastA) or a clip's name")
    follow.add_argument("--out", type=Path)
    make = commands.add_parser("bake")
    make.add_argument("clips", nargs="*")
    make.add_argument("--out", type=Path, default=LAB / "baked")
    put = commands.add_parser("merge")
    put.add_argument("pack", type=Path)
    args = parser.parse_args()
    if args.command == "setup":
        setup()
    elif args.command == "preview":
        preview(args.item, args.action, args.out or LAB / f"previews/{args.item}-{args.action}.png", args.arms)
    elif args.command == "trace":
        trace(args.item, args.clip, args.out)
    elif args.command == "bake":
        args.out.mkdir(parents=True, exist_ok=True)
        for name, path in bake(args.clips, args.out).items():
            print(f"{name}: {path}")
    else:
        merge(args.pack)


if __name__ == "__main__":
    main()
