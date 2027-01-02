#!/usr/bin/env python3
"""
The first-person animation lab: the game's arms, weapons and holds in Asset Studio, from the held definition alone.

  lab.py setup                               the FPS context and a weapon rig for every held item, in local/build/fp-arms/lab
  lab.py preview ITEM ACTION [--shield N]    the game's view of an attack at its beats (idle, cocked, strike, held, back), or of a
                                             guard's raise, hold, lower or parry
  lab.py ready OUT.glb                       every family's ready pose (authoring/motion/fps/ready.json) on the arms' skeleton, which build.sh starts from
  lab.py try [CLIP...]                       bakes them into the lab's arms, to preview and scrub at once
  lab.py save CLIP --spec JSON               what Save in the FPS Lab tab does: writes the clip's spec and bakes it there
  lab.py bake [CLIP...]                      the lab's own clips onto the arms' skeleton
  lab.py merge CLIPS.glb                     puts them on the ready poses in CLIPS.glb, which then has every clip the game plays (build.sh runs it)

ITEM is an item template (113 is the dagger, 120 the longsword), or for `preview` a family that holds nothing (unarmed), and
ACTION one of its family's strikes (fastA, powerOut, kick, cast). Every clip is a motion spec in authoring/motion/fps, whose `name` the definition plays
and whose `heldItem` is the item it was made with. One in local/authoring/fp-lab, which Git ignores, is tried in its place.

Beside its weapon layer a spec may move what the studio's solve leaves alone. Each is {"keys": [...]}, or {"from": CLIP} for
another spec's keys, with the `curl` of its own if it gives one. Places are metres [right, up, forward] from the eye:
  offHand, mainHand   a hand holding nothing: `at` its wrist, the way its `fingers` and `palm` face, its `forearm`, and `curl`, from
                      0, open, to 1, a fist (or one each for thumb, index, middle, ring and little finger)
  shield, bow         the off hand by what it carries: `at` the shield's middle or the bow's grip, the way its `face` and `top` face, `forearm`
  leg                 the kicking leg: `hip`, `foot` (its ankle) and `ankle`, how far the toes are drawn up in degrees
A spec with no weapon names its `family` in place of `heldItem`, and {"mirrorOf": CLIP} is another's free hands the other way round. In any keys, {"t": 0, "idle": true} is wherever the family's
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
import re
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from pathlib import Path
from typing import NamedTuple

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
from arms import BEASTLY, OLD_EYE, OLD_RIG, RIG, ROOT, SPEC, STUDIO, Skeleton, turned  # noqa: E402

ART = ROOT / "content/worldrpg/packs/daggerfall.art-replacements"
DEFINITION = ART / "first-person/daggerfall.held.json"
WORK = ROOT / "local/build/fp-arms"
LAB = WORK / "lab"
# The old body at the game's size (build.sh).
OLD = WORK / "old-body"
ARMS = WORK / "staging/first-person"
SPECS = (ROOT / "authoring/motion/fps", ROOT / "local/authoring/fp-lab")
CONTEXT = ROOT / "authoring/motion/fps-context.json"
# Which of the lab's grip recipes each family's handles are.
RECIPES = {"dagger": "dagger", "sns": "sword", "longsword": "sword", "halberd": "staff"}
TWO_HANDED = ("longsword", "halberd")
# What a spec keys beside its weapon, which the studio leaves to the lab, and the hand each moves.
HANDS = {"mainHand": "r", "offHand": "l", "shield": "l", "bow": "l"}
PARTS = (*HANDS, "leg")
# Where arms, legs and fingers are before any spec moves them (`lab.py ready`).
READY = ROOT / "authoring/motion/fps/ready.json"
FINGERS = ("thumb", "index", "middle", "ring", "pinky")
SOLVED_ON = "solvedOn"
SETS = ("male-leather", "male-cloth", "male-chainmail", "female-leather", "female-cloth")
# The set the lab shows a beast's own clips on.
BEAST = BEASTLY[0]
# The rig's root is the eye, and so is the origin of every clip on it.
EYE = np.zeros(3)


class Body(NamedTuple):
    """A skeleton the studio solves a spec on: its profile, where the lab keeps its life-size skeleton, clips and weapon rigs, its eye, and its FPS context."""
    rig: str
    home: Path
    eye: np.ndarray
    context: Path

    @property
    def ready(self):
        """Every family's ready pose on it at life size: what a clip starts from, and keeps of it whatever its spec doesn't key."""
        return self.home / "ready.glb"

    def weapon(self, item):
        return self.home / f"rigs/{item}.weapon-rig.json"


ARMS_RIG = Body(RIG, LAB, EYE, CONTEXT)
# Our first clips were solved on the studio's old body, which reaches differently between their keys. Their specs say
# `"solvedOn": "mpfb-57-fps"`, and the clips are then carried over as they were. Take the line out to solve one on the arms themselves.
OLD_BODY = Body(OLD_RIG, LAB / OLD_RIG, OLD_EYE, LAB / OLD_RIG / "fps-context.json")
# How far a forearm may twist from elbow to wrist before all of it turns, in radians.
TWIST = np.radians(60)
# The forearm's twist joints, and how much of the hand's roll each takes.
FORE_TWISTS = {RIG: (("lowerarm_twist_01", .8), ("lowerarm_twist_02", .2)), OLD_RIG: (("lowerarm_twist_01", .45), ("lowerarm_twist_02", .85))}
# The upper arm's, and how much of its own roll each turns back.
UPPER_TWISTS = (("upperarm_twist_01", -.8), ("upperarm_twist_02", -.2))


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


def look_of(held, item, family=None):
    """An item's family, model, and where and how the hand holds it; or as it is held in another family's clips, as with a shield up."""
    entry = held["items"][item]
    name = family or entry["family"]
    family = held["families"][name]
    return name, entry.get("model") or held["families"][entry["family"]]["look"]["model"], entry.get("grip") or family["look"]["grip"], entry.get("hold") or family["look"]["hold"]


def canonical_rest(skeleton):
    """The Engine's hand frame at rest: +Y from the wrist to the middle knuckle, +X toward the little finger."""
    wrist, index, middle, pinky = (skeleton.at[f"{n}_r"] for n in ("hand", "index_01", "middle_01", "pinky_01"))
    y = (middle - wrist) / np.linalg.norm(middle - wrist)
    x = pinky - index
    x = x - y * x.dot(y)
    x /= np.linalg.norm(x)
    return np.stack([x, y, np.cross(x, y)], axis=1)


