#!/usr/bin/env python3
"""
The first-person animation lab: the game's arms, weapons and holds in Asset Studio, from the held definition alone.

  lab.py setup                               the FPS context and a weapon rig for every held item, in local/build/fp-arms/lab
  lab.py preview ITEM ACTION [--shield N]    the game's view of an attack at its beats (idle, cocked, strike, held, back), or of a
                                             guard's raise, hold, lower or parry
  lab.py trace ITEM CLIP [--out SPEC]        a draft camera-space spec that follows a clip the arms already play
  lab.py try [CLIP...]                       bakes them into the lab's arms, to preview and scrub at once
  lab.py bake [CLIP...]                      the lab's own clips onto the arms' skeleton
  lab.py merge CLIPS.glb                     puts them in place of the clips they are named after (build.sh runs it)

ITEM is an item template (113 is the dagger, 120 the longsword), or for `preview` a family that holds nothing (unarmed), and
ACTION one of its family's strikes (fastA, powerOut, kick, cast). A clip made in the lab is a motion spec whose `name` is the clip it replaces and whose `heldItem` is the item it was made with.
Ours are tracked in authoring/motion/fps. A spec that `trace` drafted from a bought clip is derived from it and must stay
in local/authoring/fp-lab, which Git ignores, until its keys are reworked into our own.

Beside its weapon layer a spec may move what the studio's solve leaves alone. Each is {"keys": [...]}, or {"from": CLIP} for
another spec's keys, and places are metres [right, up, forward] from the eye:
  offHand, mainHand   a hand holding nothing: `at` its wrist, the way its `fingers` and `palm` face, its `forearm`, and `curl`, from
                      0, open, to 1, a fist (or one each for thumb, index, middle, ring and little finger)
  shield              the off hand by the shield it carries: `at` the shield's middle, the way its `face` and `top` face, `forearm`
  leg                 the kicking leg: `hip`, `foot` (its ankle) and `ankle`, how far the toes are drawn up in degrees
A spec with no weapon names its `family` in place of `heldItem`. In any keys, {"t": 0, "idle": true} is wherever the family's
idle has that hand, weapon or leg, so a clip starts and ends on it whatever the idle becomes.

A weapon key takes one thing the studio doesn't know: `forearm`, the way the arm runs from hand to elbow as
[right, up, forward], and `offForearm`, the same for a two-hander's other arm. They decide how much sleeve the view shows.
Without them the arm goes where a body's would. The weapon keeps its line whatever they say: the Engine turns back a hand bent past
its wrist's range, weapon and all, so the forearm gives way until the wrist is in it.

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
# The bought clips on the arms' skeleton at life size, before any of the lab's take their place: what a new clip starts from.
CONVERTED = LAB / "converted.glb"
# Which of the lab's grip recipes each family's handles are.
RECIPES = {"dagger": "dagger", "sns": "sword", "longsword": "sword", "halberd": "staff"}
TWO_HANDED = ("longsword", "halberd")
# What a spec keys beside its weapon, which the studio leaves to the lab.
PARTS = ("mainHand", "offHand", "shield", "leg")
SETS = ("male-leather", "male-cloth", "male-chainmail", "female-leather", "female-cloth")
# How far a forearm may twist from elbow to wrist before all of it turns, in radians.
TWIST = np.radians(60)
# How close a traced draft stays to the clip it follows: metres, and degrees of the weapon's own axes.
CLOSE, CLOSE_TURN = .025, 12


def definition():
    return json.loads(DEFINITION.read_text())


def clips_played(held):
    """Every clip the definition plays, by where it first says so."""
    found = {}

    def walk(node, path):
        if isinstance(node, dict):
            if isinstance(node.get("clip"), str):
                found.setdefault(node["clip"], path)
            for key, value in node.items():
                walk(value, f"{path}.{key}" if path else key)
        elif isinstance(node, list):
            for i, value in enumerate(node):
                walk(value, f"{path}[{i}]")

    # A mount's gaits are its own model's clips.
    walk({k: v for k, v in held.items() if k != "mount"}, "")
    return found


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
            # Only the baked clips: a spec opened there would play on the studio's own body, with no free hand, shield or leg.
            "animations": {"includeEmbedded": True, "embeddedPrefix": "FPP_", "default": held["families"]["sns"]["strikes"]["fastA"]["clip"]}}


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


def preview(item, action, out, arms="male-leather", shield=None, times=None):
    """ITEM is an item template, or the name of a family that holds nothing. A guard's own moments are spread through it."""
    held = definition()
    armed = item in held["items"]
    family = held["items"][item]["family"] if armed else item
    guard = held["shield"]["guard"] if shield else held["families"][family].get("guard") or {}
    strike = guard.get(action) or strike_of(held, family, action)
    model_path = LAB / f"arms/{arms}.glb"
    length = glb.Clips(model_path).length(strike["clip"])
    times = times or (beats(strike, length) if "marks" in strike else [round(length * s, 3) for s in (0, .2, .4, .6, .8, 1)])
    out.parent.mkdir(parents=True, exist_ok=True)
    weapon = ("--prop", ART / look_of(held, item)[1], "--weapon-rig", LAB / f"rigs/{item}.weapon-rig.json") if armed else ()
    with tempfile.TemporaryDirectory() as td:
        if shield:
            worn = held["shield"]["items"][shield]
            seat = worn.get("seat") or held["shield"]["seat"]
            glb.carrying(model_path, model_path := Path(td) / "arms.glb", ART / worn["model"], "hand_l", np.array(seat["at"]) / larger(), turned(seat["turn"]), seat["scale"] / larger())
        studio("preview", "--glb", model_path, "--clip", strike["clip"], "--fps-context", CONTEXT, *weapon,
               "--views", "fps", "--clean", "--times", ",".join(map(str, times)), "--size", 640, "--out", out)
    print(f"{out}: {strike['clip']} at {times}")


