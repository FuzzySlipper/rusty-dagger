#!/usr/bin/env python3
"""Make a quadruped creature's standing idle clip pack from its walking clip pack (rusty-dagger #11344).

    creature_idle.py WALKING.glb OUT.glb [--seconds 8]

The domestic animals (creature-202 to 208) ship only `walking`, on the anymove wolf skeleton (pelvis, spine1, spine2, chest,
neck1, neck2, head, tail1-5, the four legs). Their rig's rest is the standing clay they were baked in, within a few degrees of
their walk's mean stance, so the idle stands at rest and moves only its head and tail: it slowly looks to either side and dips
its head, and sways its tail. The legs, pelvis, spine and chest keep their rest.

Each motion is a rotation about a world axis (the GLB's: +Y up, the creature facing +Z) at a bone, turned into the bone's own
frame through its parent's rest, so a chain bent at rest still turns the same way; every wave completes whole cycles in the
clip, so it loops without a seam. OUT.glb is a clip pack as creature_to_glb.py writes one: the walking pack's joints, rests,
skin and inverse binds, and one animation named `idle` with rotation channels only. Written as ID-idle.glb beside a final's
ID.glb.json (creature_to_glb.py's report), it is also listed in that report's clips, where ready.json takes a final's clips from;
run it again after creature_to_glb.py rewrites the report.
"""
import argparse
import json
import math
import struct
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Rot

FPS = 24
# bone, world axis, degrees, cycles in the clip, phase (cycle fraction). X turns the body down/up (pitch), Y side to side (yaw).
# Nothing between the pelvis and the neck turns: the front legs hang from the chest, so a breath in the spine swung the front
# feet (Patch 2026-12-02, the camel: "should just move its head"). The legs stay at rest.
WAVES = (
    # looking: once to each side, the turn shared down the neck; the head dips a little twice as it goes
    ('neck1', 'y', 4.0, 1, 0.0), ('neck2', 'y', 5.0, 1, 0.03), ('head', 'y', 6.0, 1, 0.06),
    ('neck1', 'x', 3.0, 2, 0.25), ('head', 'x', 3.0, 2, 0.3),
    # the tail: a gentle wave down it, growing to the tip
    ('tail1', 'y', 2.0, 3, 0.0), ('tail2', 'y', 3.0, 3, -0.08), ('tail3', 'y', 4.0, 3, -0.16),
    ('tail4', 'y', 5.0, 3, -0.24), ('tail5', 'y', 6.0, 3, -0.32),
)
AXES = {'x': np.array([1.0, 0, 0]), 'y': np.array([0, 1.0, 0])}


def read_glb(path):
    raw = Path(path).read_bytes()
    jl, = struct.unpack_from('<I', raw, 12)
    doc = json.loads(raw[20:20 + jl])
    return doc, raw[20 + jl + 8:]


def accessor(doc, blob, i):
    a = doc['accessors'][i]; v = doc['bufferViews'][a['bufferView']]
    width = {'SCALAR': 1, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}[a['type']]
    start = v.get('byteOffset', 0) + a.get('byteOffset', 0)
    return np.frombuffer(blob[start:start + a['count'] * width * 4], dtype=np.float32).reshape(a['count'], width)


