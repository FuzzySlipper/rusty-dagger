#!/usr/bin/env python3
"""
Checks the built first-person arms against the held definition. Exits 1 with a line per fault. Takes seconds.

  check.py [--strikes]      --strikes also lists how each strike reads: what cocks, snaps and holds in view, and what doesn't,
                            and which light strikes of a family look alike as they hit

What it holds to:
  - every clip the definition names is in every human set of arms, and the build is newer than what it was made from;
  - the game's eye is the clips' own: `arms.shoulder` is where the rig's clip has the shoulder in this build;
  - no hand or finger is shrunk to a point, and no cuff is wrung round;
  - every weapon has its own fit of every clip it plays (grips.py), made from the `grip` and `hold` the definition still has, and
    held so, the game draws it where the shared clip has it;
  - an item sits in the hand: the fingers close on its handle, and a two-hander's other hand is on it too;
  - a weapon with a guard is held up against it, as a sword is, not down by its pommel;
  - no clip made in the lab bends a wrist past its range (the definition's `rig.wrist`), or the game would turn the hand
    back, weapon and all, and draw another swing than the one that was made;
  - a clip starts where the idle leaves the hands, and a held guard starts where raising it ends and is let down from there;
  - a kick lands with the foot straight and stays out, a spell leaves an open palm facing ahead, and no clip of ours shows
    where an arm or leg is cut off;
  - nothing Git tracks holds the bought art or anything drawn from it.

`KNOWN` lists faults in the bought clips that are waiting to be redone. A fault there is reported and does not fail; one
that has gone away does, so the list stays true. How a strike reads is a matter of taste, so --strikes never fails.
How deep a weapon sits in the skin is `grips.py check`, which takes longer. None of it replaces looking: play it in the game, and show the frames to someone who hasn't been told what changed.
"""
import argparse
import json
import subprocess
import sys
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import glb  # noqa: E402
import grips as fits  # noqa: E402
import lab  # noqa: E402
from arms import ROOT, shoulder_of, turned  # noqa: E402

# How far a fitted weapon may be drawn from where the shared clip has it, at its grip and in its turn.
MOVED, TURNED = .002, .5
ROLL = 200  # Degrees a hand may roll about its forearm. The halberd's recovery comes near it out of view.
EYE_OFF = .002  # Metres the definition's shoulder may be from the built one.
GRIP = .075  # Metres from an item's handle line to the middle of the curled fingers.
OFF_GRIP = .09  # The same for the other hand on a two-hander: some clips slide it.
NEAR_GUARD = .025  # Metres from it to the middle of the nearest finger.
BENT = 3  # Degrees the Engine may turn a hand back.
HANDOVER = .06  # Metres a hand may be from the idle when a strike starts: the game blends over a tenth of a second.
FRESH = ("arms.py", "build.py", "noise.py", "glb.py", "grips.py", "build.sh")
# (check, clip): bought clips known to be wrong, waiting for a redo in the lab.
KNOWN = {}
STRAIGHT = 20  # Degrees a kicking leg or its foot may point aside as it lands.
KICK_HELD = .1  # Seconds a kick stays out after it lands, within a tenth of its reach.
OPEN = .7  # How squarely a spell's palm faces ahead as it leaves: the cosine.
# Seconds a middling attack takes to its strike, to its recovery, and to its end: the game stretches each part of a clip to its weapon's own.
PLAYED = (0, .22, .35, .65)
CUT = .08  # Seconds a cut may take there.
SEEN = np.tan(np.radians(65 / 2))
ALIKE = .45  # How near two strikes' weapons may lie on the screen as they hit, in half its height, before they pass for one move,
SLOPED = 40  # unless they slope this many degrees apart: a dagger is so short that every strike of it lies near the last.


