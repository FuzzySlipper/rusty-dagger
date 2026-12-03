#!/usr/bin/env python3
"""Make an own-rig creature's idle, attack and hurt clip packs from its walking clip pack (rusty-dagger #11342, #11344).

    creature_actions.py WALKING.glb SPEC.json OUT_DIR ID

A creature on its own rig (creature_to_glb.py) ships one clip, `walking`. The game plays its rest as `idle`, a strike as
`attack` and a flinch as `hurt` (splat-enemies.py OWN_CLIPS); its death is the ragdoll on its own skeleton (#11350). SPEC.json
(kept in the creature's work folder) says how each is made, as turns about world axes at bones (the GLB's: +Y up, the creature
facing +Z; positive x tips the front down) and moves of bones along them, over a base pose:

    {"base": "rest" | {"walk": SECONDS} | "walk",   # rest; one frame of the walk; or the walk running on underneath
     "idle": {"seconds": 6, "loop": true, "waves": [[BONE, AXIS, DEGREES, CYCLES, PHASE], ...]},
     "attack": {"seconds": 1.4, "base": ..., "keys": [[BONE, AXIS, [[FRACTION, DEGREES], ...]], ...],
                "moves": [[BONE, AXIS, [[FRACTION, METRES], ...]], ...]},
     "hurt": {"from": "MIXAMO.glb", "span": [A, B], "speed": 1, "damp": {"Leg": 0.3}, "keys": ...}}

A clip with `from` is a Mixamo clip retargeted onto the base (retarget_rest.py's way, for the biped-ish rigs that share its
bone names): each named bone turns, in the world, by the clip's turn away from its own mean pose (a loop) or its first frame (a one-shot, so it
leaves and returns to the base) over SPAN seconds of it,
the hips moving with it, scaled by hip height. `damp` keeps that share of the turn on bones whose names contain a pattern,
`speed` plays it faster, and keys, waves and moves add on top. The library clips are PINOC's free Mixamo exports, the shared
enemies' sources (splat-enemies.py COMBAT).

A clip takes the spec's base unless it names its own. A wave runs CYCLES whole cycles over the clip (so a loop has no seam);
keys ease from one to the next and start and end at 0, so a one-shot leaves and returns to its base, the idle's. A world turn
at a bone is put in its own frame through its parent's base pose (parent^-1 * turn * parent * base), so a bent chain turns
the same world way and turns down a chain add up. The quadruped rig's rest is the clay it was baked standing in; a biped's is
its bind pose, arms out, so a biped takes a frame of its walk (feet together, arms down) as its base. Flyers and swimmers
take the walk running on: their beat or swim is their rest.

Writes ID-NAME.glb for each clip the spec has, clip packs on the walking pack's joints, rests, skin and inverse binds, and
lists them in OUT_DIR's ID.glb.json clips, where ready.json takes a final's clips from; run it again after creature_to_glb.py
rewrites the report.
"""
import argparse
import json
import math
import sys
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Rot

sys.path.insert(0, str(Path(__file__).resolve().parent))
from creature_perch import accessor, ease, read_glb, sampler_values, write   # noqa: E402

FPS = 24
AXES = {'x': np.array([1.0, 0, 0]), 'y': np.array([0, 1.0, 0]), 'z': np.array([0, 0, 1.0])}
CLIPS = ('idle', 'attack', 'hurt')


def keyed(points, f):
    """The value at clip fractions f of eased keys [[fraction, value], ...], from 0 at the start to 0 at the end."""
    points = sorted(points)
    if points[0][0] > 0:
        points = [[0.0, 0.0]] + points
    if points[-1][0] < 1:
        points = points + [[1.0, 0.0]]
    at = np.array([p[0] for p in points]); value = np.array([p[1] for p in points], float)
    i = np.clip(np.searchsorted(at, f, side='right') - 1, 0, len(at) - 2)
    span = np.maximum(at[i + 1] - at[i], 1e-9)
    return value[i] + (value[i + 1] - value[i]) * ease((f - at[i]) / span)


