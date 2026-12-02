#!/usr/bin/env python3
"""Make a hovering clip pack for a flyer on the Mixamo bones from its walking clip pack (rusty-dagger #11348).

    creature_hover.py WALKING.glb OUT.glb [--bob 0.04] [--calm 0.5]

The Imp (creature-001) flies in the rules but its rig is the 65 Mixamo bones with no wing joints, and its one clip walks, so
hovering in it reads as walking in place (Patch, 2026-12-02). Until it has wing bones and a wing beat (rusty-dagger #11353),
it hovers in this: the legs hang still, each joint held at its mean pose over the walk; the arms keep the walk's swing, eased
toward their mean by CALM; and the hips bob BOB metres up and down about once a second, a whole number of times in the clip,
so it loops without a seam. Everything else plays as the walk does.

OUT.glb is a clip pack as creature_to_glb.py writes one: the walking pack's joints, rests, skin and inverse binds, its
animation renamed `hovering` with these channels' outputs replaced.
"""
import argparse
import json
import math
import struct
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Rot

LEGS = ('UpLeg', 'Leg', 'Foot', 'ToeBase', 'Toe_End')
ARMS = ('Shoulder', 'Arm', 'ForeArm', 'Hand')


def bone(name):
    return name.split(':', 1)[-1]


def mean_rotation(quats):
    return Rot.from_quat(quats).mean().as_quat()


def hover_pack(walking, bob, calm):
    raw = Path(walking).read_bytes()
    jl, = struct.unpack_from('<I', raw, 12)
    doc = json.loads(raw[20:20 + jl])
    blob = bytearray(raw[20 + jl + 8:])
    if len(doc.get('skins', [])) != 1 or 'meshes' in doc or len(doc.get('animations', [])) != 1:
        raise SystemExit(f'{walking}: not a clip pack (one skin, one animation, no mesh)')
    animation = doc['animations'][0]
    animation['name'] = 'hovering'

    def view(index):
        a = doc['accessors'][index]; v = doc['bufferViews'][a['bufferView']]
        width = {'SCALAR': 1, 'VEC3': 3, 'VEC4': 4}[a['type']]
        if a['componentType'] != 5126 or v.get('byteStride') not in (None, 4 * width):
            raise SystemExit(f'{walking}: accessor {index} is not packed floats')
        start = v.get('byteOffset', 0) + a.get('byteOffset', 0)
        return start, np.frombuffer(bytes(blob[start:start + a['count'] * width * 4]), np.float32).reshape(a['count'], width)

    def write(index, values):
        start, _ = view(index)
        values = np.ascontiguousarray(values, np.float32)
        blob[start:start + values.nbytes] = values.tobytes()
        a = doc['accessors'][index]
        a['min'], a['max'] = [float(x) for x in values.min(0)], [float(x) for x in values.max(0)]

    outputs = [animation['samplers'][c['sampler']]['output'] for c in animation['channels']]
    if len(set(outputs)) != len(outputs):
        raise SystemExit(f'{walking}: channels share outputs, so one cannot change alone')
    found = set()
    for channel in animation['channels']:
        name = bone(doc['nodes'][channel['target']['node']].get('name', ''))
        path = channel['target']['path']
        sampler = animation['samplers'][channel['sampler']]
        _, times = view(sampler['input'])
        _, values = view(sampler['output'])
        if path == 'rotation' and any(name in (f'Left{p}', f'Right{p}') for p in LEGS):
            write(sampler['output'], np.repeat(mean_rotation(values)[None], len(values), 0)); found.add('legs')
        elif path == 'rotation' and any(name in (f'Left{p}', f'Right{p}') for p in ARMS) and len(values) > 2:
            mean = Rot.from_quat(mean_rotation(values))
            eased = [(mean * Rot.from_rotvec((mean.inv() * Rot.from_quat(q)).as_rotvec() * (1 - calm))).as_quat() for q in values]
            write(sampler['output'], np.array(eased)); found.add('arms')
        elif path == 'translation' and name == 'Hips':
            seconds = float(times.max())
            cycles = max(1, round(seconds))
            held = np.repeat(values.mean(0)[None], len(values), 0)
            held[:, 1] += bob * np.sin(2 * math.pi * cycles * times.ravel() / seconds)
            sampler['interpolation'] = 'LINEAR'
            write(sampler['output'], held); found.add('hips')
    if found != {'legs', 'arms', 'hips'}:
        raise SystemExit(f'{walking}: found only {sorted(found)} of the Mixamo legs, arms and hips to hover with')
    text = json.dumps(doc, separators=(',', ':')).encode(); text += b' ' * (-len(text) % 4)
    blob += b'\0' * (-len(blob) % 4)
    return (b'glTF' + struct.pack('<II', 2, 12 + 8 + len(text) + 8 + len(blob)) + struct.pack('<I', len(text)) + b'JSON' + text
            + struct.pack('<I', len(blob)) + b'BIN\0' + bytes(blob))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('walking', type=Path); ap.add_argument('out', type=Path)
    ap.add_argument('--bob', type=float, default=0.04, help='metres the hips rise and fall')
    ap.add_argument('--calm', type=float, default=0.5, help='how far the arms ease toward their mean pose, 0 to 1')
    a = ap.parse_args()
    data = hover_pack(a.walking, a.bob, a.calm)
    tmp = a.out.with_name(a.out.name + '.part'); tmp.write_bytes(data); tmp.replace(a.out)
    print(f'{a.out}: {len(data)} bytes, hovering')


if __name__ == '__main__':
    main()
