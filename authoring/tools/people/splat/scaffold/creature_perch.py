#!/usr/bin/env python3
"""Make a perching flyer's floor rest, take-off and landing clip packs from its wing-beat clip pack (rusty-dagger #11353).

    creature_perch.py WALKING.glb SPEC.json OUT_DIR ID

The giant bat, the harpy and the imp fly in place in their `walking` clip (a wing beat) and, since Patch's go-ahead on
2026-12-02, land when they have rested a while with no target in sight and take off again to pursue. Their rigs carry
wings and legs, so on the floor they stand on their rest legs with their wings folded. SPEC.json says how, per creature:

    {"fold": [["shoulder_L", "z", -60], ["forewing_L", "y", 70], ...],   # turns about a world axis at a bone, degrees
     "breathe": [["chest", "x", 2]],                                    # optional waves on the folded pose
     "perch_seconds": 4, "breaths": 2,                                  # the rest's length, and its breaths in it
     "take_off_seconds": 0.8, "landing_seconds": 1.0}

A fold or breath on a left bone (`_L`, `Left`) turns its right mirror too, mirrored across the body (an axis (x, y, z)
turns as (x, -y, -z) on the other side). Writes into OUT_DIR, as clip packs on the walking pack's joints (rests, skin and
inverse binds as creature_to_glb.py writes them):
- ID-perching.glb (`perching`): the folded pose on the rest, breathing, looping.
- ID-take-off.glb (`take-off`): from the folded pose into the beat, eased in over take_off_seconds as the beat runs.
- ID-landing.glb (`landing`): from the beat into the folded pose, eased out over landing_seconds.
A world turn at a bone is put in its own frame through its parent's rest (creature_idle.py's way), so a bent chain turns the
same world way.
"""
import argparse
import json
import math
import struct
import sys
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Rot, Slerp

sys.path.insert(0, str(Path(__file__).resolve().parent))
from creature_idle import accessor, read_glb   # noqa: E402

FPS = 24
AXES = {'x': np.array([1.0, 0, 0]), 'y': np.array([0, 1.0, 0]), 'z': np.array([0, 0, 1.0])}


def mirror(name):
    if name.endswith('_L'):
        return name[:-2] + '_R'
    return name.replace('Left', 'Right') if 'Left' in name else None


def mirrored(entries):
    out = list(entries)
    for bone, axis, degrees, *rest in entries:
        other = mirror(bone)
        if other:
            # x -> -x reflects an axial vector (x, y, z) to (x, -y, -z): a turn about y or z goes the other way.
            out.append([other, axis, degrees if axis == 'x' else -degrees, *rest])
    return out


def sampler_values(doc, blob, sampler, times):
    t = accessor(doc, blob, sampler['input']).ravel()
    v = accessor(doc, blob, sampler['output'])
    step = sampler.get('interpolation', 'LINEAR') == 'STEP'
    span = float(t[-1])
    out = []
    for at in times:
        at = at % span if span > 0 else 0.0
        i = int(np.clip(np.searchsorted(t, at, side='right') - 1, 0, len(t) - 1))
        if step or i == len(t) - 1 or t[i + 1] <= t[i]:
            out.append(v[i]); continue
        f = float(np.clip((at - t[i]) / (t[i + 1] - t[i]), 0, 1))
        if v.shape[1] == 4:
            out.append(Slerp([0, 1], Rot.from_quat([v[i], v[i + 1]]))([f]).as_quat()[0])
        else:
            out.append(v[i] * (1 - f) + v[i + 1] * f)
    return np.array(out)