def socket(held, skeleton, item, family=None):
    """Where the game puts an item on the hand joint: a turn and a place (metres)."""
    _, _, grip, hold = look_of(held, item, family)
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


def rig_of(held, skeleton, clips, item, family=None):
    family, model, _, _ = look_of(held, item, family)
    turn, at = socket(held, skeleton, item, family)
    # A weapon rig gives its socket in the hand joint's own axes.
    own, old = skeleton.turn["hand_r"].T, "weapon_r" not in skeleton.at
    tip, butt = reach_of(model)
    off = {}
    if family in TWO_HANDED:
        z = round(off_grip(held, clips, family, turn, at), 4)
        off = {"offHand": {"point": [0, 0, z], "axis": [0, 0, -1], "facing": [0, 1, 0], "radiusM": .015, "lengthM": .1}}
    return {
        "schema": "asset-studio.weapon-rig/1", "id": f"item-{item}", "weapon": str(ART / model), "recipe": RECIPES[family], "side": "R", "handBone": "hand_r", **({} if old else {"handAxes": "ue5"}),
        "socket": {"position": (own @ at / larger()).round(5).tolist(), "quaternion": glb.quaternion_of(own @ turn).round(6).tolist(), "scale": round(1 / larger(), 6)},
        "aim": {"origin": [0, 0, 0], "axis": [0, 0, -1], "up": [0, 1, 0], "muzzle": [0, 0, -tip]},
        "parts": {"primaryGrip": {"point": [0, 0, 0], "axis": [0, 0, -1], "facing": [0, 1, 0], "radiusM": .015, "lengthM": .12}, **off,
                  # Where the hand is along it, for a layer that says `"posAt": "hand"`.
                  **({} if old else {"custom": {"hand": {"point": [0, 0, round(look_of(held, item)[2][2], 5)]}}}),
                  "tip": {"point": [0, 0, -tip], "dir": [0, 0, -1]}, "pommel": {"point": [0, 0, butt], "dir": [0, 0, 1]},
                  "cuttingEdge": {"start": [0, 0, -.12], "end": [0, 0, -tip], "point": [0, 0, -(tip + .12) / 2], "dir": [0, 1, 0], "planeNormal": [1, 0, 0], "kind": "edge"}},
    }


def seated(rig, clips):
    """How a weapon rig turns its item in the right hand, and where the item's origin sits there, both from the hand's turn at rest."""
    rest = clips.rest[clips.names.index("hand_r")]
    return rest @ glb.turn_of(np.array(rig["socket"]["quaternion"], dtype=float)), rest @ np.array(rig["socket"]["position"])


def ready(out):
    """
    Every family's ready pose, as a clip by its idle's name, at the game's size: shoulders, legs and fingers, and how a two-hander's other
    hand sits on the handle. A spec moves what it keys from there, and its hands then close on each weapon's own handle (grips.py).
    """
    held, skeleton, own = definition(), Skeleton(WORK / "skeleton.glb"), json.loads(READY.read_text())
    with tempfile.TemporaryDirectory() as td:
        bare, made = Path(td) / "skeleton.glb", {}
        glb.resized(WORK / "skeleton.glb", bare, 1 / larger(), EYE)
        arms = glb.Clips(bare)
        times, still = np.array([0., 1.]), arms.world(None, [0, 0])
        rest, above = {n: m[0][:3, 3] for n, m in still.items()}, arms.parent_of
        names = [n for n in arms.names if n in above and arms.names.index(n) in arms.rest]
        axes = {n: arms.rest[arms.names.index(n)] for n in names}
        frames = {s: hand_frame(*(rest[f"{n}_{s}"][None] for n in ("hand", "index_01", "middle_01", "pinky_01")), s)[0] for s in "rl"}
        sides = {s: [1 if s == "r" else -1, 1, 1] for s in "rl"}
        for family, entry in held["families"].items():
            world, local = dict(still), {n: np.linalg.inv(still[above[n]]) @ still[n] if above[n] in names else still[n].copy() for n in names}
            placed, lines, curls = {}, {}, {}
            for side in "rl":
                key = {k: np.multiply(v, sides[side]) if k != "curl" else v for k, v in own["hand"].items()}
                placed[side] = facing(seen(key["fingers"]), -seen(key["palm"])) @ frames[side].T, seen(key["at"])
                lines[side], curls[side] = unit(seen(key["forearm"])[None])[0], own["hand"]["curl"]
            if family in RECIPES:
                curls["r"] = own["hold"]["curl"]
            if family in TWO_HANDED:
                item = next(i for i in held_items(held) if held["items"][i]["family"] == family)
                turn, at = socket(held, skeleton, item)
                turn, at = placed["r"][0] @ turn, placed["r"][1] + placed["r"][0] @ at / larger()
                # An item runs along its -Z with its edge toward +Y, and the palm is on its handle's own line.
                hold = turn @ facing(own["hold"]["fingers"], -np.array(own["hold"]["palm"]))
                palm = np.array(held["rig"]["palm"]) * (-1, 1, 1) / larger()
                placed["l"] = hold @ frames["l"].T, at + turn[:, 2] * own["offHold"][family] - hold @ palm
                lines["l"], curls["l"] = -hold[:, 1], own["hold"]["curl"]
            for side in "rl":
                rows = lambda v: np.tile(v, (2, *(1,) * np.ndim(v)))
                home = np.multiply(own["shoulder"], sides[side])
                posed, _, _ = posed_arm(side, rows(placed[side][0]), rows(placed[side][1]), rows(lines[side]), lambda j: still[j][:, :3, 3],
                                        {n: m[:, :3, :3] for n, m in still.items()}, rows(seen(home)), rest, wrist_range(held), FORE_TWISTS[RIG], True)
                world |= posed
                for n, bent in curled(rest, side, spread_of(family)).items():
                    local[n][:, :3, :3] = bent(curls[side])
                hand = f"hand_{side}"
                local[f"weapon_{side}"] = world[hand] @ np.linalg.inv(still[hand]) @ still[f"weapon_{side}"]
            leg = [{"t": t, **own["leg"]} for t in times]
            for side in "rl":
                world |= leg_of([k | {f: np.multiply(k[f], sides[side]) for f in ("hip", "foot")} for k in leg], times, still, rest, EYE, side)[0]
            for n in (f"{j}_{s}" for s in "rl" for j in ("upperarm", "lowerarm", *(t for t, _ in FORE_TWISTS[RIG]), "hand", "thigh", "calf", "foot")):
                local[n] = np.linalg.inv(world[above[n]]) @ world[n]
            name = entry["idle"]["clip"]
            made[name] = Path(td) / f"{family}.glb"
            write_clip(made[name], name, times, local, {j: above[j] for j in local if above[j] in local}, rest, axes)
        put(bare, made)
        glb.resized(bare, out, larger(), EYE)
    print(f"{out}: {', '.join(made)}")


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
                        # The hold is the game's own, so nothing is fitted again.
                        "recipe": RECIPES[family], "autoGrip": False, "defaultAnimation": held["families"][family]["strikes"]["fastA"]["clip"], "default": item == "120"})
    # The eye is the arms' own root. The studio's whole body, which the tab also offers, has its eye in its head.
    return {"defaultTab": "fps", "viewportMode": "split", "fpsContext": near(CONTEXT), "camera": {**camera, "eyeAnchorM": None, "crosshair": True, "safeZone": True},
            "characters": [{"id": name, "label": name.replace("-", " "), "glb": near(LAB / f"arms/{name}.glb"), "camera": camera, "default": name == "male-leather"} for name in SETS],
            "weapons": weapons,
            "animations": {"includeEmbedded": True, "embeddedPrefix": "FPP_", "default": held["families"]["sns"]["strikes"]["fastA"]["clip"],
                           "items": [editable(held, name, spec) for name, (_, spec) in specs().items() if weapon_layer(spec)]}}


