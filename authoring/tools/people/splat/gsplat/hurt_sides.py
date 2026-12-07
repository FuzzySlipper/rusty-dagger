#!/usr/bin/env python3
"""hurt_sides: a splat enemy's hurt clips by the side a blow came from (rusty-dagger #11475), as clip pack GLBs.

  python3 -I hurt_sides.py sides CLIP.glb OUT_DIR [--prefix hurt]
  python3 -I hurt_sides.py flinch BASE.glb OUT_DIR [--prefix hurt]
  python3 -I hurt_sides.py art

`sides` writes PREFIX-front, -front-left, -front-right, -back, -back-left and -back-right from CLIP.glb's one clip, taken
as a blow from the front: each is that clip turned about the upright through its top joint's first place, to the side
the blow came from (a sixth of the way round, its left +X of its +Z facing), so a hurt clip made on any rig reacts from
every side. Every joint's motion since the first frame turns, its first pose kept, so it starts from where the clip did;
a joint that stands below the top joint (a leg) keeps its own motion under it, so a knee never bends the wrong way.

`flinch` keys the six sides' blows, and PREFIX-head (a blow to the face), over BASE's one clip, a Mixamo-boned rest (the
crowd's combat idle), so each starts and ends in that rest: the trunk snaps away from the blow and the head after it, the
arms lag toward it, the knees give forward and the hips drop and give away from it, then all ease back to the rest; the
head's snaps the head and neck back over a lighter trunk. Their timing is for a crowd playing hurt clips 1.7 times fast
(EnemySplatCrowd).

`art` states them in the art pack: the shared clips' hurt sides and head flinched over its combat idle, fitted to every
character that plays the shared clips (splat_glb_clip_fit.py, by the leg ratio as its hurt clip is), and each own-rig
creature's hurt clip turned to its sides, all written to local/build/animations/splat-enemies, then packs animations.rpak
(splat-people.py). Commit the payload and publish the container with `scripts/data-sync.sh ship animations.rpak`.

All but `art` write the clip under its name in a copy of the input GLB (its nodes, skin and mesh as they were), keyed at 30
frames a second on every joint the input keyed, linear, translations only where the input moved them.
"""
import argparse
import hashlib
import importlib.util
import json
import subprocess
import struct
import sys
import tempfile
from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Rot

FPS = 30
ROOT = Path(__file__).resolve().parents[5]
FIT = Path(__file__).with_name('splat_glb_clip_fit.py')
# The side a blow came from, by how far round from the front toward the left (+X) it is, in degrees.
SIDES = {'front': 0, 'front-left': 60, 'front-right': -60, 'back': 180, 'back-left': 120, 'back-right': -120}


def read_glb(path):
    data = Path(path).read_bytes()
    n = struct.unpack_from('<I', data, 12)[0]
    doc = json.loads(data[20:20 + n])
    binary = data[20 + n + 8:] if len(data) > 20 + n else b''
    return doc, bytearray(binary)


def write_glb(path, doc, binary):
    text = json.dumps(doc, separators=(',', ':')).encode()
    text += b' ' * (-len(text) % 4)
    binary = bytes(binary) + b'\0' * (-len(binary) % 4)
    body = struct.pack('<I', len(text)) + b'JSON' + text + struct.pack('<I', len(binary)) + b'BIN\0' + binary
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    Path(path).write_bytes(b'glTF' + struct.pack('<II', 2, 12 + len(body)) + body)


def accessor(doc, binary, index):
    a = doc['accessors'][index]
    view = doc['bufferViews'][a['bufferView']]
    width = {'SCALAR': 1, 'VEC3': 3, 'VEC4': 4}[a['type']]
    if a['componentType'] != 5126 or view.get('byteStride') not in (None, 4 * width):
        raise SystemExit(f'accessor {index} is not packed floats')
    start = view.get('byteOffset', 0) + a.get('byteOffset', 0)
    return np.frombuffer(bytes(binary[start:start + 4 * width * a['count']]), np.float32).reshape(a['count'], width).astype(np.float64)