def strike_of(held, family, name):
    """The strike a family plays by an action's name, or by its clip's."""
    strikes = held["families"][family]["strikes"]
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
    family = held["items"][item]["family"]
    strike = strike_of(held, family, name)
    clip = strike["clip"]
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
            if "heldItem" not in spec and "family" not in spec:
                raise SystemExit(f"{path}: no heldItem, the item template it is made with, and no family")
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
    """The way a forearm runs, hand to elbow, at each time: a key's `forearm` [right, up, forward], or `offForearm` for the other hand, or else the solve's."""
    field = "forearm" if side == "r" else "offForearm"
    named = [k for k in keys if field in k]
    if not named:
        return solved
    ways = np.array([k[field] for k in named], dtype=float) * np.array([-1, 1, 1])
    found = np.stack([np.interp(times, [k["t"] for k in named], ways[:, i]) for i in range(3)], axis=1)
    return found / np.linalg.norm(found, axis=1, keepdims=True)


def swung(before, after):
    """The shortest turns that carry unit vectors onto others."""
    q = np.hstack([np.cross(before, after), 1 + (before * after).sum(axis=1, keepdims=True)])
    return glb.turn_of(q / np.linalg.norm(q, axis=1, keepdims=True))


def dots(a, b):
    return (a * b).sum(axis=1, keepdims=True)


def unit(v):
    return v / np.linalg.norm(v, axis=1, keepdims=True)


def about(axis, radians):
    """Turns about unit axes."""
    half = np.reshape(radians, (-1, 1)) / 2
    return glb.turn_of(np.hstack([np.sin(half) * axis, np.cos(half)]))


def wrist_range(held):
    """How far the Engine lets a wrist bend, in degrees: past it, the game turns the hand back and the weapon with it."""
    return {"flexion": 70, "extension": 60, "radial": 20, "ulnar": 35, "roll": 90, "elbow": 30} | held["rig"].get("wrist", {})


def hand_frame(wrist, index, middle, pinky, side):
    """The Engine's axes for a hand, as columns: across it, along it, and out of its palm or back."""
    y = unit(middle - wrist)
    x = (index - pinky) if side == "l" else (pinky - index)
    x = unit(x - y * dots(x, y))
    return np.stack([x, y, np.cross(x, y)], axis=2)


def bend_of(fore, frame, side):
    """Flexion and ulnar bend in degrees between a forearm (elbow to wrist) and a hand."""
    x, y, z = (np.swapaxes(frame, 1, 2) @ fore[..., None])[..., 0].T
    return np.degrees(np.arctan2(z, y)), -np.degrees(np.arcsin(np.clip(x * (-1 if side == "l" else 1), -1, 1)))


def in_reach(fore, frame, side, limits, spare=2):
    """The forearm nearest the one asked for that the hand can keep its turn on."""
    flexion, ulnar = bend_of(fore, frame, side)
    f = np.radians(np.clip(flexion, spare - limits["extension"], limits["flexion"] - spare))
    u = np.radians(np.clip(ulnar, spare - limits["radial"], limits["ulnar"] - spare))
    return (frame @ np.stack([-np.sin(u) * (-1 if side == "l" else 1), np.cos(u) * np.cos(f), np.cos(u) * np.sin(f)], axis=1)[..., None])[..., 0]


def roll_of(shoulder, elbow, wrist, frame, side):
    """How far a hand is rolled about its forearm from its neutral turn, in degrees, as the Engine has it."""
    sign = -1 if side == "l" else 1
    along, fore = unit(wrist - shoulder), unit(wrist - elbow)
    bend = elbow - shoulder
    bend = unit(bend - along * dots(bend, along))
    inside, thumb = -bend - fore * dots(-bend, fore), -sign * frame[:, :, 0]
    thumb = thumb - fore * dots(thumb, fore)
    return np.degrees(np.arctan2(dots(np.cross(inside, thumb), fore)[:, 0] * sign, dots(inside, thumb)[:, 0]))