def editable(held, name, spec):
    """A clip whose weapon keys the tab can edit, on the arms that play it: what its spec is made with, and who swings it."""
    item, family = str(spec["heldItem"]), family_of(held, spec)
    return {"id": name, "kind": "embedded", "clipName": name, "weaponId": item, "sharedWith": [i for i in held_items(held) if held["items"][i]["family"] == family],
            "edit": {"weaponRig": str(ARMS_RIG.weapon(item).relative_to(ROOT)), "wrist": held["rig"].get("wrist"), "idle": held["families"][family]["idle"]["clip"]}}


def setup():
    held, skeleton, clips = definition(), Skeleton(WORK / "skeleton.glb"), glb.Clips(WORK / "arms-clips.glb")
    (LAB / "rigs").mkdir(parents=True, exist_ok=True)
    (LAB / "arms").mkdir(exist_ok=True)
    glb.resized(WORK / "skeleton.glb", LAB / "skeleton.glb", 1 / larger(), EYE)
    # Before a first build there are no arms to show, and the skeleton with its clips stands in.
    sets = [(built if (built := ARMS / f"arms-{name}.glb").exists() else WORK / "arms-clips.glb", LAB / f"arms/{name}.glb") for name in (*SETS, BEAST)]
    with ProcessPoolExecutor(len(sets)) as pool:
        list(pool.map(glb.resized, *zip(*sets), [1 / larger()] * len(sets), [EYE] * len(sets)))
    for item in held_items(held):
        ARMS_RIG.weapon(item).write_text(json.dumps(rig_of(held, skeleton, clips, item), indent=1))
    if (OLD / "clips.glb").exists():
        (OLD_BODY.home / "rigs").mkdir(parents=True, exist_ok=True)
        for name, made in (("skeleton.glb", OLD_BODY.home / "skeleton.glb"), ("clips.glb", OLD_BODY.ready)):
            glb.resized(OLD / name, made, 1 / larger(), OLD_EYE)
        context = json.loads(CONTEXT.read_text()) | {"rig": OLD_RIG, "characterGlb": "skeleton.glb"}
        context["camera"]["eyeAnchorM"] = OLD_EYE.tolist()
        OLD_BODY.context.write_text(json.dumps(context, indent=1))
        body, clips = Skeleton(OLD / "skeleton.glb"), glb.Clips(OLD / "clips.glb")
        for item in held_items(held):
            OLD_BODY.weapon(item).write_text(json.dumps(rig_of(held, body, clips, item), indent=1))
    (LAB / "lab.json").write_text(json.dumps(listing(held), indent=1))
    print(f"{LAB}: {len(held_items(held))} weapon rigs")


def studio(*args, told=False):
    """What a `studio motion` command says. One that fails stops here, unless it `told` what it found."""
    run = subprocess.run([str(STUDIO), "motion", *map(str, args), "--json"], capture_output=True, text=True)
    if run.returncode and not (told and run.stdout.startswith("{")):
        raise SystemExit(f"studio motion {args[0]} failed: {(run.stderr or run.stdout)[-1500:]}")
    return json.loads(run.stdout)


def beats(strike, length):
    """The moments that tell an attack: idle, cocked, the strike, its follow-through, and the way back."""
    marks = strike.get("marks") or {"start": 0, "strike": .2, "recover": .4, "end": 1}
    share = [marks["start"], marks["strike"] * .6 + marks["start"] * .4, marks["strike"], (marks["strike"] + marks["recover"]) / 2, marks["recover"], (marks["recover"] + marks["end"]) / 2]
    return [round(s * length, 3) for s in share]