class Rig:
    """A GLB's node tree: each node's rest TRS and parent, and its clips' tracks by node and path."""

    def __init__(self, path):
        self.path = Path(path)
        self.doc, self.binary = read_glb(path)
        self.nodes = self.doc['nodes']
        self.parent = {c: i for i, n in enumerate(self.nodes) for c in n.get('children', [])}
        self.names = {n.get('name'): i for i, n in enumerate(self.nodes)}
        # Parents before children.
        self.order = sorted(range(len(self.nodes)), key=self.depth)

    def depth(self, node):
        d = 0
        while node in self.parent:
            node = self.parent[node]
            d += 1
        return d

    def clip(self, name=None):
        animations = self.doc.get('animations', [])
        animation = animations[0] if name is None and len(animations) == 1 else next((a for a in animations if a.get('name') == name), None)
        if animation is None:
            raise SystemExit(f'{self.path} has no clip {name}' if name else f'{self.path} carries {len(animations)} clips, not one')
        tracks = {}
        for channel in animation['channels']:
            sampler = animation['samplers'][channel['sampler']]
            tracks[(channel['target']['node'], channel['target']['path'])] = (
                accessor(self.doc, self.binary, sampler['input'])[:, 0], accessor(self.doc, self.binary, sampler['output']),
                sampler.get('interpolation', 'LINEAR'))
        return tracks

    def rest(self, node):
        n = self.nodes[node]
        return np.array(n.get('translation', [0, 0, 0]), float), np.array(n.get('rotation', [0, 0, 0, 1]), float), np.array(n.get('scale', [1, 1, 1]), float)

    def local(self, tracks, t):
        """Each node's local (translation, quaternion, scale) at time t."""
        out = []
        for node in range(len(self.nodes)):
            trs = list(self.rest(node))
            for k, path in enumerate(('translation', 'rotation', 'scale')):
                if (node, path) in tracks:
                    trs[k] = sample(tracks[(node, path)], t)
            out.append(trs)
        return out

    def world(self, local):
        """Each node's world matrix from its local TRS."""
        world = [None] * len(self.nodes)
        for node in self.order:
            m = matrix(*local[node])
            world[node] = world[self.parent[node]] @ m if node in self.parent else m
        return world


def sample(track, t):
    times, values, interpolation = track
    if len(times) == 1 or t <= times[0]:
        return values[0]
    if t >= times[-1]:
        return values[-1]
    i = int(np.searchsorted(times, t, side='right') - 1)
    if interpolation == 'STEP':
        return values[i]
    f = (t - times[i]) / (times[i + 1] - times[i])
    if values.shape[1] == 4:
        a, b = values[i], values[i + 1] * (1 if values[i] @ values[i + 1] >= 0 else -1)
        q = (1 - f) * a + f * b
        return q / np.linalg.norm(q)
    return (1 - f) * values[i] + f * values[i + 1]


def matrix(t, q, s):
    m = np.eye(4)
    m[:3, :3] = Rot.from_quat(q).as_matrix() * s
    m[:3, 3] = t
    return m


def times_of(tracks, slow=1.0):
    length = max(track[0][-1] for track in tracks.values())
    count = max(2, int(round(length * FPS)) + 1)
    return np.linspace(0, length, count), np.linspace(0, length * slow, count)


def write_clip(rig, name, keyed, out):
    """Writes OUT: RIG's GLB with one clip, NAME, from keyed {(node, path): (times, values)}."""
    doc, binary = json.loads(json.dumps(rig.doc)), bytearray(rig.binary)
    binary += b'\0' * (-len(binary) % 4)
    animation = {'name': name, 'channels': [], 'samplers': []}

    def add(values, kind, minmax=False):
        data = np.ascontiguousarray(values, np.float32)
        offset = len(binary)
        binary.extend(data.tobytes())
        doc['bufferViews'].append({'buffer': 0, 'byteOffset': offset, 'byteLength': data.nbytes})
        acc = {'bufferView': len(doc['bufferViews']) - 1, 'componentType': 5126, 'count': len(data), 'type': kind}
        if minmax:
            acc['min'] = [float(v) for v in data.reshape(len(data), -1).min(0)]
            acc['max'] = [float(v) for v in data.reshape(len(data), -1).max(0)]
        doc['accessors'].append(acc)
        return len(doc['accessors']) - 1

    shared_times = {}
    for (node, path), (times, values) in sorted(keyed.items()):
        key = tuple(np.round(times, 6))
        if key not in shared_times:
            shared_times[key] = add(times, 'SCALAR', minmax=True)
        animation['samplers'].append({'input': shared_times[key], 'output': add(values, 'VEC4' if path == 'rotation' else 'VEC3'), 'interpolation': 'LINEAR'})
        animation['channels'].append({'sampler': len(animation['samplers']) - 1, 'target': {'node': node, 'path': path}})
    doc['animations'] = [animation]
    doc['buffers'][0]['byteLength'] = len(binary)
    write_glb(out, doc, binary)