def idle_pack(walking, seconds):
    doc, blob = read_glb(walking)
    if len(doc.get('skins', [])) != 1 or 'meshes' in doc:
        raise SystemExit(f'{walking}: not a clip pack (one skin, no mesh)')
    nodes = doc['nodes']
    parent = {c: n for n, node in enumerate(nodes) for c in node.get('children', [])}
    by_name = {node.get('name'): n for n, node in enumerate(nodes)}

    def world(n):
        r = Rot.from_quat(nodes[n].get('rotation', [0, 0, 0, 1]))
        return world(parent[n]) * r if n in parent else r

    frames = int(round(seconds * FPS)) + 1
    t = np.arange(frames, dtype=np.float32) / FPS
    turns = {}
    for bone, axis, degrees, cycles, phase in WAVES:
        if bone not in by_name:
            raise SystemExit(f'{walking}: no joint {bone}; this makes idles for the anymove quadruped rig')
        angle = np.radians(degrees) * np.sin(2 * math.pi * (cycles * t / seconds + phase))
        turns.setdefault(bone, []).append(Rot.from_rotvec(np.outer(angle, AXES[axis])))
    out_blob = bytearray()
    views, accessors = [], []

    def put(array, kind, minmax=False):
        while len(out_blob) % 4:
            out_blob.append(0)
        raw = np.ascontiguousarray(array, dtype=np.float32).tobytes()
        views.append({'buffer': 0, 'byteOffset': len(out_blob), 'byteLength': len(raw)})
        out_blob.extend(raw)
        a = {'bufferView': len(views) - 1, 'componentType': 5126, 'count': len(array), 'type': kind}
        if minmax:
            a |= {'min': [float(array.min())], 'max': [float(array.max())]}
        accessors.append(a)
        return len(accessors) - 1

    skin = dict(doc['skins'][0])
    skin['inverseBindMatrices'] = put(accessor(doc, blob, skin['inverseBindMatrices']), 'MAT4')
    times = put(t, 'SCALAR', minmax=True)
    samplers, channels = [], []
    for bone, rotations in turns.items():
        n = by_name[bone]
        rest = Rot.from_quat(nodes[n].get('rotation', [0, 0, 0, 1]))
        up = world(parent[n]) if n in parent else Rot.identity()
        turn = rotations[0]
        for more in rotations[1:]:
            turn = more * turn
        # a world turn at the bone, in its own frame: parent^-1 * turn * parent * rest
        local = (up.inv() * turn * up * rest).as_quat()
        local[local[:, 3] < 0] *= -1
        local[-1] = local[0]
        samplers.append({'input': times, 'output': put(local, 'VEC4'), 'interpolation': 'LINEAR'})
        channels.append({'sampler': len(samplers) - 1, 'target': {'node': n, 'path': 'rotation'}})
    out = {'asset': {'version': '2.0', 'generator': 'rusty-dagger creature_idle.py', 'extras': {'clip': 'idle', 'from': Path(walking).name}},
           'scene': doc.get('scene', 0), 'scenes': doc['scenes'], 'nodes': nodes, 'skins': [skin],
           'animations': [{'name': 'idle', 'samplers': samplers, 'channels': channels}],
           'accessors': accessors, 'bufferViews': views, 'buffers': [{'byteLength': len(out_blob)}]}
    while len(out_blob) % 4:
        out_blob.append(0)
    out['buffers'][0]['byteLength'] = len(out_blob)
    text = json.dumps(out, separators=(',', ':')).encode(); text += b' ' * ((-len(text)) % 4)
    total = 12 + 8 + len(text) + 8 + len(out_blob)
    return (b'glTF' + struct.pack('<II', 2, total) + struct.pack('<I', len(text)) + b'JSON' + text
            + struct.pack('<I', len(out_blob)) + b'BIN\0' + bytes(out_blob)), len(channels)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('walking', type=Path); ap.add_argument('out', type=Path)
    ap.add_argument('--seconds', type=float, default=8.0, help='clip length; every wave completes whole cycles in it')
    a = ap.parse_args()
    data, channels = idle_pack(a.walking, a.seconds)
    a.out.parent.mkdir(parents=True, exist_ok=True)
    a.out.write_bytes(data)
    report = a.out.with_name(a.out.name.removesuffix('-idle.glb') + '.glb.json')
    if a.out.name.endswith('-idle.glb') and report.exists():
        rep = json.loads(report.read_text())
        rep.setdefault('clips', {})['idle'] = {'clip': 'idle', 'file': a.out.name, 'seconds': a.seconds, 'bytes': len(data), 'by': 'creature_idle.py'}
        report.write_text(json.dumps(rep, indent=1) + '\n')
    print(f'{a.out}: idle, {a.seconds:g} s, {channels} joints turned, {len(data)} bytes')


if __name__ == '__main__':
    main()