def preview(item, action, out, arms=None, shield=None, times=None):
    """ITEM is an item template, or the name of a family that holds nothing. A guard's own moments are spread through it."""
    held = definition()
    armed = item in held["items"]
    family = held["items"][item]["family"] if armed else item
    guard = held["shield"]["guard"] if shield else held["families"][family].get("guard") or {}
    strike = guard.get(action) or strike_of(held, family, action)
    model_path = LAB / f"arms/{arms or (BEAST if family == BEAST else 'male-leather')}.glb"
    length = glb.Clips(model_path).length(strike["clip"])
    times = times or (beats(strike, length) if "marks" in strike else [round(length * s, 3) for s in (0, .2, .4, .6, .8, 1)])
    out.parent.mkdir(parents=True, exist_ok=True)
    weapon = ("--prop", ART / look_of(held, item)[1], "--weapon-rig", LAB / f"rigs/{item}.weapon-rig.json") if armed else ()
    with tempfile.TemporaryDirectory() as td:
        if shield:
            worn = held["shield"]["items"][shield]
            seat = worn.get("seat") or held["shield"]["seat"]
            glb.carrying(model_path, model_path := Path(td) / "arms.glb", ART / worn["model"], "hand_l", np.array(seat["at"]) / larger(), turned(seat["turn"]), seat["scale"] / larger())
        # The studio draws the context's own arms.
        context = Path(td) / "context.json"
        context.write_text(json.dumps(json.loads(CONTEXT.read_text()) | {"characterGlb": str(Path(model_path).resolve())}))
        studio("preview", "--glb", model_path, "--clip", strike["clip"], "--fps-context", context, *weapon,
               "--views", "fps", "--clean", "--times", ",".join(map(str, times)), "--size", 640, "--out", out)
    print(f"{out}: {strike['clip']} at {times}")


def strike_of(held, family, name):
    """The strike a family plays by an action's name, or by its clip's."""
    strikes = held["families"][family]["strikes"]
    return strikes.get(name) or next((s for s in strikes.values() if s.get("clip") == name), {"clip": name})


def swing(clips, clip, item, times, on=ARMS_RIG):
    """Where the game's eye sees a clip carry an item: its grip, and the ways its point and its edge face, as [right, up, forward]."""
    rig = json.loads(on.weapon(item).read_text())
    hand, (turned_in, at) = clips.world(clip, times)["hand_r"], seated(rig, clips)
    size = np.linalg.norm(hand[:, :3, 0], axis=1)[:, None, None]
    turn = hand[:, :3, :3] / size
    grip = hand[:, :3, 3] + turn @ at - on.eye
    turn = turn @ turned_in
    sides = np.array([-1, 1, 1])
    return grip * sides, turn @ np.array([0, 0, -1.]) * sides, turn @ np.array([0, 1., 0]) * sides


def specs():
    """The lab's clips: each spec by the clip it replaces. A draft in the ignored folder wins over a tracked one."""
    found = {}
    for folder in SPECS:
        for path in sorted(folder.glob("*.motion.json")):
            spec = json.loads(path.read_text())
            if "heldItem" not in spec and "family" not in spec:
                raise SystemExit(f"{path}: no heldItem, the item template it is made with, and no family")
            found[spec["name"]] = (path, spec)
    for name, (path, spec) in found.items():
        if other := spec.get("mirrorOf"):
            found[name] = path, {k: v for k, v in found[other][1].items() if k not in HANDS} | spec | mirrored(found[other][1])
    return found


def mirrored(spec):
    """What the two free hands of a spec do, the other way round."""
    flip = lambda key: {k: [-v[0], *v[1:]] if k in ("at", "fingers", "palm", "forearm") else v for k, v in key.items()}
    return {to: spec[field] | {"keys": [flip(k) for k in spec[field]["keys"]]} for field, to in (("mainHand", "offHand"), ("offHand", "mainHand")) if field in spec}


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


def hand_keys(held, field, part, side, rest, eye, joint):
    """A free hand's turn and wrist at a key of its own, or of the shield or bow it carries."""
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
        return seated_in(np.stack([x, y, z], axis=1), seat, key)

    def drawing(key):
        # A bow's upper limb runs along its -Z, and its belly, the way the arrow goes, is its +Y.
        return seated_in(facing(seen(key["face"]), -seen(key["top"])), next(f["bow"]["seat"] for f in held["families"].values() if "bow" in f), key)

    def seated_in(axes, seat, key):
        """A seat is in the hand joint's own axes."""
        turn = axes @ turned(seat["turn"]).T @ joint.T
        return turn, eye + seen(key["at"]) - turn @ joint @ np.array(seat["at"]) / larger()

    return carrying if "item" in part else drawing if field == "bow" else hand


def curled(rest, side, spread=0):
    """
    Each finger joint's turn at a `curl`, from the resting hand's, open, to the fist ready.json bends (degrees: each finger's knuckle,
    middle and tip, and the thumb's the same after it swings `across` the palm). The fingers start `spread` apart by as many degrees.
    """
    fist, found = json.loads(READY.read_text())["fist"], {}
    chain = lambda finger: [rest[f"{finger}_0{n}_{side}"] for n in (1, 2, 3)]
    way = lambda a, b: unit((b - a)[None])[0]
    bends = {f: way(chain(f)[1], chain(f)[2]) - way(chain(f)[0], chain(f)[1]) for f in FINGERS}
    together = sum(unit(bends[f][None])[0] for f in FINGERS[1:])
    along = way(rest[f"hand_{side}"], rest[f"middle_01_{side}"])
    for i, finger in enumerate(FINGERS):
        joints, thumb = chain(finger), finger == "thumb"
        for n, angle in enumerate(fist["thumb"]["bend"] if thumb else fist["fingers"]):
            ahead = way(joints[min(n, 1)], joints[min(n, 1) + 1])
            hinge = unit(np.cross(ahead, bends[finger] if thumb else together)[None])
            first = []
            if n == 0 and thumb:
                first.append((along * (1 if side == "r" else -1), fist["thumb"]["across"]))
            apart = unit(np.cross(ahead, joints[0] - rest[f"middle_01_{side}"])[None]) if n == 0 and spread and finger != "middle" else None

            def turn(curl, i=i, hinge=hinge, angle=angle, first=tuple(first), apart=apart):
                curl = curl[i] if isinstance(curl, list) else curl
                made = about(hinge, [np.radians(angle * curl)])[0]
                for axis, most in first:
                    made = about(axis, [np.radians(most * curl)])[0] @ made
                return made if apart is None else made @ about(apart, [np.radians(spread)])[0]
            found[f"{finger}_0{n + 1}_{side}"] = turn
    return found