def turned_back(world, side, limits):
    """How far the Engine turns a clip's hand back into its wrist's range at each time, in degrees, once the elbow has swung to help."""
    at = lambda n: world[f"{n}_{side}"][:, :3, 3]
    shoulder, elbow, wrist = at("upperarm"), at("lowerarm"), at("hand")
    frame, along = hand_frame(wrist, at("index_01"), at("middle_01"), at("pinky_01"), side), unit(wrist - shoulder)
    least = np.full(len(wrist), np.inf)
    for swing in np.linspace(-limits["elbow"], limits["elbow"], 25):
        moved = shoulder + (about(along, np.full(len(wrist), np.radians(swing))) @ (elbow - shoulder)[..., None])[..., 0]
        flexion, ulnar = bend_of(unit(wrist - moved), frame, side)
        past = lambda value, low, high: np.maximum(0, value - high) + np.maximum(0, -value - low)
        roll = roll_of(shoulder, moved, wrist, frame, side)
        least = np.minimum(least, np.sqrt(past(flexion, limits["extension"], limits["flexion"]) ** 2
                                          + past(ulnar, limits["radial"], limits["ulnar"]) ** 2 + past(roll, limits["roll"], limits["roll"]) ** 2))
    return least


def shares(keys, times):
    """At each time, the key before it, the key after it, and how far it is between them, eased as the studio eases."""
    at = np.array([k["t"] for k in keys], dtype=float)
    after = np.clip(np.searchsorted(at, times, side="right"), 1, len(keys) - 1)
    u = np.clip((times - at[after - 1]) / (at[after] - at[after - 1]), 0, 1)
    ways = {"linear": lambda u: u, "in": lambda u: u * u, "out": lambda u: 1 - (1 - u) ** 2, "inOut": lambda u: u * u * (3 - 2 * u)}
    return after - 1, after, np.array([ways[keys[k].get("ease", "inOut")](x) for k, x in zip(after, u)])


def blended(keys, times, value):
    """What `value(key)` gives, a row for each time, carried from key to key."""
    before, after, share = shares(keys, times)
    rows, each = np.stack([value(k) for k in keys]), np.arange(len(times))
    a, b = rows[before, each], rows[after, each]
    if rows.ndim == 4:
        # Turns go the short way round.
        q = np.array([glb.quaternion_of(m) for m in np.swapaxes(a, 1, 2) @ b])
        half = np.arccos(np.clip(q[:, 3], -1, 1)) * share
        way = q[:, :3] / np.maximum(np.linalg.norm(q[:, :3], axis=1, keepdims=True), 1e-9)
        return a @ glb.turn_of(np.hstack([np.sin(half)[:, None] * way, np.cos(half)[:, None]]))
    return a + (b - a) * share[:, None]


def seen(way):
    """[right, up, forward] in the model's own axes."""
    return np.array(way, dtype=float) * np.array([-1, 1, 1])


def facing(along, out):
    """Axes, as columns, with the second along one way and the third as near another as it can be."""
    y = np.array(along) / np.linalg.norm(along)
    z = out - y * np.dot(out, y)
    z /= np.linalg.norm(z)
    return np.stack([np.cross(y, z), y, z], axis=1)


def hand_keys(held, part, side, rest, eye):
    """A free hand's turn and wrist at a key of its own, or of the shield it carries."""
    frame = hand_frame(*(rest[f"{n}_{side}"][None] for n in ("hand", "index_01", "middle_01", "pinky_01")), side)[0]

    def hand(key):
        # The third axis of a hand comes out of its back.
        return facing(seen(key["fingers"]), -seen(key["palm"])) @ frame.T, eye + seen(key["at"])

    def carrying(key):
        seat = held["shield"]["items"][str(part["item"])].get("seat") or held["shield"]["seat"]
        # A shield's length runs down its +Z and its front is its -X.
        z, y = -seen(key["top"]), None
        x = -seen(key["face"])
        z = z / np.linalg.norm(z)
        x = x - z * np.dot(x, z)
        x /= np.linalg.norm(x)
        y = np.cross(z, x)
        turn = np.stack([x, y, z], axis=1) @ turned(seat["turn"]).T
        return turn, eye + seen(key["at"]) - turn @ np.array(seat["at"]) / larger()

    return carrying if "item" in part else hand