def world_motion(path, span, speed):
    """A Mixamo clip's frame times (from 0, at FPS, played SPEED times as fast), each bone's world rotation and the hips'
    world position over them."""
    doc, blob = read_glb(path)
    nodes = doc['nodes']
    parent = {c: n for n, node in enumerate(nodes) for c in node.get('children', [])}
    clip = doc['animations'][0]
    channels = {(c['target']['node'], c['target']['path']): clip['samplers'][c['sampler']] for c in clip['channels']}
    length = max(float(accessor(doc, blob, s['input']).max()) for s in clip['samplers'])
    start, end = span or (0.0, length)
    seconds = (end - start) / speed
    t = np.arange(int(round(seconds * FPS)) + 1) / FPS
    at = np.minimum(start + t * speed, length - 1e-6)
    memo = {}

    def matrices(n):
        if n not in memo:
            node = nodes[n]
            T = sampler_values(doc, blob, channels[(n, 'translation')], at) if (n, 'translation') in channels \
                else np.repeat([node.get('translation', [0, 0, 0])], len(at), 0)
            Q = sampler_values(doc, blob, channels[(n, 'rotation')], at) if (n, 'rotation') in channels \
                else np.repeat([node.get('rotation', [0, 0, 0, 1])], len(at), 0)
            S = sampler_values(doc, blob, channels[(n, 'scale')], at) if (n, 'scale') in channels \
                else np.repeat([node.get('scale', [1, 1, 1])], len(at), 0)
            M = np.repeat(np.eye(4)[None], len(at), 0)
            M[:, :3, :3] = Rot.from_quat(Q).as_matrix() * np.asarray(S)[:, None, :]
            M[:, :3, 3] = T
            memo[n] = matrices(parent[n]) @ M if n in parent else M
        return memo[n]

    turns = {}
    for n, node in enumerate(nodes):
        name = node.get('name', '')
        if name.startswith('mixamorig:'):
            m = matrices(n)[:, :3, :3]
            turns[name.removeprefix('mixamorig:')] = Rot.from_matrix(m / np.linalg.norm(m, axis=1, keepdims=True))
    hips = next(n for n, node in enumerate(nodes) if node.get('name') == 'mixamorig:Hips')
    return t, turns, matrices(hips)[:, :3, 3]


def mean_turn(r):
    """The mean of rotations r, sign-aligned to the first."""
    q = r.as_quat()
    q[(q @ q[0]) < 0] *= -1
    m = q.mean(0)
    return Rot.from_quat(m / np.linalg.norm(m))