def spread_of(family):
    return json.loads(READY.read_text())["spread"].get(family, 0)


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


def write_clip(out, name, times, local, above, rest, axes):
    """One clip as a GLB of its own: each joint's matrices in its parent, turned from rest, on the arms' skeleton and its joints' own `axes`."""
    doc, builder = {"asset": {"version": "2.0", "generator": "lab.py"}, "scene": 0}, glb.Builder()
    order = list(local)
    base = {n: axes[above[n]].T if above.get(n) in local else np.eye(3) for n in order}
    doc["nodes"] = [{"name": n, "translation": (base[n] @ (rest[n] - (rest[above[n]] if above.get(n) in local else 0))).tolist(),
                     "rotation": glb.quaternion_of(base[n] @ axes[n]).tolist()} for n in order]
    for n in order:
        if above.get(n) in local:
            doc["nodes"][order.index(above[n])].setdefault("children", []).append(order.index(n))
    doc["scenes"] = [{"nodes": [i for i, n in enumerate(order) if above.get(n) not in local]}]
    inverse = np.tile(np.eye(4, dtype=np.float32), (len(order), 1, 1))
    inverse[:, :3, :3] = [axes[n].T for n in order]
    inverse[:, :3, 3] = [-axes[n].T @ rest[n] for n in order]
    doc["skins"] = [{"joints": list(range(len(order))), "inverseBindMatrices": builder.add(inverse.transpose(0, 2, 1).reshape(-1, 16), "MAT4")}]
    when, once = (builder.add(t.astype(np.float32), "SCALAR", bounds=True) for t in (times, times[:1]))
    channels, samplers = [], []
    for i, n in enumerate(order):
        rows = np.array([glb.quaternion_of(m) for m in base[n] @ local[n][:, :3, :3] @ axes[n]])
        for k in range(1, len(rows)):
            rows[k] *= 1 if rows[k] @ rows[k - 1] >= 0 else -1
        for path, values, kind in (("rotation", rows, "VEC4"), ("translation", local[n][:, :3, 3] @ base[n].T, "VEC3")):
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
        own = {k: v for k, v in part.items() if k != "from"}
        part = other[field] | own
        if "curl" in own:
            # The same move with other fingers, as a beast makes it.
            part["keys"] = [k | {"curl": own["curl"]} if "curl" in k else k for k in part["keys"]]
    return part


def weapon_layer(spec):
    return next((x for x in spec.get("layers", []) if x.get("weaponIk") == "R" and x.get("mode", "set") == "set"), None)


def family_of(held, spec):
    return held["items"][str(spec["heldItem"])]["family"] if "heldItem" in spec else spec["family"]


def at_idle(held, spec):
    """The spec with its weapon's `idle` keys filled in from its family's idle's first key."""
    layer = weapon_layer(spec)
    if not layer or not any(k.get("idle") for k in layer["keys"]):
        return spec
    idle = held["families"][family_of(held, spec)]["idle"]["clip"]
    own = weapon_layer(specs()[idle][1])
    start = own["keys"][0]
    if own.get("posAt") != layer.get("posAt"):
        raise SystemExit(f"{spec['name']}: its `posAt` must be what {idle} has, for it has `idle` keys")
    fill = lambda k: {**start, **{a: v for a, v in k.items() if a != "idle"}} if k.get("idle") else k
    return spec | {"layers": [layer | {"keys": [fill(k) for k in layer["keys"]]}, *(x for x in spec["layers"] if x is not layer)]}


def free_hands(held, spec):
    """
    The spec with its free hands, and a bow, where our own idle rests them, if that idle's spec says: at their `idle` keys, and all
    through when the spec has nothing to say of that hand.
    """
    idle = held["families"][family_of(held, spec)]["idle"]["clip"]
    own = specs().get(idle)
    if not own or spec["name"] == idle:
        return spec
    for field, side in HANDS.items():
        rests, part = part_of(own[1], field), part_of(spec, field)
        if not rests or not part and any(part_of(spec, f) for f, s in HANDS.items() if s == side):
            continue
        still = {k: v for k, v in rests["keys"][0].items() if k != "t"}
        part = part or {"keys": [{"t": 0, "idle": True}, {"t": spec["duration"], "idle": True}]}
        spec = spec | {field: part | {"keys": [{**still, **{a: v for a, v in k.items() if a != "idle"}} if k.get("idle") else k for k in part["keys"]]}}
    return spec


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