def curled(arms, held, side, rest):
    """Each finger joint's turn at a `curl`: from the resting hand's, open, to a fist's as its punch lands."""
    punch = held["families"]["unarmed"]["strikes"]["fastA" if side == "r" else "fastB"]
    fist = arms.world(punch["clip"], [punch["marks"]["strike"] * arms.length(punch["clip"])])
    above = {arms.names[c]: arms.names[p] for c, p in arms.parent.items()}
    found = {}
    for i, finger in enumerate(("thumb", "index", "middle", "ring", "pinky")):
        for joint in (f"{finger}_0{n}_{side}" for n in (1, 2, 3)):
            q = glb.quaternion_of(fist[above[joint]][0, :3, :3].T @ fist[joint][0, :3, :3])
            way, angle = q[:3] / max(np.linalg.norm(q[:3]), 1e-9), 2 * np.arccos(np.clip(q[3], -1, 1))
            found[joint] = lambda curl, i=i, way=way, angle=angle: about(way[None], [angle * (curl[i] if isinstance(curl, list) else curl)])[0]
    return found


def leg_of(keys, times, world, rest, eye, side="r"):
    """
    A kicking leg's joints, from where its hip and foot are at each key: the knee bends the way a knee does, and the foot
    turns only at the ankle, so it can't twist off the leg. Also how far a key asks the foot beyond the leg's length.
    """
    names = [f"{n}_{side}" for n in ("thigh", "calf", "foot")]
    place = lambda key, field, joint: world[joint][:, :3, 3] if key.get("idle") else np.tile(eye + seen(key[field]), (len(times), 1))
    hip, foot = blended(keys, times, lambda k: place(k, "hip", names[0])), blended(keys, times, lambda k: place(k, "foot", names[2]))
    ankle = blended(keys, times, lambda k: np.full((len(times), 1), float(k.get("ankle", 0))))
    upper, lower = (np.linalg.norm(rest[b] - rest[a]) for a, b in zip(names, names[1:]))
    way, far = unit(foot - hip), np.linalg.norm(foot - hip, axis=1, keepdims=True)
    reach = np.minimum(far, (upper + lower) * .999)
    knee_at = (upper ** 2 - lower ** 2 + reach ** 2) / (2 * reach)
    # A knee points ahead of a standing leg and up from a raised one.
    pole = np.tile([0, .7, .7], (len(times), 1))
    pole = unit(pole - way * dots(pole, way))
    knee = hip + way * knee_at + pole * np.sqrt(np.maximum(upper ** 2 - knee_at ** 2, 0))
    foot = hip + way * reach
    hinge = unit(np.cross(way, pole))

    def bone(a, b, start, end):
        still, moved = unit((rest[b] - rest[a])[None])[0], unit(end - start)
        x = np.array([-1., 0, 0]) - still * -still[0]
        x /= np.linalg.norm(x)
        across = unit(hinge - moved * dots(hinge, moved))
        return np.stack([across, moved, np.cross(across, moved)], axis=2) @ np.stack([x, still, np.cross(x, still)], axis=1).T

    thigh, calf = bone(names[0], names[1], hip, knee), bone(names[1], names[2], knee, foot)
    toes = calf @ about(np.tile([-1., 0, 0], (len(times), 1)), np.radians(ankle))
    made = {}
    for joint, at, turn in zip(names, (hip, knee, foot), (thigh, calf, toes)):
        made[joint] = np.tile(np.eye(4), (len(times), 1, 1))
        made[joint][:, :3, :3], made[joint][:, :3, 3] = turn, at
    return made, float((far - reach).max())


def write_clip(out, name, times, local, above, rest):
    """One clip as a GLB of its own: each joint's matrices in its parent, on the arms' resting skeleton."""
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
    when, once = (builder.add(t.astype(np.float32), "SCALAR", bounds=True) for t in (times, times[:1]))
    channels, samplers = [], []
    for i, n in enumerate(order):
        rows = np.array([glb.quaternion_of(m) for m in local[n][:, :3, :3]])
        for k in range(1, len(rows)):
            rows[k] *= 1 if rows[k] @ rows[k - 1] >= 0 else -1
        for path, values, kind in (("rotation", rows, "VEC4"), ("translation", local[n][:, :3, 3], "VEC3")):
            if path == "rotation" or np.abs(values - doc["nodes"][i]["translation"]).max() > 1e-5:
                # What never moves needs one key.
                still = np.abs(values - values[0]).max() < 1e-5
                samplers.append({"input": once if still else when, "output": builder.add((values[:1] if still else values).astype(np.float32), kind), "interpolation": "LINEAR"})
                channels.append({"sampler": len(samplers) - 1, "target": {"node": i, "path": path}})
    doc["animations"] = [{"name": name, "channels": channels, "samplers": samplers}]
    doc["bufferViews"], doc["accessors"] = builder.views, builder.accessors
    glb.write(out, doc, builder.blob)


def part_of(spec, field):
    """What a spec keys beside its weapon: its own keys, or another spec's it names."""
    part = spec.get(field)
    if part and "from" in part:
        path, other = specs()[part["from"]]
        if "keys" not in other.get(field, {}):
            raise SystemExit(f"{spec['name']}: {path.name} has no {field} keys of its own to take")
        part = other[field] | {k: v for k, v in part.items() if k != "from"}
    return part