def view(points):
    """Points [right, up, forward] from the eye as places on the screen: -1 to 1 each way, NaN behind it."""
    ahead = np.where(points[..., 2] > .05, points[..., 2], np.nan)
    return np.stack([points[..., 0] / ahead / SEEN / (16 / 9), points[..., 1] / ahead / SEEN], axis=-1)


def eyes(held, faults):
    """The clips are seen from the eye they were made for."""
    built = shoulder_of(glb.Clips(lab.ARMS / "arms-male-leather.glb"), held)
    off = np.linalg.norm(np.subtract(built, held["arms"]["shoulder"]))
    if off > EYE_OFF:
        faults.append(("eye", held["rig"]["clip"], f"every clip draws {off * 100:.1f} cm out of place: set the definition's arms.shoulder to {built}"))


def grips(held, arms, faults):
    """The fingers close on every item, in its idle."""
    for item in lab.held_items(held):
        family = held["items"][item]["family"]
        clip = fits.named(item, held["families"][family]["idle"]["clip"])
        world = arms.world(clip, [0])
        rig = json.loads((fits.OUT / f"{family}-{item}.weapon-rig.json").read_text())
        hand, (turn, at) = world["hand_r"][0], lab.seated(rig, arms)
        turn, at = hand[:3, :3] @ turn, hand[:3, 3] + hand[:3, :3] @ at
        for side, most in (("r", GRIP), ("l", OFF_GRIP)):
            if side == "l" and family not in lab.TWO_HANDED:
                continue
            palm = np.mean([world[f"{f}_02_{side}"][0, :3, 3] for f in ("index", "middle", "ring", "pinky")], axis=0)
            away = (palm - at) - turn[:, 2] * ((palm - at) @ turn[:, 2])
            if np.linalg.norm(away) > most / lab.larger():
                faults.append((f"grip {side}", clip, f"item {item}'s handle is {np.linalg.norm(away) * 100:.0f} cm from the {'right' if side == 'r' else 'left'} hand's fingers"))


def at_guards(held, arms, faults):
    """The hand that holds a weapon with a guard sits against it."""
    for item in lab.held_items(held):
        family = held["items"][item]["family"]
        corners = fits.guard_of(held, family, item)
        if corners is None:
            continue
        rig = json.loads((fits.OUT / f"{family}-{item}.weapon-rig.json").read_text())
        # The item runs along its -Z: the guard's near side is its greatest z.
        guard = corners[:, 2].max() * rig["socket"]["scale"]
        world = arms.world(fits.named(item, held["families"][family]["idle"]["clip"]), [0])
        hand, (turn, at) = world["hand_r"][0], lab.seated(rig, arms)
        at, along = hand[:3, 3] + hand[:3, :3] @ at, (hand[:3, :3] @ turn)[:, 2]
        gap = min((world[f"{f}_02_r"][0, :3, 3] - at) @ along for f in ("index", "pinky")) - guard
        if gap > NEAR_GUARD:
            faults.append(("guard gap", f"item {item}", f"is held {gap * 100:.1f} cm below its guard: take its `grip` z in the definition down by the difference"))


def wrists(held, arms, named, faults):
    """No clip of ours asks a wrist for more than the Engine allows. The bought ones that do are listed."""
    limits, ours, bought = lab.wrist_range(held), lab.specs(), []
    for clip in sorted(named):
        world = arms.world(clip, np.arange(round(arms.length(clip) * 60) + 1) / 60)
        back = max(lab.turned_back(world, side, limits).max() for side in "rl")
        if back > BENT and clip in ours:
            faults.append(("wrist", clip, f"bends a wrist {back:.0f}° past its range, so the game draws another swing: turn the key's `forearm` or ease its aim"))
        elif back > 20:
            bought.append(f"{clip} {back:.0f}°")
    if bought:
        print(f"bought clips the game bends back into the wrist's range: {', '.join(bought)}")