def to_local(rig, world, node):
    """A node's local (translation, quaternion) under its parent's world matrix."""
    parent = world[rig.parent[node]] if node in rig.parent else np.eye(4)
    m = np.linalg.inv(parent) @ world[node]
    _, _, s = rig.rest(node)
    return m[:3, 3], Rot.from_matrix(m[:3, :3] / s).as_quat()


def continuous(values):
    """Quaternions kept on one hemisphere frame to frame, so linear keys don't turn the long way round."""
    if values.shape[1] != 4:
        return values
    out = values.copy()
    for i in range(1, len(out)):
        if out[i] @ out[i - 1] < 0:
            out[i] = -out[i]
    return out


def sides(args):
    rig = Rig(args.clip)
    tracks = rig.clip()
    times, _ = times_of(tracks)
    animated = sorted({node for node, _ in tracks})
    moved = {node for node, path in tracks if path == 'translation'
             and np.ptp(tracks[(node, path)][1], axis=0).max() > 1e-6}
    frames = [rig.world(rig.local(tracks, t)) for t in times]
    skin = rig.doc['skins'][0]['joints'] if rig.doc.get('skins') else animated
    top = min(skin, key=rig.depth)
    pivot = frames[0][top][:3, 3].copy()
    pivot[1] = 0
    first = frames[0]
    # A joint first standing below the top joint, and all it carries, keeps its own motion under its parent.
    legs = set()
    for node in rig.order:
        if node != top and (rig.parent.get(node) in legs or (node in skin and rig.depth(node) > rig.depth(top)
                                                           and first[node][1, 3] < first[top][1, 3] - 1e-3)):
            legs.add(node)
    for side, degrees in SIDES.items():
        turn = np.eye(4)
        turn[:3, :3] = Rot.from_euler('y', degrees, degrees=True).as_matrix()
        around = np.eye(4)
        around[:3, 3] = pivot
        aim = around @ turn @ np.linalg.inv(around)
        keyed = {}
        for t, world in zip(times, frames):
            turned = [None] * len(rig.nodes)
            local = rig.local(tracks, t)
            for node in rig.order:
                if node in legs:
                    turned[node] = turned[rig.parent[node]] @ matrix(*local[node])
                    continue
                # Every other node's motion since the first frame, turned to the side; one the clip never moves stays put.
                turned[node] = aim @ world[node] @ np.linalg.inv(first[node]) @ np.linalg.inv(aim) @ first[node]
            for node in animated:
                translation, rotation = to_local(rig, turned, node)
                keyed.setdefault((node, 'rotation'), (times, []))[1].append(rotation)
                if node in moved:
                    keyed.setdefault((node, 'translation'), (times, []))[1].append(translation)
        name = f'{args.prefix}-{side}'
        write_clip(rig, name, {k: (t, continuous(np.array(v))) for k, (t, v) in keyed.items()}, Path(args.out_dir) / f'{name}.glb')