def weapon_layer(spec):
    return next((x for x in spec.get("layers", []) if x.get("weaponIk") == "R" and x.get("mode", "set") == "set"), None)


def family_of(held, spec):
    return held["items"][str(spec["heldItem"])]["family"] if "heldItem" in spec else spec["family"]


def at_idle(held, spec):
    """The spec with its weapon's `idle` keys filled in: from our own idle's first key, or else from the bought idle."""
    layer = weapon_layer(spec)
    if not layer or not any(k.get("idle") for k in layer["keys"]):
        return spec
    item = str(spec["heldItem"])
    idle = held["families"][family_of(held, spec)]["idle"]["clip"]
    own = specs().get(idle)
    if own:
        start = weapon_layer(own[1])["keys"][0]
        if weapon_layer(own[1]).get("posAt") != layer.get("posAt"):
            raise SystemExit(f"{spec['name']}: its `posAt` must be what {idle} has, for it has `idle` keys")
    else:
        clips = glb.Clips(CONVERTED)
        grip, point, edge = (p[0] for p in swing(clips, idle, item, [0]))
        joints, reach = clips.world(idle, [0]), np.linalg.norm(grip)
        arm = {field: (unit((joints[f"lowerarm_{s}"] - joints[f"hand_{s}"])[:, :3, 3])[0] * np.array([-1, 1, 1])).tolist() for field, s in (("forearm", "r"), ("offForearm", "l"))}
        start = {"pos": [*np.degrees([np.arctan2(grip[0], grip[2]), np.arcsin(grip[1] / reach)]).tolist(), float(reach)],
                 "aim": np.degrees([np.arctan2(point[0], point[2]), np.arcsin(np.clip(point[1], -1, 1))]).tolist(), "edgeDir": edge.tolist(), **arm}
    fill = lambda k: {**start, **{a: v for a, v in k.items() if a != "idle"}} if k.get("idle") else k
    return spec | {"layers": [layer | {"keys": [fill(k) for k in layer["keys"]]}, *(x for x in spec["layers"] if x is not layer)]}


def free_hand(held, spec):
    """
    The spec with its free hand where our own idle rests it, if that idle's spec says: at its `idle` keys, and all through
    when the spec has nothing to say of that hand.
    """
    idle = held["families"][family_of(held, spec)]["idle"]["clip"]
    own = specs().get(idle)
    rests = part_of(own[1], "offHand") if own and spec["name"] != idle else None
    if not rests or part_of(spec, "shield"):
        return spec
    still = {k: v for k, v in rests["keys"][0].items() if k != "t"}
    part = part_of(spec, "offHand") or {"keys": [{"t": 0, "idle": True}, {"t": spec["duration"], "idle": True}]}
    return spec | {"offHand": part | {"keys": [{**still, **{a: v for a, v in k.items() if a != "idle"}} if k.get("idle") else k for k in part["keys"]]}}


def by_hand(held, spec):
    """
    A spec whose layer says `"posAt": "hand"`, keyed again by its item's origin, as the studio wants it, frame by frame.
    A key's `pos` is that origin, by the guard on a blade; but a staff's is its middle, far from the hand that swings it.
    """
    layer = weapon_layer(spec)
    if not layer or layer.get("posAt") != "hand":
        return spec
    keys, mirror = layer["keys"], np.array([-1, 1, 1])
    at, hands, aims = targets(keys)
    times = np.unique(np.round(np.append(np.arange(0, at[-1], 1 / 60), at), 4))
    ahead = look_of(held, str(spec["heldItem"]))[2][2] / larger()
    row = {k["t"]: i for i, k in enumerate(keys)}
    aims = blended(keys, times, lambda k: np.tile(aims[row[k["t"]]], (len(times), 1, 1)))
    grips = blended(keys, times, lambda k: np.tile(hands[row[k["t"]]], (len(times), 1))) - aims[:, :, 2] * ahead
    arms = {f: blended(keys, times, lambda k: np.tile(np.array(k[f], dtype=float), (len(times), 1))) for f in ("forearm", "offForearm") if all(f in k for k in keys)}
    angles = lambda v: [float(np.degrees(np.arctan2(v[0], v[2]))), float(np.degrees(np.arcsin(np.clip(v[1] / np.linalg.norm(v), -1, 1))))]
    made = [{"t": float(t), "pos": [*angles(g * mirror), float(np.linalg.norm(g))], "aim": angles(-a[:, 2] * mirror), "edgeDir": (a[:, 1] * mirror).tolist(),
             "ease": "linear", **{f: v[i].tolist() for f, v in arms.items()}} for i, (t, g, a) in enumerate(zip(times, grips, aims))]
    return spec | {"layers": [{k: v for k, v in layer.items() if k != "posAt"} | {"keys": made}, *(x for x in spec["layers"] if x is not layer)]}