def posed_arm(side, turn, wrist, asked, solved_at, turns_of, home, rest, limits, fore_twists, free=False):
    """
    The matrices of an arm whose hand is turned and placed just so, from where `solved_at` has its joints and `turns_of` turns
    them: the forearm runs the way asked, elbow from wrist, or gives way to what the wrist can do, and the shoulder slides from
    `home`, out of view. A `free` hand may turn far about its forearm. With them, the degrees it gave way and the metres it slid.
    """
    fore, upper, hand = f"lowerarm_{side}", f"upperarm_{side}", f"hand_{side}"
    line = unit(solved_at(fore) - solved_at(hand))
    frame = turn @ hand_frame(*(rest[f"{n}_{side}"][None] for n in ("hand", "index_01", "middle_01", "pinky_01")), side)
    # The weapon keeps its line, and the forearm gives way to what the wrist can do.
    kept = -in_reach(-asked, frame, side, limits)
    gave = np.degrees(np.arccos(np.clip(dots(asked, kept), -1, 1))).max()
    swing_by = swung(line, kept)
    turns = {fore: swing_by @ turns_of[fore]}
    # The upper arm runs from the elbow back toward its home, so its cut end stays behind the eye.
    reach = solved_at(fore) - solved_at(upper)
    length_up = np.linalg.norm(reach, axis=1, keepdims=True)
    elbow = wrist + (swing_by @ (solved_at(fore) - solved_at(hand))[..., None])[..., 0]
    way = (elbow - home) / np.linalg.norm(elbow - home, axis=1, keepdims=True)
    turns[upper] = swung(reach / length_up, way) @ turns_of[upper]
    shoulder = elbow - way * length_up
    along = rest[hand] - rest[fore]
    along /= np.linalg.norm(along)
    # The forearm shares the hand's roll about it, or the cuff would wring.
    q = np.array([glb.quaternion_of(m) for m in np.swapaxes(turns[fore], 1, 2) @ turn])
    roll = np.unwrap(2 * np.arctan2(q[:, :3] @ along, q[:, 3]))
    roll -= 2 * np.pi * np.round(roll.mean() / (2 * np.pi))
    if free:
        # A free hand may turn far from the idle's: past what a cuff can take, the whole forearm rolls with it.
        rest_of = (roll - np.clip(roll, -TWIST, TWIST))[:, None] / 2
        turns[fore] = turns[fore] @ glb.turn_of(np.hstack([np.sin(rest_of) * along, np.cos(rest_of)]))
        roll = np.clip(roll, -TWIST, TWIST)
    made = {}
    for joint, share in ((upper, 0), (fore, 0), *((f"{n}_{side}", share) for n, share in fore_twists), (hand, None)):
        m = np.tile(np.eye(4), (len(turn), 1, 1))
        m[:, :3, 3] = shoulder if joint == upper else wrist + (swing_by @ (solved_at(joint) - solved_at(hand))[..., None])[..., 0]
        m[:, :3, :3] = turns.get(joint, turn)
        if share:
            half = (roll * share / 2)[:, None]
            m[:, :3, :3] = turns[fore] @ glb.turn_of(np.hstack([np.sin(half) * along, np.cos(half)]))
        made[joint] = m
    return made, float(gave), float(np.linalg.norm(shoulder - home, axis=1).max())


def settle(baked, spec, out, on):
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
    arms, idle = glb.Clips(on.ready), held["families"][family_of(held, spec)]["idle"]["clip"]
    length = float(spec["duration"])
    times = np.linspace(0, length, round(length * 60) + 1)
    names, above = arms.names, {arms.names[c]: arms.names[p] for c, p in arms.parent.items()}
    rest = {n: m[0][:3, 3] for n, m in arms.world(None, [0]).items()}
    world = {n: np.repeat(m, len(times), axis=0) for n, m in arms.world(idle, [0]).items()}
    eye, axes = on.eye, {n: arms.rest[i] for i, n in enumerate(names) if i in arms.rest}
    # A shield's seat is in the game's own hand joint.
    hand_axes = Skeleton(WORK / "skeleton.glb").turn
    skeleton = [n for n in names if n in above]
    local = {n: np.linalg.inv(world[above[n]]) @ world[n] if above[n] in skeleton else world[n] for n in skeleton}
    # Where each joint of an arm is and how it is turned before the spec moves it: the studio's solve, or the idle.
    joint_at, turns = lambda j: world[j][:, :3, 3], {n: world[n][:, :3, :3] for n in skeleton}
    solved_turns, solved_at = turns, joint_at
    wrists = {}
    if layer:
        item = str(spec["heldItem"])
        source = glb.Clips(baked)
        solved = source.world(next(iter(source.clips)), times)
        solved_turns = {n: m[:, :3, :3] for n, m in solved.items()}
        solved_at = lambda joint: solved[joint][:, :3, 3]
        if on is OLD_BODY:
            # It solves with bones of its own, so its turns go on the arms' bones from where it has the hips.
            hips = solved["pelvis"][:, :3, 3] - source.world(None, [0])["pelvis"][0, :3, 3]

            def solved_at(joint):
                if joint not in above or above[joint] not in solved_turns:
                    return rest[joint] + hips
                return solved_at(above[joint]) + solved_turns[above[joint]] @ (rest[joint] - rest[above[joint]])
        seat_turn, seat = seated(json.loads(on.weapon(item).read_text()), arms)
        at, grips, aims = targets(layer["keys"])
        near = [int(np.abs(times - t).argmin()) for t in at]
        # What the solve misses at each key is made up there, and shared out between keys.
        hand = turning(times, at, (aims @ seat_turn.T) @ np.swapaxes(solved_turns["hand_r"][near], 1, 2)) @ solved_turns["hand_r"]
        reached = solved_at("hand_r") + hand @ seat
        slide = np.stack([np.interp(times, at, (eye + grips - reached[near])[:, i]) for i in range(3)], axis=1)
        wrists["r"] = (hand, solved_at("hand_r") + slide, solved_at, solved_turns)
        if layer.get("lockOffHand"):
            off = np.linalg.inv(world["hand_r"][0]) @ world["hand_l"][0]
            wrists["l"] = (hand @ off[:3, :3], wrists["r"][1] + hand @ off[:3, 3], solved_at, solved_turns)
    lines = {}
    for side, (_, _, placed_at, _) in wrists.items():
        lines[side] = lines_of(layer["keys"], side, times, unit(placed_at(f"lowerarm_{side}") - placed_at(f"hand_{side}")))
    for field, side in HANDS.items():
        part = part_of(spec, field)
        if not part:
            continue
        if side == "r" and layer:
            raise SystemExit(f"{name}: mainHand is for a hand with no weapon in it")
        # Its idle is on the handle for a two-hander, wherever the weapon goes, and else where the idle clip has it.
        turn, wrist, *_ = wrists.get(side) or (turns[f"hand_{side}"], joint_at(f"hand_{side}"))
        line = lines.get(side, unit(joint_at(f"lowerarm_{side}") - joint_at(f"hand_{side}")))
        keys, placing, rows = part["keys"], hand_keys(held, field, part, side, rest, eye, hand_axes[f"hand_{side}"]), lambda v: np.tile(v, (len(times), *(1,) * np.ndim(v)))
        lines[side] = unit(blended(keys, times, lambda k: line if k.get("idle") else rows(unit(seen(k["forearm"])[None])[0])))
        wrists[side] = (blended(keys, times, lambda k: turn if k.get("idle") else rows(placing(k)[0])),
                        blended(keys, times, lambda k: wrist if k.get("idle") else rows(placing(k)[1])), joint_at, turns)
        for joint, bent in curled(rest, side, spread_of(family)).items():
            # A key that says nothing of the fingers leaves them as the idle holds them.
            still = local[joint][:, :3, :3].copy()
            local[joint] = local[joint].copy()
            local[joint][:, :3, :3] = blended(keys, times, lambda k: rows(bent(k["curl"])) if "curl" in k else still)

    placed, slid, gave, short, limits = dict(world), 0, 0, 0, wrist_range(held)
    for side, (turn, wrist, solved_at, turns_of) in wrists.items():
        made, by, far = posed_arm(side, turn, wrist, lines[side], solved_at, turns_of, world[f"upperarm_{side}"][:, :3, 3], rest, limits, FORE_TWISTS[on.rig], turns_of is turns)
        gave, slid = max(gave, by), max(slid, far)
        for joint, m in made.items():
            placed[joint] = m
            local[joint] = np.linalg.inv(placed[above[joint]]) @ m
        # The sleeve's top hangs on joints that turn back against the upper arm's own roll, and the weapon's joint stays in the hand.
        for n, share in UPPER_TWISTS if f"weapon_{side}" in above else ():
            local[f"{n}_{side}"] = turned_by(local[f"upperarm_{side}"][:, :3, :3], unit((rest[f"lowerarm_{side}"] - rest[f"upperarm_{side}"])[None])[0], share, local[f"{n}_{side}"])
        if f"weapon_{side}" in above:
            local[f"weapon_{side}"] = placed[f"hand_{side}"] @ np.linalg.inv(world[f"hand_{side}"][0]) @ world[f"weapon_{side}"][0]
    if leg := part_of(spec, "leg"):
        made, short = leg_of(leg["keys"], times, world, rest, eye)
        placed |= made
        for joint, m in made.items():
            local[joint] = np.linalg.inv(placed[above[joint]]) @ m

    write_clip(out, name, times, local, {j: above[j] for j in local if above[j] in local}, rest, axes)
    return float(slid), float(gave), short