def ease(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def packs(walking, spec):
    doc, blob = read_glb(walking)
    if len(doc.get('skins', [])) != 1 or 'meshes' in doc or len(doc.get('animations', [])) != 1:
        raise SystemExit(f'{walking}: not a clip pack (one skin, one animation, no mesh)')
    nodes = doc['nodes']
    parent = {c: n for n, node in enumerate(nodes) for c in node.get('children', [])}
    by_name = {node.get('name'): n for n, node in enumerate(nodes)}

    def node(bone):
        found = by_name.get(bone, by_name.get(f'mixamorig:{bone}'))
        if found is None:
            raise SystemExit(f'{walking}: no joint {bone}')
        return found

    def world(n):
        r = Rot.from_quat(nodes[n].get('rotation', [0, 0, 0, 1]))
        return world(parent[n]) * r if n in parent else r

    def local_turn(n, turn):
        """A world turn at node n, put in its own frame: parent^-1 * turn * parent * rest."""
        up = world(parent[n]) if n in parent else Rot.identity()
        return up.inv() * turn * up * Rot.from_quat(nodes[n].get('rotation', [0, 0, 0, 1]))

    walk = doc['animations'][0]
    walk_seconds = max(float(accessor(doc, blob, s['input']).max()) for s in walk['samplers'])
    beat = {}
    for ch in walk['channels']:
        beat[(ch['target']['node'], ch['target']['path'])] = walk['samplers'][ch['sampler']]
    folds = {}
    for bone, axis, degrees in mirrored(spec['fold']):
        folds.setdefault(node(bone), []).append(Rot.from_rotvec(AXES[axis] * math.radians(degrees)))
    breaths = mirrored(spec.get('breathe', []))

    def perch(n, t):
        """Node n's rotation in the folded pose at times t (breathing), as quaternions."""
        turn = Rot.identity()
        for r in folds.get(n, []):
            turn = r * turn
        q = []
        for at in t:
            extra = Rot.identity()
            for bone, axis, degrees in breaths:
                if node(bone) == n:
                    extra = Rot.from_rotvec(AXES[axis] * math.radians(degrees) * math.sin(2 * math.pi * spec.get('breaths', 2) * at
                                                                                         / spec['perch_seconds'])) * extra
            q.append(local_turn(n, extra * turn).as_quat())
        return np.array(q)

    moved = sorted({n for n, _ in beat} | set(folds) | {node(b) for b, *_ in breaths})
    rest_t = {n: np.array(nodes[n].get('translation', [0, 0, 0]), float) for n in moved}

    def clip(name, seconds, weight, beat_time):
        frames = int(round(seconds * FPS)) + 1
        t = np.arange(frames) / FPS
        w = weight(t)
        tracks = {}
        for n in moved:
            folded = perch(n, t if name == 'perching' else np.zeros(frames))
            if name == 'perching':
                tracks[(n, 'rotation')] = folded
                continue
            flying = sampler_values(doc, blob, beat[(n, 'rotation')], beat_time(t)) if (n, 'rotation') in beat \
                else np.repeat([nodes[n].get('rotation', [0, 0, 0, 1])], frames, 0)
            q = np.array([Slerp([0, 1], Rot.from_quat([a, b]))([k]).as_quat()[0] for a, b, k in zip(folded, flying, w)])
            tracks[(n, 'rotation')] = q
            if (n, 'translation') in beat:
                fly_t = sampler_values(doc, blob, beat[(n, 'translation')], beat_time(t))
                tracks[(n, 'translation')] = rest_t[n] * (1 - w[:, None]) + fly_t * w[:, None]
        if name == 'perching':
            for key, q in tracks.items():
                q[-1] = q[0]
        return write(doc, blob, name, t, tracks, walking)

    return {
        'perching': clip('perching', spec['perch_seconds'], lambda t: np.zeros(len(t)), lambda t: t),
        'take-off': clip('take-off', spec['take_off_seconds'], lambda t: ease(t / spec['take_off_seconds']), lambda t: t),
        # landing runs the beat on from where its take-off would end, and folds out of it
        'landing': clip('landing', spec['landing_seconds'], lambda t: 1 - ease(t / spec['landing_seconds']), lambda t: t),
    }


def write(doc, blob, name, t, tracks, walking):
    out_blob = bytearray()
    views, accessors = [], []

    def put(array, kind, minmax=False):
        while len(out_blob) % 4:
            out_blob.append(0)
        array = np.ascontiguousarray(array, dtype=np.float32)
        raw = array.tobytes()
        views.append({'buffer': 0, 'byteOffset': len(out_blob), 'byteLength': len(raw)})
        out_blob.extend(raw)
        a = {'bufferView': len(views) - 1, 'componentType': 5126, 'count': len(array), 'type': kind}
        if minmax:
            flat = array.reshape(len(array), -1)
            a |= {'min': [float(x) for x in flat.min(0)], 'max': [float(x) for x in flat.max(0)]}
        accessors.append(a)
        return len(accessors) - 1

    skin = dict(doc['skins'][0])
    skin['inverseBindMatrices'] = put(accessor(doc, blob, skin['inverseBindMatrices']), 'MAT4')
    times = put(t, 'SCALAR', minmax=True)
    samplers, channels = [], []
    for (n, path), values in sorted(tracks.items()):
        if path == 'rotation':
            values = values.copy(); values[values[:, 3] < 0] *= -1
        samplers.append({'input': times, 'output': put(values, 'VEC4' if path == 'rotation' else 'VEC3', minmax=path == 'translation'),
                         'interpolation': 'LINEAR'})
        channels.append({'sampler': len(samplers) - 1, 'target': {'node': n, 'path': path}})
    out = {'asset': {'version': '2.0', 'generator': 'rusty-dagger creature_perch.py', 'extras': {'clip': name, 'from': Path(walking).name}},
           'scene': doc.get('scene', 0), 'scenes': doc['scenes'], 'nodes': doc['nodes'], 'skins': [skin],
           'animations': [{'name': name, 'samplers': samplers, 'channels': channels}],
           'accessors': accessors, 'bufferViews': views, 'buffers': [{'byteLength': 0}]}
    while len(out_blob) % 4:
        out_blob.append(0)
    out['buffers'][0]['byteLength'] = len(out_blob)
    text = json.dumps(out, separators=(',', ':')).encode(); text += b' ' * ((-len(text)) % 4)
    total = 12 + 8 + len(text) + 8 + len(out_blob)
    return (b'glTF' + struct.pack('<II', 2, total) + struct.pack('<I', len(text)) + b'JSON' + text
            + struct.pack('<I', len(out_blob)) + b'BIN\0' + bytes(out_blob))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('walking', type=Path); ap.add_argument('spec', type=Path); ap.add_argument('out', type=Path); ap.add_argument('id')
    a = ap.parse_args()
    spec = json.loads(a.spec.read_text())
    a.out.mkdir(parents=True, exist_ok=True)
    for name, data in packs(a.walking, spec).items():
        path = a.out / f'{a.id}-{name}.glb'
        path.write_bytes(data)
        print(f'{path}: {name}, {len(data)} bytes')


if __name__ == '__main__':
    main()
