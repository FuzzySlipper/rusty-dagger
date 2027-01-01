#!/usr/bin/env python3
"""
Fits the right hand, and a two-hander's left, to every held weapon: `studio motion retarget --first-person --weapon-glb` closes
the arms' own fingers on the weapon's own handle, and moves the hands to it, so the weapon keeps its path in view.

  grips.py fit CLIPS.glb BODY.glb GRIPS.json   fits every weapon, and puts its clips in the pack beside the shared ones
  grips.py check                               how deep each weapon of the last build sits in the hands (`studio motion grip-check`), with a
                                               picture of each at its worst in local/build/fp-arms/lab/fitted

The clips of a family are made with one of its weapons, and a thinner or rounder handle leaves the fingers through it or off it.
So each weapon plays its own: CLIP@ITEM, where the hand or hands that hold it are its own and the rest of the clip is shared.
GRIPS.json says where the weapon then sits in the hand, for the game: by family and item, the `grip` and `hold` that replace the
definition's, and the ones they were fitted `from`. The definition's own say where a clip's hand has the weapon before the fit, and
`grip`'s z how far along the handle the hand goes. A weapon whose definition changes after a build is held as the definition says
until the next one.
"""
import argparse
import json
import sys
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
import lab  # noqa: E402
from arms import Skeleton, degrees_of  # noqa: E402

OUT = lab.LAB / "fitted"
# The arm that moves to its weapon, down to the fingers, and the joint the weapon hangs on.
MOVED = ("upperarm", "upperarm_twist_01", "upperarm_twist_02", "lowerarm", "lowerarm_twist_01", "lowerarm_twist_02", "hand", "weapon",
         *(f"{f}_metacarpal" for f in ("index", "middle", "ring", "pinky")), *(f"{f}_0{i}" for f in ("thumb", "index", "middle", "ring", "pinky") for i in (1, 2, 3)))

# Metres along the handle a fitted hand may be from where the definition has it.
ALONG = .012
# What the weapon models call the part a hand sits against, the least width of one that goes all round the handle, and the
# room a thumb's middle needs under that, at life size.
GUARDS, ROUND, THUMB = ("guard", "tsuba", "bell"), .03, .008
# Metres a finger's joint, or the elbow, may be from where another pose has it on the weapon and count as the same one.
SAME, BEND = .0008, .05
# Metres a left hand goes from its place on the handle in a clip that takes it off, and how far it goes as its hold opens.
LEFT, LEAVING = .1, .06
# How far it may be from its idle place on the handle and still hold it.
OFF = .003


def named(item, clip):
    """An item's own clip."""
    return f"{clip}@{item}"


def pairs(held):
    """Each family and item whose clips it plays: an item's own family, and the shield's for every one-handed weapon."""
    own = [(held["items"][i]["family"], i) for i in lab.held_items(held)]
    shield = held["shield"]["family"]
    return own + [(shield, i) for f, i in own if f != shield and f not in lab.TWO_HANDED]


def clips_of(held, family):
    """Every clip a weapon of a family can be seen in."""
    entry, found = held["families"][family], {}
    parts = [entry["idle"], entry.get("powerHold"), *entry["strikes"].values(), *(entry.get("guard") or {}).values()]
    if family == held["shield"]["family"]:
        parts += held["shield"]["guard"].values()
    return list(dict.fromkeys(p["clip"] for p in parts if isinstance(p, dict)))