def turned_by(turns, axis, share, at):
    """A twist joint's matrices: `at`'s places, turned about the bone's `axis` by its share of how far the bone has rolled about it."""
    q = np.array([glb.quaternion_of(m) for m in turns])
    roll = np.unwrap(2 * np.arctan2(q[:, :3] @ axis, q[:, 3]))
    half = (roll - 2 * np.pi * np.round(roll[0] / (2 * np.pi)))[:, None] * share / 2
    out = at.copy()
    out[:, :3, :3] = glb.turn_of(np.hstack([np.sin(half) * axis, np.cos(half)]))
    return out


def bake(names, out):
    """Bakes lab specs with the weapon and hold the game gives them; returns each clip's GLB."""
    found = specs()
    unknown = [n for n in names if n not in found]
    if unknown:
        raise SystemExit(f"no spec for {', '.join(unknown)}: the lab has {', '.join(found) or 'none'}")

    held = definition()

    def one(name):
        path, spec = found[name]
        on = OLD_BODY if spec.get(SOLVED_ON) == OLD_RIG else ARMS_RIG
        done, solved = out / f"{name}.glb", None
        if weapon_layer(spec):
            item, spec = str(spec["heldItem"]), by_hand(held, at_idle(held, spec))
            asked, solved = out / f"{name}.motion.json", out / f"{name}.solved.glb"
            asked.write_text(json.dumps({k: v for k, v in spec.items() if k not in (*PARTS, SOLVED_ON)}))
            report = studio("bake", asked, "--rig", on.rig, "--fps-context", on.context, "--reference-rig", on.home / "skeleton.glb",
                            "--prop", ART / look_of(held, item)[1], "--weapon-rig", on.weapon(item), "--skeleton-only", "--no-diagnostics", "--out", solved)
            if not report.get("ok", True):
                raise SystemExit(f"{name}: {json.dumps(report)[:1500]}")
        slid, gave, short = settle(solved, free_hands(held, spec), done, on)
        print(f"{name}: shoulder slides up to {slid * 100:.0f} cm, forearm gives way up to {gave:.0f}° for the wrist" + (f", foot {short * 100:.0f} cm out of the leg's reach" if short > .005 else ""))
        return name, done

    with ThreadPoolExecutor(8) as pool:
        made = dict(pool.map(one, names or list(found)))
    if old := [n for n in made if found[n][1].get(SOLVED_ON) == OLD_RIG]:
        made |= dict.fromkeys(old, carried_over({n: made[n] for n in old}, out))
    return made


def carried_over(made, out):
    """Clips solved on the old body, all in one GLB on the arms: every hand keeps its place and turn in the view."""
    together, carried = out / "old-body.glb", out / "carried-over.glb"
    shutil.copy(OLD_BODY.home / "skeleton.glb", together)
    put(together, made)
    studio("retarget", together, "--all-clips", "--first-person", "--rig", RIG, "--reference-rig", LAB / "skeleton.glb", "--source-forward", "+Z",
           "--source-eye", ",".join(map(str, OLD_EYE)), "--fps", 60, "--out", carried)
    return carried