def drawn(world, palm, said):
    """Where the Engine draws an item, and its turn, from the hand of a clip and the `grip` and `hold` it is told."""
    at = lambda n: world[f"{n}_r"][:, :3, 3]
    frame = lab.hand_frame(at("hand"), at("index_01"), at("middle_01"), at("pinky_01"), "r")
    turn = frame @ turned(said["hold"]).T
    return at("hand") + frame @ palm - turn @ (np.array(said["grip"]) / lab.larger()), turn


def fitted(held, faults):
    """Every weapon has its own clips, bends no wrist too far in them, and is drawn where the shared clip has it."""
    with ProcessPoolExecutor(8) as pool:
        for found in pool.map(fitted_to, [held] * 8, [fits.pairs(held)[i::8] for i in range(8)]):
            faults += found


def fitted_to(held, pairs):
    arms, faults = glb.Clips(lab.LAB / "arms/male-leather.glb"), []
    said, limits = json.loads((lab.ARMS / "grips.json").read_text()), lab.wrist_range(held)
    palm = np.array(held["rig"]["palm"]) / lab.larger()
    for family, item in pairs:
        fit, (_, _, grip, hold) = said.get(family, {}).get(item), lab.look_of(held, item, family)
        was = {"grip": grip, "hold": hold}
        if not fit or fit["from"] != was:
            faults.append(("fit", f"{family} {item}", "has no fit made from the definition's grip and hold, so the game uses the shared clips: run build.sh"))
            continue
        for clip in fits.clips_of(held, family):
            own = fits.named(item, clip)
            if own not in arms.clips:
                faults.append(("fit", own, "is not in the build"))
                continue
            times = np.arange(round(arms.length(clip) * 60) + 1) / 60
            mine = arms.world(own, times)
            (at, turn), (at_was, turn_was) = drawn(mine, palm, fit), drawn(arms.world(clip, times), palm, was)
            off = np.linalg.norm(at - at_was, axis=1).max()
            round_by = np.degrees(np.arccos(np.clip((np.einsum("nij,nij->n", turn, turn_was) - 1) / 2, -1, 1))).max()
            if off > MOVED or round_by > TURNED:
                faults.append(("fit", own, f"draws the weapon {off * 1000:.0f} mm and {round_by:.1f}° from where {clip} has it"))
            back = max(lab.turned_back(mine, side, limits).max() for side in ("rl" if family in lab.TWO_HANDED else "r"))
            if back > BENT:
                faults.append(("wrist", own, f"bends a wrist {back:.0f}° past its range"))
    return faults