# Each joint a flinch turns, by how far (degrees) at the peak of its envelope, about the level axis that tips a body's top
# away from the blow (-X for one at the front): a positive turn tips an upright joint's top away and a hanging one's end
# toward the blow, so the trunk and head go away and the arms lag toward it. The legs turn about -X whatever the side, so
# the thighs, shins and feet bend the knees forward over flat feet.
TRUNK, HEAD, LIMBS = 'trunk', 'head', 'limbs'
LEGS = ('LeftUpLeg', 'RightUpLeg', 'LeftLeg', 'RightLeg', 'LeftFoot', 'RightFoot')
FLINCH = {
    'body': {'Hips': (4, TRUNK), 'Spine': (6, TRUNK), 'Spine1': (6, TRUNK), 'Spine2': (5, TRUNK), 'Neck': (6, HEAD), 'Head': (10, HEAD),
             'LeftArm': (14, LIMBS), 'RightArm': (14, LIMBS), 'LeftForeArm': (10, LIMBS), 'RightForeArm': (10, LIMBS),
             'LeftUpLeg': (12, TRUNK), 'RightUpLeg': (12, TRUNK), 'LeftLeg': (-22, TRUNK), 'RightLeg': (-22, TRUNK),
             'LeftFoot': (10, TRUNK), 'RightFoot': (10, TRUNK)},
    'head': {'Spine1': (3, TRUNK), 'Spine2': (4, TRUNK), 'Neck': (12, HEAD), 'Head': (26, HEAD),
             'LeftArm': (8, LIMBS), 'RightArm': (8, LIMBS), 'LeftUpLeg': (5, TRUNK), 'RightUpLeg': (5, TRUNK),
             'LeftLeg': (-9, TRUNK), 'RightLeg': (-9, TRUNK), 'LeftFoot': (4, TRUNK), 'RightFoot': (4, TRUNK)},
}
# The hips' give at the peak, in the rest's metres: away from the blow and down, body and head blows.
GIVE = {'body': (-.06, -.03), 'head': (-.025, -.02)}
# Each envelope's lag and rise, in seconds of play at the crowd's pace: the trunk takes the blow first, the head and arms after it.
ENVELOPES = {TRUNK: (0.0, .07), HEAD: (.025, .09), LIMBS: (.04, .1)}
# How long a flinch lasts at play, and the stretch from play to the clip's own time (the crowd plays hurt clips 1.7 times fast).
PLAY_SECONDS, SLOW = .62, 1.7


def envelope(t, lag, rise):
    """A blow's shape from 0: up to 1 at lag + rise, then back toward 0, damped, and to 0 by the flinch's end."""
    x = max(0.0, t - lag) / rise
    shape = x * np.exp(1 - x)
    fade = np.clip((PLAY_SECONDS - t) / .15, 0, 1)
    return shape * fade * fade * (3 - 2 * fade)


def flinch(args):
    rig = Rig(args.base)
    for side, degrees in SIDES.items():
        flinch_clip(rig, 'body', degrees, Path(args.out_dir) / f'{args.prefix}-{side}.glb', f'{args.prefix}-{side}')
    flinch_clip(rig, 'head', 0, Path(args.out_dir) / f'{args.prefix}-head.glb', f'{args.prefix}-head')


def flinch_clip(rig, kind, degrees, out, name):
    """One flinch of KIND (body or head) from a blow DEGREES round from the front toward the left, written to OUT as NAME."""
    tracks = rig.clip()
    length = max(track[0][-1] for track in tracks.values())
    turns = {rig.names[f'mixamorig:{joint}']: (value, joint in LEGS) for joint, value in FLINCH[kind].items()}
    hips = rig.names['mixamorig:Hips']
    toward = np.array([np.sin(np.radians(degrees)), 0, np.cos(np.radians(degrees))])
    tip = np.cross([0, 1, 0], -toward)
    animated = sorted({node for node, _ in tracks} | set(turns))
    count = int(round(PLAY_SECONDS * FPS)) + 1
    plays = np.linspace(0, PLAY_SECONDS, count)
    keyed = {}
    for play in plays:
        local = rig.local(tracks, min(play * SLOW, length))
        world = [None] * len(rig.nodes)
        for node in rig.order:
            world[node] = world[rig.parent[node]] @ matrix(*local[node]) if node in rig.parent else matrix(*local[node])
            if node in turns:
                (degrees_at, shape), leg = turns[node]
                angle = np.radians(degrees_at) * envelope(play, *ENVELOPES[shape])
                axis = np.array([-1.0, 0, 0]) if leg else tip
                world[node][:3, :3] = Rot.from_rotvec(axis * angle).as_matrix() @ world[node][:3, :3]
            if node == hips:
                away, down = GIVE[kind]
                world[node][:3, 3] += (toward * away + np.array([0, down, 0])) * envelope(play, *ENVELOPES[TRUNK])
        for node in animated:
            translation, rotation = to_local(rig, world, node)
            keyed.setdefault((node, 'rotation'), (plays * SLOW, []))[1].append(rotation)
            if node == hips:
                keyed.setdefault((node, 'translation'), (plays * SLOW, []))[1].append(translation)
    write_clip(rig, name, {k: (t, continuous(np.array(v))) for k, (t, v) in keyed.items()}, out)