def solve(held, skeleton, clips, source, body, family, item):
    """One weapon fitted for one family's clips: its GLB of clips and its weapon rig, both at life size."""
    where = OUT / f"{family}-{item}"
    rig = lab.rig_of(held, skeleton, clips, item, family)
    # The middle of the hand goes where the definition has the hand, not against a guard the rig only guesses at.
    wanted = lab.look_of(held, item, family)[2][2]
    asked, point, disc = where.with_suffix(".asked.json"), wanted, round_guard(held, family, item)
    for _ in range(5):
        rig["parts"]["primaryGrip"] |= {"point": [0, 0, point], "stop": "mid"}
        asked.write_text(json.dumps(rig, indent=1))
        fit_hands(held, source, body, family, rig["weapon"], asked, where)
        # The closing fingers can carry the hand along a long smooth shaft: it is asked for that much the other way.
        off = held_as(held, skeleton, json.loads(where.with_suffix(".weapon-rig.json").read_text()))[0][2] - wanted
        over = 0 if disc is None else thumb_over(disc, held, family, where)
        if over > 0:
            # It closed with the thumb over the rim of a guard that is a whole disc: it belongs under it.
            point, wanted = point + over, max(wanted, wanted + off + over)
        elif abs(off) < ALONG:
            return where
        else:
            point -= off
    raise SystemExit(f"{family} {item}: the hand closes {off * 100:.1f} cm along the handle from the definition's grip")


def guard_of(held, family, item):
    """The corners of a weapon's guard in its model's own axes, or None."""
    doc, blob = glb.read(lab.ART / lab.look_of(held, item, family)[1])
    parts = [doc["meshes"][n["mesh"]] for n in doc["nodes"] if "mesh" in n and n.get("name") in GUARDS]
    return np.concatenate([glb.values(doc, blob, p["attributes"]["POSITION"]) for m in parts for p in m["primitives"]]) if parts else None


def round_guard(held, family, item):
    """Where along its handle the near side of a guard that goes all round it is, which no thumb passes; None for a bar or none."""
    at = guard_of(held, family, item)
    return None if at is None or np.ptp(at[:, :2], axis=0).min() < ROUND else at[:, 2].max()


def thumb_over(disc, held, family, where):
    """Metres of the model a fitted thumb reaches past where it has room under a round guard."""
    clips, rig = glb.Clips(where.with_suffix(".glb")), json.loads(where.with_suffix(".weapon-rig.json").read_text())
    world = clips.world(held["families"][family]["idle"]["clip"], [0])
    hand, (turn, at) = world["hand_r"][0], lab.seated(rig, clips)
    at, along = hand[:3, 3] + hand[:3, :3] @ at, (hand[:3, :3] @ turn)[:, 2]
    joint, last = (world[f"thumb_{n}_r"][0, :3, 3] for n in ("02", "03"))
    # A weapon runs along its -Z. The tip is most of a bone on from the last joint.
    nearest = min((p - at) @ along for p in (joint, last, last + (last - joint) * .8))
    return (disc * rig["socket"]["scale"] + THUMB - nearest) / rig["socket"]["scale"]


def fit_hands(held, source, body, family, weapon, asked, where):
    lab.studio("retarget", source, "--clips", ",".join(clips_of(held, family)), "--first-person", "--rig", lab.RIG, "--reference-rig", body,
               "--source-forward", "+Z", "--source-eye", "0,0,0", "--weapon-glb", weapon, "--weapon-rig", asked,
               "--out-weapon-rig", where.with_suffix(".weapon-rig.json"), "--grip-reference", held["families"][family]["idle"]["clip"], "--fps", 60,
               "--out", where.with_suffix(".glb"))


def held_as(held, skeleton, rig):
    """A fitted socket as the definition says it: the point of the item the palm is on, and the hand's turn on it in degrees."""
    canonical = lab.canonical_rest(skeleton).T @ skeleton.turn["hand_r"]
    turn = canonical @ glb.turn_of(np.array(rig["socket"]["quaternion"], dtype=float))
    at = canonical @ np.array(rig["socket"]["position"]) * lab.larger()
    return (turn.T @ (np.array(held["rig"]["palm"]) - at)).round(4).tolist(), degrees_of(turn.T)