def handovers(held, arms, named, faults):
    """Clips meet where one hands over to the next."""
    ours = lab.specs()

    def apart(a, at_a, b, at_b, hands):
        one, two = arms.world(a, [at_a]), arms.world(b, [at_b])
        return max(np.linalg.norm(one[f"hand_{h}"][0, :3, 3] - two[f"hand_{h}"][0, :3, 3]) for h in hands) * lab.larger()

    for name, family in held["families"].items():
        idle = family.get("idle", {}).get("clip")
        both = "rl" if name in lab.TWO_HANDED else "r"
        for action, strike in family.get("strikes", {}).items():
            # A power attack goes on from its wind-up, a kick and a spell are drawn by the other side, a punch starts from a guard, and claws and bows cut in.
            if idle and action.startswith("fast") and name in lab.RECIPES:
                gap = apart(idle, 0, strike["clip"], strike["marks"]["start"] * arms.length(strike["clip"]), both)
                if gap > HANDOVER:
                    faults.append(("start", strike["clip"], f"{name} {action} starts {gap * 100:.0f} cm from its idle"))
        if "powerIn" in family.get("strikes", {}) and name in lab.RECIPES:
            draw, loose = family["strikes"]["powerIn"], family["strikes"]["powerOut"]
            gap = apart(draw["clip"], arms.length(draw["clip"]), loose["clip"], loose["marks"]["start"] * arms.length(loose["clip"]), both)
            if gap > HANDOVER:
                faults.append(("power", loose["clip"], f"{name}'s power blow starts {gap * 100:.0f} cm from its wind-up"))
    for family, strike in ((n, f["strikes"][a]) for n, f in held["families"].items() for a in ("kick", "cast") if a in f.get("strikes", {})):
        idle, clip = held["families"][family]["idle"]["clip"], strike["clip"]
        # Claws and bows borrow; whoever's idle a clip was made on is the first to name it.
        if clip in ours and named[clip].startswith(f"families.{family}."):
            for end in (0, arms.length(clip)):
                if (gap := apart(idle, 0, clip, end, "rl" if held["families"][family].get("twoHanded") else "r")) > HANDOVER:
                    faults.append(("start", clip, f"{'starts' if end == 0 else 'ends'} {gap * 100:.0f} cm from the {family} idle"))
    for name, guard in [*((n, f["guard"]) for n, f in held["families"].items() if "guard" in f), ("shield", held["shield"]["guard"])]:
        if guard and all(k in guard for k in ("raise", "hold")):
            gap = apart(guard["raise"]["clip"], arms.length(guard["raise"]["clip"]), guard["hold"]["clip"], 0, "l" if name == "shield" else "r")
            if gap > HANDOVER:
                faults.append(("guard", guard["hold"]["clip"], f"{name}'s guard is held {gap * 100:.0f} cm from where raising it ends"))
            if (gap := apart(guard["hold"]["clip"], 0, guard["lower"]["clip"], 0, "l" if name == "shield" else "r")) > HANDOVER:
                faults.append(("lower", guard["lower"]["clip"], f"{name}'s guard is let down from {gap * 100:.0f} cm away from where it is held"))
            if parry := guard.get("parry"):
                for when, at in (("starts", 0), ("ends", arms.length(parry["clip"]))):
                    if (gap := apart(guard["hold"]["clip"], 0, parry["clip"], at, "r")) > HANDOVER:
                        faults.append(("parry", parry["clip"], f"{name}'s parry {when} {gap * 100:.0f} cm away from where the guard is held"))


def kicks_and_casts(held, arms, faults):
    """A kick lands straight and stays out; a spell leaves an open palm; and no limb's cut end comes into view."""
    eye, ours = lab.EYE, lab.specs()
    strikes = {s["clip"]: (a, s["marks"]) for f in held["families"].values() for a, s in f.get("strikes", {}).items() if a in ("kick", "cast")}
    for clip in sorted(ours):
        times = np.arange(round(arms.length(clip) * 60) + 1) / 60
        world = arms.world(clip, times)
        at = lambda joint: (world[joint][:, :3, 3] - eye) * np.array([-1, 1, 1])
        action, marks = strikes.get(clip, (None, None))
        for upper, lower, down in (("upperarm_r", "lowerarm_r", .12), ("upperarm_l", "lowerarm_l", .12), ("thigh_r", "calf_r", .3)):
            cut = view(at(upper) + (at(lower) - at(upper)) * down)
            if (shown := np.nan_to_num(np.abs(cut), nan=9).max(axis=1) < 1).any():
                faults.append(("severed", clip, f"shows the cut end of {upper} at {times[shown.argmax()]:.2f} s"))
        if not action:
            continue
        hit = int(round(marks["strike"] * arms.length(clip) * 60))
        if action == "kick":
            aside = max(np.degrees(np.arctan2(abs(way[0]), np.hypot(way[1], way[2]))) for way in (at("ball_r")[hit] - at("foot_r")[hit], at("foot_r")[hit] - at("thigh_r")[hit]))
            reach = at("foot_r")[:, 2]
            out = (reach[hit:] > reach.max() * .9).cumprod().sum() / 60
            if aside > STRAIGHT:
                faults.append(("kick", clip, f"lands with the leg or foot {aside:.0f}° aside"))
            if out < KICK_HELD:
                faults.append(("kick", clip, f"stays out {out:.2f} s after it lands"))
            if not (np.abs(view(at("ball_r")[hit])) < 1).all():
                faults.append(("kick", clip, "lands out of view"))
        else:
            frame = lab.hand_frame(*(world[f"{n}_l"][:, :3, 3] for n in ("hand", "index_01", "middle_01", "pinky_01")), "l")
            if (ahead := -frame[hit, 2, 2]) < OPEN:
                faults.append(("cast", clip, f"throws with the palm {np.degrees(np.arccos(np.clip(ahead, -1, 1))):.0f}° from facing ahead"))
            if not (np.abs(view(at("middle_01_l")[hit])) < 1).all():
                faults.append(("cast", clip, "throws out of view"))