def settle(baked, spec, out):
    """
    Turns the studio's solve (`baked`, or None for a spec with no weapon) into a clip for arms with no body: the shoulder
    slides, out of view, so the item meets every key exactly; a second hand stays on its handle and the fingers hold as the
    family's idle has them; a free hand, a shield and a leg go where the spec keys them; and what it doesn't drive goes on
    with the idle.
    Returns the furthest a shoulder slid, in metres, the furthest a forearm gave way for the wrist, in degrees, and how far
    out of its reach a foot was asked to go, in metres.
    """
    held, name = definition(), spec["name"]
    family, layer = family_of(held, spec), weapon_layer(spec)
    arms, idle = glb.Clips(CONVERTED), held["families"][family_of(held, spec)]["idle"]["clip"]
    length = float(spec["duration"])
    times = np.linspace(0, length, round(length * 60) + 1)
    names, above = arms.names, {arms.names[c]: arms.names[p] for c, p in arms.parent.items()}
    rest = {n: m[0][:3, 3] for n, m in arms.world(None, [0]).items()}
    world = arms.world(idle, times % arms.length(idle))
    eye = np.array(json.loads(CONTEXT.read_text())["camera"]["eyeAnchorM"])
    skeleton = [n for n in names if n in above]
    local = {n: np.linalg.inv(world[above[n]]) @ world[n] if above[n] in skeleton else world[n] for n in skeleton}
    # Where each joint of an arm is and how it is turned before the spec moves it: the studio's solve, or the idle.
    joint_at, turns = lambda j: world[j][:, :3, 3], {n: world[n][:, :3, :3] for n in skeleton}
    solved_turns, solved_at = turns, joint_at
    wrists = {}
    if layer:
        item = str(spec["heldItem"])
        source = glb.Clips(baked)
        clip = next(iter(source.clips))
        skin = source.doc["skins"][0]
        binds = glb.values(source.doc, source.blob, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
        solved = source.world(clip, times)
        # The arms' joints are unturned at rest, so a joint's turn from its bind is its turn here.
        solved_turns = {source.names[j]: (solved[source.names[j]] @ m)[:, :3, :3] for j, m in zip(skin["joints"], binds)}
        pelvis = solved["pelvis"][:, :3, 3] - np.linalg.inv(binds[[source.names[j] for j in skin["joints"]].index("pelvis")])[:3, 3]

        def solved_at(joint):
            """Where the solve has a joint, on the arms' own bones."""
            if joint not in above or above[joint] not in solved_turns:
                return rest[joint] + pelvis
            return solved_at(above[joint]) + (solved_turns[above[joint]] @ (rest[joint] - rest[above[joint]]))

        rig = json.loads((LAB / f"rigs/{item}.weapon-rig.json").read_text())
        seat, seated = np.array(rig["socket"]["position"]), glb.turn_of(np.array(rig["socket"]["quaternion"]))
        at, grips, aims = targets(layer["keys"])
        near = [int(np.abs(times - t).argmin()) for t in at]
        # What the solve misses at each key is made up there, and shared out between keys.
        hand = turning(times, at, (aims @ seated.T) @ np.swapaxes(solved_turns["hand_r"][near], 1, 2)) @ solved_turns["hand_r"]
        reached = solved_at("hand_r") + hand @ seat
        slide = np.stack([np.interp(times, at, (eye + grips - reached[near])[:, i]) for i in range(3)], axis=1)
        wrists["r"] = (hand, solved_at("hand_r") + slide, solved_at, solved_turns)
        if layer.get("lockOffHand"):
            off = np.linalg.inv(world["hand_r"][0]) @ world["hand_l"][0]
            wrists["l"] = (hand @ off[:3, :3], wrists["r"][1] + hand @ off[:3, 3], solved_at, solved_turns)
    lines = {}
    for side, (_, _, placed_at, _) in wrists.items():
        lines[side] = lines_of(layer["keys"], side, times, unit(placed_at(f"lowerarm_{side}") - placed_at(f"hand_{side}")))
    for field, side in (("mainHand", "r"), ("offHand", "l"), ("shield", "l")):
        part = part_of(spec, field)
        if not part:
            continue
        if side == "r" and layer:
            raise SystemExit(f"{name}: mainHand is for a hand with no weapon in it")
        # Its idle is on the handle for a two-hander, wherever the weapon goes, and else where the idle clip has it.
        turn, wrist, *_ = wrists.get(side) or (turns[f"hand_{side}"], joint_at(f"hand_{side}"))
        line = lines.get(side, unit(joint_at(f"lowerarm_{side}") - joint_at(f"hand_{side}")))
        keys, placing, rows = part["keys"], hand_keys(held, part, side, rest, eye), lambda v: np.tile(v, (len(times), *(1,) * np.ndim(v)))
        lines[side] = unit(blended(keys, times, lambda k: line if k.get("idle") else rows(unit(seen(k["forearm"])[None])[0])))
        wrists[side] = (blended(keys, times, lambda k: turn if k.get("idle") else rows(placing(k)[0])),
                        blended(keys, times, lambda k: wrist if k.get("idle") else rows(placing(k)[1])), joint_at, turns)
        for joint, bent in curled(arms, held, side, rest).items():
            # A key that says nothing of the fingers leaves them as the idle holds them.
            still = local[joint][:, :3, :3].copy()
            local[joint] = local[joint].copy()
            local[joint][:, :3, :3] = blended(keys, times, lambda k: rows(bent(k["curl"])) if "curl" in k else still)

    placed, placed_turns, slid, gave, short, limits = dict(world), {}, 0, 0, 0, wrist_range(held)
    for side, (turn, wrist, solved_at, turns_of) in wrists.items():
        line = unit(solved_at(f"lowerarm_{side}") - solved_at(f"hand_{side}"))
        frame = turn @ hand_frame(*(rest[f"{n}_{side}"][None] for n in ("hand", "index_01", "middle_01", "pinky_01")), side)
        asked = lines[side]
        # The weapon keeps its line, and the forearm gives way to what the wrist can do.
        kept = -in_reach(-asked, frame, side, limits)
        gave = max(gave, np.degrees(np.arccos(np.clip(dots(asked, kept), -1, 1))).max())
        swing_by = swung(line, kept)
        placed_turns[f"lowerarm_{side}"] = swing_by @ turns_of[f"lowerarm_{side}"]
        # The upper arm runs from the elbow back toward the idle's shoulder, so its cut end stays behind the eye.
        reach = solved_at(f"lowerarm_{side}") - solved_at(f"upperarm_{side}")
        length_up = np.linalg.norm(reach, axis=1, keepdims=True)
        elbow = wrist + (swing_by @ (solved_at(f"lowerarm_{side}") - solved_at(f"hand_{side}"))[..., None])[..., 0]
        home = world[f"upperarm_{side}"][:, :3, 3]
        way = (elbow - home) / np.linalg.norm(elbow - home, axis=1, keepdims=True)
        placed_turns[f"upperarm_{side}"] = swung(reach / length_up, way) @ turns_of[f"upperarm_{side}"]
        shoulder = elbow - way * length_up
        slid = max(slid, np.linalg.norm(shoulder - home, axis=1).max())
        along = rest[f"hand_{side}"] - rest[f"lowerarm_{side}"]
        along /= np.linalg.norm(along)
        # The forearm shares the hand's roll about it, or the cuff would wring.
        q = np.array([glb.quaternion_of(m) for m in np.swapaxes(placed_turns[f"lowerarm_{side}"], 1, 2) @ turn])
        roll = np.unwrap(2 * np.arctan2(q[:, :3] @ along, q[:, 3]))
        roll -= 2 * np.pi * np.round(roll.mean() / (2 * np.pi))
        if turns_of is turns:
            # A free hand may turn far from the idle's: past what a cuff can take, the whole forearm rolls with it.
            rest_of = (roll - np.clip(roll, -TWIST, TWIST))[:, None] / 2
            placed_turns[f"lowerarm_{side}"] = placed_turns[f"lowerarm_{side}"] @ glb.turn_of(np.hstack([np.sin(rest_of) * along, np.cos(rest_of)]))
            roll = np.clip(roll, -TWIST, TWIST)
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
    if leg := part_of(spec, "leg"):
        made, short = leg_of(leg["keys"], times, world, rest, eye)
        placed |= made
        for joint, m in made.items():
            local[joint] = np.linalg.inv(placed[above[joint]]) @ m

    write_clip(out, name, times, local, {j: above[j] for j in local if above[j] in local}, rest)
    return float(slid), float(gave), short


def bake(names, out):
    """Bakes lab specs with the weapon and hold the game gives them; returns each clip's GLB."""
    found = specs()
    unknown = [n for n in names if n not in found]
    if unknown:
        raise SystemExit(f"no spec for {', '.join(unknown)}: the lab has {', '.join(found) or 'none'}")

    held = definition()

    def one(name):
        path, spec = found[name]
        done, solved = out / f"{name}.glb", None
        if weapon_layer(spec):
            item, spec = str(spec["heldItem"]), by_hand(held, at_idle(held, spec))
            asked, solved = out / f"{name}.motion.json", out / f"{name}.solved.glb"
            asked.write_text(json.dumps({k: v for k, v in spec.items() if k not in PARTS}))
            report = studio("bake", asked, "--rig", "mpfb-57-fps", "--fps-context", CONTEXT, "--reference-rig", LAB / "skeleton.glb",
                            "--prop", ART / look_of(held, item)[1], "--weapon-rig", LAB / f"rigs/{item}.weapon-rig.json", "--skeleton-only", "--no-diagnostics", "--out", solved)
            if not report.get("ok", True):
                raise SystemExit(f"{name}: {json.dumps(report)[:1500]}")
        slid, gave, short = settle(solved, free_hand(held, spec), done)
        print(f"{name}: shoulder slides up to {slid * 100:.0f} cm, forearm gives way up to {gave:.0f}° for the wrist" + (f", foot {short * 100:.0f} cm out of the leg's reach" if short > .005 else ""))
        return name, done

    with ThreadPoolExecutor(4) as pool:
        return dict(pool.map(one, names or list(found)))


def put(pack_path, made):
    """Puts clips, each a GLB of its own, into a pack or a set of arms, in place of any clips of their names."""
    pack = glb.Clips(pack_path)
    builder = glb.Builder()
    builder.blob, builder.views, builder.accessors = bytearray(pack.blob), pack.doc["bufferViews"], pack.doc["accessors"]
    pack.doc["animations"] += [{"name": name} for name in made if name not in pack.clips]
    for animation in pack.doc["animations"]:
        if animation["name"] not in made:
            continue
        source, copied = glb.Clips(made[animation["name"]]), {}
        clip = next(iter(source.clips.values()))

        def copy(index):
            if index not in copied:
                kind = source.doc["accessors"][index]["type"]
                copied[index] = builder.add(glb.values(source.doc, source.blob, index).astype(np.float32), kind, bounds=kind == "SCALAR")
            return copied[index]

        channels = [c for c in clip["channels"] if source.names[c["target"]["node"]] in pack.names]
        animation["channels"] = [{"sampler": i, "target": {"node": pack.names.index(source.names[c["target"]["node"]]), "path": c["target"]["path"]}} for i, c in enumerate(channels)]
        animation["samplers"] = [{"input": copy(clip["samplers"][c["sampler"]]["input"]), "output": copy(clip["samplers"][c["sampler"]]["output"]), "interpolation": "LINEAR"} for c in channels]
    glb.write(pack_path, pack.doc, builder.blob)


def merge(clips_path):
    """Puts the lab's clips into the arms' clip pack under the names the definition plays."""
    names = list(specs())
    glb.resized(clips_path, CONVERTED, 1 / larger(), Skeleton(WORK / "skeleton.glb").eye)
    if not names:
        return print("no lab clips: every clip is the converted one")
    setup()
    strangers = [n for n in names if n not in clips_played(definition())]
    if strangers:
        raise SystemExit(f"the held definition plays no {', '.join(strangers)}")
    with tempfile.TemporaryDirectory() as td:
        made = bake(names, Path(td))
        for path in made.values():
            glb.resized(path, path, larger(), Skeleton(WORK / "skeleton.glb").eye)
        put(clips_path, made)
    print(f"lab clips: {', '.join(names)}")
    if nowhere := [c for c in clips_played(definition()) if c not in glb.Clips(clips_path).clips]:
        raise SystemExit(f"the held definition plays {', '.join(nowhere)}, which neither the pack nor the lab has")


def attempt(names):
    """Bakes specs straight into the lab's own arms, for `preview` and the FPS Lab tab, in seconds and with no build."""
    out = LAB / "baked"
    out.mkdir(parents=True, exist_ok=True)
    put(LAB / "arms/male-leather.glb", bake(names, out))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("setup")
    show = commands.add_parser("preview")
    show.add_argument("item")
    show.add_argument("action")
    show.add_argument("--arms", default="male-leather")
    show.add_argument("--shield", help="the shield's item template (110 is the round one): shows it, and its own guard")
    show.add_argument("--times", help="seconds into the clip, comma-separated, in place of its beats")
    show.add_argument("--out", type=Path)
    follow = commands.add_parser("trace")
    follow.add_argument("item")
    follow.add_argument("clip", help="an action (fastA) or a clip's name")
    follow.add_argument("--out", type=Path)
    make = commands.add_parser("bake")
    make.add_argument("clips", nargs="*")
    make.add_argument("--out", type=Path, default=LAB / "baked")
    quick = commands.add_parser("try")
    quick.add_argument("clips", nargs="*")
    into = commands.add_parser("merge")
    into.add_argument("pack", type=Path)
    args = parser.parse_args()
    if args.command == "setup":
        setup()
    elif args.command == "preview":
        preview(args.item, args.action, args.out or LAB / f"previews/{args.item}-{args.action}.png", args.arms, args.shield, [float(t) for t in args.times.split(",")] if args.times else None)
    elif args.command == "trace":
        trace(args.item, args.clip, args.out)
    elif args.command == "try":
        attempt(args.clips)
    elif args.command == "bake":
        args.out.mkdir(parents=True, exist_ok=True)
        for name, path in bake(args.clips, args.out).items():
            print(f"{name}: {path}")
    else:
        merge(args.pack)


if __name__ == "__main__":
    main()