def packs(walking, spec):
    doc, blob = read_glb(walking)
    if len(doc.get('skins', [])) != 1 or 'meshes' in doc or len(doc.get('animations', [])) != 1:
        raise SystemExit(f'{walking}: not a clip pack (one skin, one animation, no mesh)')
    nodes = doc['nodes']
    parent = {c: n for n, node in enumerate(nodes) for c in node.get('children', [])}
    by_name = {node.get('name'): n for n, node in enumerate(nodes)}
    walk = doc['animations'][0]
    beat = {(c['target']['node'], c['target']['path']): walk['samplers'][c['sampler']] for c in walk['channels']}

    def node(bone):
        found = by_name.get(bone, by_name.get(f'mixamorig:{bone}'))
        if found is None:
            raise SystemExit(f'{walking}: no joint {bone}')
        return found

    def clip(name, part):
        base = part.get('base', spec.get('base', 'rest'))
        if 'from' in part:
            t, source, hips = world_motion(part['from'], part.get('span'), part.get('speed', 1.0))
            seconds = float(t[-1])
        else:
            seconds = float(part['seconds'])
            t = np.arange(int(round(seconds * FPS)) + 1) / FPS
        frames = len(t)
        f = t / seconds
        if base == 'rest':
            at = None
        elif base == 'walk':
            at = t
        elif isinstance(base, dict) and 'walk' in base:
            at = np.full(frames, float(base['walk']))
        else:
            raise SystemExit(f'{name}: base is rest, walk or {{"walk": SECONDS}}, not {base!r}')

        def posed(n, path):
            """Node n's base rotations or translations over the clip."""
            if at is not None and (n, path) in beat:
                return sampler_values(doc, blob, beat[(n, path)], at)
            rest = nodes[n].get(path, [0, 0, 0, 1] if path == 'rotation' else [0, 0, 0])
            return np.repeat([np.array(rest, float)], frames, 0)

        turns, moves = {}, {}
        for bone, axis, degrees, cycles, phase in part.get('waves', []):
            angle = np.radians(degrees) * np.sin(2 * math.pi * (cycles * f + phase))
            turns.setdefault(node(bone), []).append(Rot.from_rotvec(np.outer(angle, AXES[axis])))
        for bone, axis, points in part.get('keys', []):
            angle = np.radians(keyed(points, f))
            turns.setdefault(node(bone), []).append(Rot.from_rotvec(np.outer(angle, AXES[axis])))
        for bone, axis, points in part.get('moves', []):
            moves.setdefault(node(bone), []).append(np.outer(keyed(points, f), AXES[axis]))

        moved = set(turns) | set(moves)
        if at is not None:
            moved |= {n for n, _ in beat}
        locals_ = {}

        def local(n):
            if n not in locals_:
                locals_[n] = Rot.from_quat(posed(n, 'rotation'))
            return locals_[n]

        def world_of(n, own):
            return world_of(parent[n], own) * own(n) if n in parent else own(n)

        if 'from' in part:
            # each matched bone's world turn away from the clip's mean, put on its base world; then back into its parent's
            mixamo = {n: node.get('name', '').removeprefix('mixamorig:') for n, node in enumerate(nodes)}
            matched = [n for n in range(len(nodes)) if mixamo[n] in source]
            damp = part.get('damp', {})
            target = {}
            for n in matched:
                track = source[mixamo[n]]
                turn = track * (mean_turn(track) if part.get('loop') else track[0]).inv()
                share = next((v for p, v in damp.items() if p in mixamo[n]), None)
                if share is not None:
                    turn = Rot.from_rotvec(turn.as_rotvec() * share)
                target[n] = turn * world_of(n, local)
            retargeted = {}
            for n in matched:
                up = target.get(parent.get(n)) if parent.get(n) in target else (world_of(parent[n], local) if n in parent else None)
                retargeted[n] = up.inv() * target[n] if up is not None else target[n]
            locals_.update(retargeted)
            moved |= set(matched)
            top = next(n for n in matched if mixamo[n] == 'Hips')
            height, n = np.zeros(3), top
            while n is not None:   # the hips' height in the base pose's first frame
                height = Rot.from_quat(posed(n, 'rotation')[0]).apply(height * nodes[n].get('scale', [1, 1, 1])) + posed(n, 'translation')[0]
                n = parent.get(n)
            scale = height[1] / hips[:, 1].mean()
            moves.setdefault(top, []).append((hips - (hips.mean(0) if part.get('loop') else hips[0])) * scale)

        worlds = {}

        def world(n):
            """Node n's world rotation in the base (or retargeted) pose over the clip."""
            if n not in worlds:
                worlds[n] = world(parent[n]) * local(n) if n in parent else local(n)
            return worlds[n]

        tracks = {}
        for n in sorted(moved):
            up = world(parent[n]) if n in parent else Rot.identity()
            rotation = local(n)
            if n in turns:
                turn = turns[n][0]
                for more in turns[n][1:]:
                    turn = more * turn
                rotation = up.inv() * turn * up * rotation
            q = rotation.as_quat()
            if part.get('loop'):
                q[-1] = q[0]
            tracks[(n, 'rotation')] = q
            if n in moves or (at is not None and (n, 'translation') in beat):
                shift = sum(moves.get(n, [np.zeros((frames, 3))]))
                tracks[(n, 'translation')] = posed(n, 'translation') + (up.inv().apply(shift) if n in parent else shift)
        return write(doc, blob, name, t, tracks, walking, 'creature_actions.py'), seconds

    return {name: clip(name, spec[name]) for name in CLIPS if name in spec}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('walking', type=Path); ap.add_argument('spec', type=Path); ap.add_argument('out', type=Path); ap.add_argument('id')
    a = ap.parse_args()
    spec = json.loads(a.spec.read_text())
    a.out.mkdir(parents=True, exist_ok=True)
    made = packs(a.walking, spec)
    for name, (data, seconds) in made.items():
        path = a.out / f'{a.id}-{name}.glb'
        path.write_bytes(data)
        print(f'{path}: {name}, {seconds:.2f} s, {len(data)} bytes')
    # The final's clips are the ones its GLB report lists (character/page.py builds ready.json's `clips` from it).
    report = a.out / f'{a.id}.glb.json'
    if report.exists():
        rep = json.loads(report.read_text())
        rep.setdefault('clips', {}).update({name: {'clip': name, 'file': f'{a.id}-{name}.glb', 'seconds': round(seconds, 3),
                                                   'bytes': len(data), 'by': 'creature_actions.py'}
                                            for name, (data, seconds) in made.items()})
        report.write_text(json.dumps(rep, indent=1) + '\n')


if __name__ == '__main__':
    main()