def strikes(held, arms):
    """How each strike reads at the speed the game plays it: anticipation, a cut of a few frames, and a finish held in view."""
    print(f"{'strike':18}{'cocked':>8}{'in view':>9}{'cut':>8}{'held':>8}  what a viewer misses")
    for family in lab.RECIPES:
        item = next(i for i in lab.held_items(held) if held["items"][i]["family"] == family)
        tip = json.loads((lab.LAB / f"rigs/{item}.weapon-rig.json").read_text())
        blade = -tip["aim"]["muzzle"][2] / lab.larger()
        rate, lines = held["families"][family], {}
        for action, strike in rate["strikes"].items():
            if not action.startswith(("fast", "powerOut")):
                continue
            length, marks = arms.length(strike["clip"]), strike["marks"]
            times = np.linspace(marks["start"] * length, marks["end"] * length, 120)
            grip, point, _ = lab.swing(arms, strike["clip"], item, times)
            shown = np.stack([view(grip + point * blade * s) for s in np.linspace(.1, 1, 8)], axis=1)
            inside = np.nan_to_num((np.abs(shown) < 1).all(axis=2)).mean(axis=1)
            hit, over = marks["strike"] * length, marks["recover"] * length
            turned = np.degrees(np.arccos(np.clip(point @ point[0], -1, 1)))
            before, after = times <= hit, (times >= hit) & (times <= over)
            cocked, seen_before = turned[before].max(), inside[before].mean()
            played = np.interp(times, [marks[m] * length for m in ("start", "strike", "recover", "end")], PLAYED)
            # The swing itself: around the fastest moment, while it goes at three tenths of that or more.
            speed = np.degrees(np.arccos(np.clip((point[1:] * point[:-1]).sum(axis=1), -1, 1))) / np.diff(played)
            peak = int(speed.argmax())
            slow = np.flatnonzero(speed < speed[peak] * .3)
            cut = played[min(slow[slow > peak], default=len(speed))] - played[max(slow[slow < peak], default=0)]
            # Where the weapon lies on the screen from the hit until the view starts back, as a viewer takes it in.
            lines[action] = np.nanmean(shown[after], axis=0) * [16 / 9, 1]
            held_for = inside[after].mean() if after.any() else 0
            misses = [m for m, bad in (("no wind-up", cocked < 35), ("wind-up out of view", seen_before < .3), ("slow cut", cut > CUT), ("finish out of view", held_for < .3)) if bad]
            print(f"{family + ' ' + action:18}{cocked:7.0f}°{seen_before:8.0%}{cut:7.2f}s{held_for:8.0%}  {', '.join(misses) or '-'}")
        fast = [a for a in lines if a.startswith("fast")]  # A power blow is one of them done harder.
        pairs = [(np.nanmean(np.linalg.norm(lines[a] - lines[b], axis=1)), a, b) for i, a in enumerate(fast) for b in fast[i + 1:]]
        slope = {a: np.subtract(*lines[a][~np.isnan(lines[a]).any(axis=1)][[-1, 0]]) for a in fast}
        for apart, a, b in sorted(pairs):
            crossed = np.degrees(np.arccos(np.clip(slope[a] @ slope[b] / np.linalg.norm(slope[a]) / np.linalg.norm(slope[b]), -1, 1)))
            if apart < ALIKE and crossed < SLOPED:
                print(f"{family + ' ' + a:18}looks like {b} at the hit: the weapon lies {apart:.2f} of half a screen away and {crossed:.0f}° round; give one another line or finish")