def let_go(base, own, joints, above):
    """
    The left hand and its fingers through a clip that takes it off the handle, as a cast does: it leaves and comes back when the
    shared clip has it, opening out of its fitted hold and into it over the first of the way. Nothing for a clip where it stays on.
    """
    weapon = own["weapon_r"]
    shared = np.linalg.inv(weapon) @ base["hand_l"]
    away = np.linalg.norm(shared[:, :3, 3] - shared[0, :3, 3], axis=1)
    if away.max() < LEFT:
        return {}
    share = np.clip(1 - away / LEAVING, 0, 1)
    share = share * share * (3 - 2 * share)

    def mixed(a, b):
        """From `a` to `b` by each moment's share."""
        m, (p, q) = a.copy(), (np.array([glb.quaternion_of(t[:3, :3]) for t in x]) for x in (a, b))
        q *= np.where((p * q).sum(axis=1, keepdims=True) < 0, -1, 1)
        q = p + (q - p) * share[:, None]
        m[:, :3, :3] = glb.turn_of(q / np.linalg.norm(q, axis=1, keepdims=True))
        m[:, :3, 3] += (b[:, :3, 3] - a[:, :3, 3]) * share[:, None]
        return m

    on = weapon @ np.linalg.inv(weapon[0]) @ own["hand_l"][0]
    made = {"hand_l": mixed(base["hand_l"], on)}
    fingers = [n for n in joints if n.endswith("_l") and n.startswith(("thumb", "index", "middle", "ring", "pinky"))]
    for n in sorted(fingers, key=lambda n: ("metacarpal" not in n, n)):
        inside = lambda world: np.linalg.inv(world[above[n]]) @ world[n]
        made[n] = made[above[n]] @ mixed(inside(base), np.repeat(inside(own)[:1], len(away), axis=0))
    return made


def own_clips(shared, fitted, held, family, item):
    """The fitted hands laid over each shared clip, whose forearms keep their line or give way to what the wrist can do: each joint's matrices in its parent."""
    sides = "rl" if family in lab.TWO_HANDED else "r"
    joints = [n for s in sides for n in (f"{j}_{s}" for j in MOVED) if n in shared.parent_of]
    rest, limits, made, gave = {n: m[0][:3, 3] for n, m in shared.world(None, [0]).items()}, lab.wrist_range(held), {}, 0
    for clip in clips_of(held, family):
        # Twice the clips' own rate: a forearm that gives way quickly would carry the hand off its weapon between slower keys.
        times = np.linspace(0, shared.length(clip), max(2, round(shared.length(clip) * 120) + 1))
        base, own = shared.world(clip, times), fitted.world(clip, times)
        if "l" in sides:
            own |= let_go(base, own, joints, shared.parent_of)
        world = base | {n: own[n] for n in joints}
        at, turns = lambda n: base[n][:, :3, 3], {n: m[:, :3, :3] for n, m in base.items()}
        for side in sides:
            hand, wrist = own[f"hand_{side}"], f"hand_{side}"
            posed, by, _ = lab.posed_arm(side, hand[:, :3, :3], hand[:, :3, 3], lab.unit(at(f"lowerarm_{side}") - at(wrist)), at, turns, at(f"upperarm_{side}"),
                                         rest, limits, lab.FORE_TWISTS[lab.RIG])
            gave = max(gave, by)
            # A weapon's joint never moves in its hand, whatever the solve's rounding.
            world |= posed | {f"weapon_{side}": hand @ np.linalg.inv(hand[0]) @ own[f"weapon_{side}"][0]}
        local = {n: np.linalg.inv(world[shared.parent_of[n]]) @ world[n] for n in joints}
        for side in sides:
            upper = f"upperarm_{side}"
            for n, share in lab.UPPER_TWISTS:
                along = rest[f"lowerarm_{side}"] - rest[upper]
                local[f"{n}_{side}"] = lab.turned_by(local[upper][:, :3, :3], along / np.linalg.norm(along), share, local[f"{n}_{side}"])
        made[named(item, clip)] = clip, times, local
    return made, gave