def put(pack_path, made):
    """Puts clips, each in the GLB that holds it, into a pack or a set of arms, in place of any clips of their names."""
    pack, sources = glb.Clips(pack_path), {path: glb.Clips(path) for path in set(made.values())}
    pack.doc.setdefault("animations", [])
    builder = glb.Builder()
    builder.blob, builder.views, builder.accessors = bytearray(pack.blob), pack.doc["bufferViews"], pack.doc["accessors"]
    pack.doc["animations"] += [{"name": name} for name in made if name not in pack.clips]
    for animation in pack.doc["animations"]:
        if animation["name"] not in made:
            continue
        source, copied = sources[made[animation["name"]]], {}
        clip = source.clips.get(animation["name"]) or next(iter(source.clips.values()))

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
    glb.resized(clips_path, ARMS_RIG.ready, 1 / larger(), EYE)
    if not names:
        raise SystemExit(f"no specs in {SPECS[0]}")
    setup()
    strangers = [n for n in names if n not in clips_played(definition())]
    if strangers:
        raise SystemExit(f"the held definition plays no {', '.join(strangers)}")
    with tempfile.TemporaryDirectory() as td:
        made = bake(names, Path(td))
        for path in set(made.values()):
            glb.resized(path, path, larger(), EYE)
        put(clips_path, made)
    print(f"lab clips: {', '.join(names)}")
    if nowhere := [c for c in clips_played(definition()) if c not in glb.Clips(clips_path).clips]:
        raise SystemExit(f"the held definition plays {', '.join(nowhere)}, which no spec makes")


def attempt(names):
    """Bakes specs straight into the lab's own arms, for `preview` and the FPS Lab tab, in seconds and with no build."""
    out = LAB / "baked"
    out.mkdir(parents=True, exist_ok=True)
    made, held, found = bake(names, out), definition(), specs()
    people, beasts = ({n: p for n, p in made.items() if wanted(family_of(held, found[n][1]))} for wanted in (lambda f: f != BEAST, lambda f: f in BEASTLY))
    sets = [(name, mine) for name, mine in [*((name, people) for name in SETS), (BEAST, beasts)] if mine]
    with ProcessPoolExecutor(len(sets)) as pool:
        list(pool.map(put, [LAB / f"arms/{name}.glb" for name, _ in sets], [mine for _, mine in sets]))


def written(spec):
    """A spec as its file has it: a line for each key."""
    keys = []

    def held_back(value):
        if isinstance(value, list):
            return [held_back(v) for v in value]
        if not isinstance(value, dict):
            return value
        return {k: [keys.append(x) or f"@{len(keys) - 1}@" for x in v] if k == "keys" else held_back(v) for k, v in value.items()}

    text = json.dumps(held_back(spec), indent=1, ensure_ascii=False)
    return re.sub(r'"@(\d+)@"', lambda m: json.dumps(keys[int(m[1])], ensure_ascii=False), text) + "\n"


def save(name, edited):
    """
    Writes a spec the FPS Lab tab edited over the one it opened, and bakes it into the lab's arms. The tab shows an `idle` key
    with the idle's own fields filled in: those that still match it are left to it again. A new idle takes its family along.
    """
    found, held = specs(), definition()
    if name not in found or edited.get("name") != name:
        raise SystemExit(f"{name}: no spec of this name to save")
    path = found[name][0]
    before = path.read_text()
    layer, idle = weapon_layer(edited), held["families"][family_of(held, edited)]["idle"]["clip"]
    start = weapon_layer(found[idle][1])["keys"][0] if idle in found and idle != name else {}
    for key in layer["keys"]:
        same = [f for f, v in start.items() if f not in ("t", "ease") and key.get(f) == v]
        if key.get("idle") and same:
            for field in same:
                del key[field]
        else:
            key.pop("idle", None)
    path.write_text(written(edited))
    family = [n for n, (_, s) in found.items() if family_of(held, s) == family_of(held, edited)]
    try:
        attempt(family if name == idle else [name])
    except BaseException:
        path.write_text(before)
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("setup")
    show = commands.add_parser("preview")
    show.add_argument("item")
    show.add_argument("action")
    show.add_argument("--arms", help="a set of arms: the beast's for the claws, or else male-leather")
    show.add_argument("--shield", help="the shield's item template (110 is the round one): shows it, and its own guard")
    show.add_argument("--times", help="seconds into the clip, comma-separated, in place of its beats")
    show.add_argument("--out", type=Path)
    poses = commands.add_parser("ready")
    poses.add_argument("out", type=Path)
    make = commands.add_parser("bake")
    make.add_argument("clips", nargs="*")
    make.add_argument("--out", type=Path, default=LAB / "baked")
    quick = commands.add_parser("try")
    quick.add_argument("clips", nargs="*")
    kept = commands.add_parser("save", help="what the FPS Lab tab runs")
    kept.add_argument("clip")
    kept.add_argument("--spec", type=json.loads, required=True)
    into = commands.add_parser("merge")
    into.add_argument("pack", type=Path)
    args = parser.parse_args()
    if args.command == "setup":
        setup()
    elif args.command == "preview":
        preview(args.item, args.action, args.out or LAB / f"previews/{args.item}-{args.action}.png", args.arms, args.shield, [float(t) for t in args.times.split(",")] if args.times else None)
    elif args.command == "ready":
        ready(args.out)
    elif args.command == "try":
        attempt(args.clips)
    elif args.command == "save":
        save(args.clip, args.spec)
    elif args.command == "bake":
        args.out.mkdir(parents=True, exist_ok=True)
        for name, path in bake(args.clips, args.out).items():
            print(f"{name}: {path}")
    else:
        merge(args.pack)


if __name__ == "__main__":
    main()