def tracked(faults):
    """The licence: nothing bought, and nothing drawn from it, is in Git."""
    listed = subprocess.run(["git", "ls-files", "-c", "-o", "--exclude-standard"], cwd=ROOT, capture_output=True, text=True, check=True).stdout.splitlines()
    for path in listed:
        name = Path(path).name
        if name == "first-person.rpak" or (name.endswith((".fbx", ".glb")) and (name.startswith(("arms-", "FPP_", "BOW_", "CHANM_")) or "fp-melee" in path)):
            faults.append(("licence", path, "bought art, or made from it, must stay in local/"))
        elif path.endswith(".motion.json") and "traced from the bought clip" in (ROOT / path).read_text():
            faults.append(("licence", path, "a traced draft must stay in local/authoring/fp-lab until its keys are our own"))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--strikes", action="store_true")
    args = parser.parse_args()
    faults = []
    tracked(faults)
    if not (lab.ARMS / "arms-male-leather.glb").exists():
        raise SystemExit("no arms to check: run authoring/tools/fp-arms/build.sh")
    held = lab.definition()
    lab.setup()
    named = lab.clips_played(held)
    for name in lab.SETS:
        missing = [c for c in named if c not in glb.Clips(lab.ARMS / f"arms-{name}.glb").clips]
        faults += [("missing", c, f"{named[c]} names it, and arms-{name} hasn't got it") for c in missing]
    built = (lab.ARMS / "arms-male-leather.glb").stat().st_mtime
    sources = [*(Path(__file__).parent / n for n in FRESH), ROOT / "authoring/specs/fp-arms/arms.json", *(p for p, _ in lab.specs().values())]
    faults += [("stale", str(p.relative_to(ROOT)), "changed since the arms were built: run build.sh") for p in sources if p.stat().st_mtime > built]
    for clip in json.loads((lab.WORK / "convert.json").read_text())["clips"]:
        if clip["collapsed"]:
            faults.append(("collapsed", clip["name"], f"shrinks {', '.join(clip['collapsed'])} to a point"))
        if clip["forearmRollDeg"] > ROLL:
            faults.append(("roll", clip["name"], f"rolls a hand {clip['forearmRollDeg']}° about its forearm"))
        if clip["knuckleErrorMm"] > .5:
            faults.append(("knuckle", clip["name"], f"moves a hand {clip['knuckleErrorMm']} mm from where the bought clip has it"))
    arms = glb.Clips(lab.LAB / "arms/male-leather.glb")
    if not any(kind == "missing" for kind, _, _ in faults):
        eyes(held, faults)
        fitted(held, faults)
    if not any(kind in ("missing", "fit") for kind, _, _ in faults):
        grips(held, arms, faults)
        at_guards(held, arms, faults)
        handovers(held, arms, named, faults)
        kicks_and_casts(held, arms, faults)
        wrists(held, arms, named, faults)
        if args.strikes:
            strikes(held, arms)
    found = {(kind, where) for kind, where, _ in faults}
    for kind, where, what in faults:
        print(f"{'known' if (kind, where) in KNOWN else 'FAULT'}: {where}: {what}" + (f" ({KNOWN[kind, where]})" if (kind, where) in KNOWN else ""))
    gone = [k for k in KNOWN if k not in found]
    for kind, where in gone:
        print(f"FAULT: {where}: its known {kind} fault is gone, so take it off KNOWN")
    bad = [f for f in faults if (f[0], f[1]) not in KNOWN] + gone
    print(f"{len(named)} clips, {len(lab.held_items(held))} items: {'ok' if not bad else f'{len(bad)} faults'}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