def own_from(source, where, held, family, item):
    return own_clips(glb.Clips(source), glb.Clips(where.with_suffix(".glb")), held, family, item)


def put(pack_path, made, axes):
    """Adds each weapon's clips to the pack, sharing every track the fit left alone with the clip it was made from."""
    pack = glb.Clips(pack_path)
    builder = glb.Builder()
    builder.blob, builder.views, builder.accessors = bytearray(pack.blob), pack.doc["bufferViews"], pack.doc["accessors"]
    pack.doc["animations"] = [a for a in pack.doc["animations"] if "@" not in a["name"]]
    for name, (clip, times, local) in made.items():
        whole = pack.clips[clip]
        channels = [c for c in whole["channels"] if pack.names[c["target"]["node"]] not in local]
        samplers = [whole["samplers"][c["sampler"]] for c in channels]
        channels = [{"sampler": i, "target": c["target"]} for i, c in enumerate(channels)]
        for joint, m in local.items():
            node = pack.names.index(joint)
            base = axes[pack.parent_of[joint]].T
            turns = np.array([glb.quaternion_of(r) for r in base @ m[:, :3, :3] @ axes[joint]])
            for k in range(1, len(turns)):
                turns[k] *= 1 if turns[k] @ turns[k - 1] >= 0 else -1
            tracks = [("rotation", turns, "VEC4")]
            places = m[:, :3, 3] @ base.T
            if np.abs(places - pack.doc["nodes"][node].get("translation", (0, 0, 0))).max() > 1e-5:
                tracks.append(("translation", places, "VEC3"))
            for path, rows, kind in tracks:
                kept = glb.kept(times, rows, path)
                channels.append({"sampler": len(samplers), "target": {"node": node, "path": path}})
                samplers.append({"input": builder.track(times[kept, None], "SCALAR", bounds=True), "output": builder.track(rows[kept], kind), "interpolation": "LINEAR"})
        pack.doc["animations"].append({"name": name, "channels": channels, "samplers": samplers})
    glb.write(pack_path, pack.doc, builder.blob)


def fit(clips_path, body_path, grips_path):
    held, skeleton = lab.definition(), Skeleton(lab.WORK / "skeleton.glb")
    OUT.mkdir(parents=True, exist_ok=True)
    glb.thinned(clips_path)
    source, body = OUT / "clips.glb", OUT / "body.glb"
    glb.resized(clips_path, source, 1 / lab.larger(), lab.EYE)
    glb.resized(body_path, body, 1 / lab.larger(), lab.EYE)
    shared, wanted = glb.Clips(source), pairs(held)
    with ThreadPoolExecutor(8) as pool:
        solved = list(pool.map(lambda pair: solve(held, skeleton, shared, source, body, *pair), wanted))
    made, said = {}, {}
    with ProcessPoolExecutor(8) as pool:
        owned = list(pool.map(own_from, *zip(*((source, where, held, *pair) for pair, where in zip(wanted, solved)))))
    for (family, item), where, (own, gave) in zip(wanted, solved, owned):
        for name, (clip, times, local) in own.items():
            for m in local.values():
                m[:, :3, 3] *= lab.larger()
            made[name] = clip, times, local
        print(f"{family} {item}: forearm gives way up to {gave:.0f}° for the wrist")
        rig = json.loads(where.with_suffix(".weapon-rig.json").read_text())
        grip, hold = held_as(held, skeleton, rig)
        _, _, was_grip, was_hold = lab.look_of(held, item, family)
        said.setdefault(family, {})[item] = {"grip": grip, "hold": hold, "from": {"grip": was_grip, "hold": was_hold}}
    put(clips_path, made, skeleton.turn)
    grips_path.parent.mkdir(parents=True, exist_ok=True)
    grips_path.write_text(json.dumps(said, indent=1) + "\n")
    print(f"{len(wanted)} weapon fits, {len(made)} clips of their own")