def art(args):
    spec = importlib.util.spec_from_file_location('splat_people', ROOT / 'authoring/tools/people/splat-people.py')
    people = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(people)
    payload_path = people.PACK / 'payload.json'
    payload = json.loads(payload_path.read_text())
    section = payload['artReplacements']['splatEnemies']
    folder = people.ANIMATIONS / 'splat-enemies'
    flinch(argparse.Namespace(base=held(people, section['clips']['combat-idle']), out_dir=folder, prefix='hurt'))
    names = [f'hurt-{side}' for side in SIDES] + ['hurt-head']
    for name in names:
        section['clips'][name] = people.entry(folder / f'{name}.glb', people.ANIMATIONS)
    for cid, character in section['characters'].items():
        if character.get('fits'):
            body = people.MEDIA.parent / 'splat-enemies' / f'{cid}.glb'
            specs = [f'{name}={folder / f"{name}.glb"}:leg' for name in names]
            with tempfile.TemporaryDirectory() as scratch:
                out = Path(scratch) / 'fit.json'
                run = subprocess.run(['python3', '-I', str(FIT), str(body), str(out), *specs], capture_output=True, text=True)
                if run.returncode or not out.exists():
                    raise SystemExit(f'{cid}: the hurt fit failed\n{run.stderr[-1500:]}')
                fits = json.loads(out.read_text())['clips']
            character['fits'] |= {name: {'k': fits[name]['k'], 'A': fits[name]['A']} for name in names}
        elif 'hurt' in character.get('clips', {}):
            sides(argparse.Namespace(clip=held(people, character['clips']['hurt']), out_dir=folder / cid, prefix='hurt'))
            character['clips'] |= {f'hurt-{side}': people.entry(folder / cid / f'hurt-{side}.glb', people.ANIMATIONS) for side in SIDES}
        print(f'{cid}: {"fitted" if character.get("fits") else "own sides" if "hurt" in character.get("clips", {}) else "no hurt clip"}')
    people.pack_animations(payload)
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')
    print(f'stated the hurt sides and packed {people.CONTAINER.relative_to(ROOT)}; publish it with scripts/data-sync.sh ship animations.rpak')


def held(people, entry):
    """The clip the payload states, from local/build/animations or else the container it was packed into, checked by its digest."""
    file = people.ANIMATIONS / entry['path']
    if not file.exists() or hashlib.sha256(file.read_bytes()).hexdigest() != entry['sha256']:
        data = people.CONTAINER.read_bytes()
        found = next((e for e in json.loads(data[data.rindex(b'{"entries"'):])['entries'] if e['path'] == entry['path']), None)
        clip = data[found['offset']:found['offset'] + found['byteLength']] if found else b''
        if hashlib.sha256(clip).hexdigest() != entry['sha256']:
            raise SystemExit(f'neither {file} nor {people.CONTAINER.name} holds {entry["path"]} as the payload states it')
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(clip)
    return file


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = parser.add_subparsers(dest='command', required=True)
    s = sub.add_parser('sides')
    s.add_argument('clip')
    s.add_argument('out_dir')
    s.add_argument('--prefix', default='hurt')
    f = sub.add_parser('flinch')
    f.add_argument('base')
    f.add_argument('out_dir')
    f.add_argument('--prefix', default='hurt')
    sub.add_parser('art')
    args = parser.parse_args()
    {'sides': sides, 'flinch': flinch, 'art': art}[args.command](args)


if __name__ == '__main__':
    sys.exit(main())