def poses(clips, family, item, held):
    """Every way the hands hold a weapon through its own clips, each once: the world of each, as a stack."""
    sides = "rl" if family in lab.TWO_HANDED else "r"
    near = [n for s in sides for n in clips.names if n.endswith(f"_{s}") and n.startswith(("hand", "thumb", "index", "middle", "ring", "pinky"))]
    found, kept = [], np.zeros((0, 3 * (len(near) + len(sides))))
    for clip in clips_of(held, family):
        # On the clip's own frames: between them the studio blends the weapon's joint apart from the hand, and the game doesn't.
        world = clips.world(named(item, clip), np.arange(round(clips.length(clip) * 60) + 1) / 60)
        weapon = np.linalg.inv(world["weapon_r"])
        rows = np.concatenate([(weapon @ world[n])[:, :3, 3] / SAME for n in near] + [(weapon @ world[f"lowerarm_{s}"])[:, :3, 3] / BEND for s in sides], axis=1)
        # A cast takes the left hand off the handle and back: it is measured while it is on it.
        left = (weapon @ world["hand_l"])[:, :3, 3]
        on = np.linalg.norm(left - left[0], axis=1) < OFF if len(sides) > 1 else np.ones(len(rows), dtype=bool)
        for i, row in enumerate(rows):
            if not on[i]:
                continue
            if not len(kept) or np.abs(kept - row).max(axis=1).min() > 1:
                kept = np.vstack([kept, row])
                found.append({n: m[i] for n, m in world.items()})
    return {n: np.stack([w[n] for w in found]) for n in found[0]}


def check():
    """How deep each weapon sits in the skin of the hands on it, in every way its own clips have them. Not how a hand leaves the handle for a cast."""
    held, clips = lab.definition(), glb.Clips(lab.LAB / "arms/male-leather.glb")

    def deepest(pair):
        family, item = pair
        where = OUT / f"{family}-{item}"
        world, above = poses(clips, family, item, held), {n: p for n, p in clips.parent_of.items() if p in clips.parent_of or p == "root"}
        count = len(world["hand_r"])
        joints = [n for i, n in enumerate(clips.names) if i in clips.rest]
        local = {n: np.linalg.inv(world[above[n]]) @ world[n] if above.get(n) in joints else world[n] for n in joints}
        lab.write_clip(where.with_suffix(".poses.glb"), "poses", np.arange(count) / 60, local, {n: above[n] for n in joints if above.get(n) in joints},
                       {n: m[0][:3, 3] for n, m in clips.world(None, [0]).items()}, {n: clips.rest[clips.names.index(n)] for n in joints})
        found = lab.studio("grip-check", "--rig-glb", OUT / "body.glb", "--weapon-glb", lab.ART / lab.look_of(held, item)[1], "--weapon-rig", where.with_suffix(".weapon-rig.json"),
                           "--clips-glb", where.with_suffix(".poses.glb"), "--fps", 60, "--sheet", where.with_suffix(".png"), told=True)["clips"][0]
        worst = max((hand["worst"]["deepestMm"], hand["worst"]["deepestPart"], hand["side"]) for hand in found["hands"])
        return found["ok"], f"{family} {item}: {worst[0]:.1f} mm deep at most ({worst[2]} {worst[1]}), in {count} ways of holding it"

    with ThreadPoolExecutor(8) as pool:
        found = list(pool.map(deepest, pairs(held)))
    for ok, said in found:
        print("ok   " if ok else "FAULT", said)
    return 0 if all(ok for ok, _ in found) else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    make = commands.add_parser("fit")
    make.add_argument("clips", type=Path)
    make.add_argument("body", type=Path)
    make.add_argument("grips", type=Path)
    commands.add_parser("check")
    args = parser.parse_args()
    return check() if args.command == "check" else fit(args.clips, args.body, args.grips)


if __name__ == "__main__":
    sys.exit(main())
