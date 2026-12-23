#!/usr/bin/env python3
"""splat_hit_body: the boxes a skinned splat character is hit by, one per bone that carries its body.

Reads an Engine skinned-splat GLB (POSITION, _COLOR, JOINTS_0, WEIGHTS_0 and its skin) and gives each joint the splats it
moves most, the faint ones and its strays left out. A joint carrying enough of them gets a box fitted to them in its own
bind frame: turned to their main axes, spanning most of them along each, so a wing is a thin plate and a leg a long bar.
The game places each box on its joint as the character is posed, so a strike meets the body where it is drawn. Boxes are
in the joint's frame and the GLB's units (centre, rotation as x y z w, half extents); the game scales them with the joint.
A body whose base mesh leads (a final of splat-finals.py: cards over a skinned mesh) is measured by points spread evenly over
that mesh instead, and the joints that only shape the flesh there (HELPERS) give what they move to the joint they hang from.
The room the boxes take in the bind pose, at the size a character is drawn, measures the gameplay body its actor template
authors ("body": half width, half depth, height, in metres); the template is that body's one home, not the art.

    splat_hit_body.py GLB            print the boxes as JSON
    splat_hit_body.py --payload      state every splat enemy's and townsperson's hitBody in the art pack's payload, from its
                                     gaussians body, or its hybrid where that is its one body (a hybrid body is its splats on the same rig, so it is hit by the same boxes)
    splat_hit_body.py --bodies       print each bound mobile's body as drawn, to author or check its template's body

splat-enemies.py and splat-people.py state a character's hitBody as they write it; --payload refits them all after this
fit changes.
"""
import json
import re
import struct
import sys
from pathlib import Path

import numpy as np

# A splat fainter than this does not stand for the body (haze and edge fringe).
MIN_OPACITY = 0.25
# A joint carries part of the body when it moves at least this many splats, and this share of them.
MIN_SPLATS = 40
MIN_SHARE = 0.004
# How much of a joint's splats its box spans along each of its axes: the far fringe stays out.
SPAN = (4.0, 96.0)
# No box is thinner than this many units each side of its middle: a wing membrane is still something to strike.
MIN_HALF = 0.015
# A joint's box parts in two where the two masses' boxes fill at most this share of it, at most this many times over.
FILL = 0.55
MAX_SPLITS = 3
# A splat farther from the middle of its joint's splats than this many times the spread of most of them is a stray.
STRAY = 2.0

# Points spread over a base mesh to measure it by.
SURFACE = 20000
# The Parahuman joints that shape the flesh about a bone rather than carry a part of the body: correctives, twists, fingers, eyes.
HELPERS = re.compile(r'h_|eye|breast_|.*_twist_|(index|middle|ring|pinky|thumb)_', re.IGNORECASE)

COMPONENTS = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
WIDTH = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}


def read_glb(path):
    data = Path(path).read_bytes()
    length = struct.unpack_from('<I', data, 12)[0]
    gltf = json.loads(data[20:20 + length])
    binary = data[20 + length + 8:]

    def accessor(index):
        acc = gltf['accessors'][index]
        view = gltf['bufferViews'][acc['bufferView']]
        dtype = COMPONENTS[acc['componentType']]
        width = WIDTH[acc['type']]
        start = view.get('byteOffset', 0) + acc.get('byteOffset', 0)
        stride = view.get('byteStride', 0)
        item = np.dtype(dtype).itemsize * width
        if stride and stride != item:
            rows = np.frombuffer(binary, np.uint8, acc['count'] * stride, start).reshape(acc['count'], stride)[:, :item]
            values = np.frombuffer(rows.tobytes(), dtype).reshape(acc['count'], width)
        else:
            values = np.frombuffer(binary, dtype, acc['count'] * width, start).reshape(acc['count'], width)
        if acc.get('normalized'):
            values = values.astype(np.float64) / np.iinfo(dtype).max
        return values.astype(np.float64) if dtype == np.float32 else values

    return gltf, accessor


def rounded(values):
    return [round(float(value), 4) for value in values]


def quaternion(matrix):
    """The rotation (x, y, z, w) whose matrix has these columns."""
    m = matrix
    trace = m[0, 0] + m[1, 1] + m[2, 2]
    if trace > 0:
        s = np.sqrt(trace + 1) * 2
        q = [(m[2, 1] - m[1, 2]) / s, (m[0, 2] - m[2, 0]) / s, (m[1, 0] - m[0, 1]) / s, s / 4]
    elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
        s = np.sqrt(1 + m[0, 0] - m[1, 1] - m[2, 2]) * 2
        q = [s / 4, (m[0, 1] + m[1, 0]) / s, (m[0, 2] + m[2, 0]) / s, (m[2, 1] - m[1, 2]) / s]
    elif m[1, 1] > m[2, 2]:
        s = np.sqrt(1 + m[1, 1] - m[0, 0] - m[2, 2]) * 2
        q = [(m[0, 1] + m[1, 0]) / s, s / 4, (m[1, 2] + m[2, 1]) / s, (m[0, 2] - m[2, 0]) / s]
    else:
        s = np.sqrt(1 + m[2, 2] - m[0, 0] - m[1, 1]) * 2
        q = [(m[0, 2] + m[2, 0]) / s, (m[1, 2] + m[2, 1]) / s, s / 4, (m[1, 0] - m[0, 1]) / s]
    q = np.array(q)
    return q / np.linalg.norm(q) * (1 if q[3] >= 0 else -1)


def box(points):
    """The box turned to the points' main axes that spans most of them along each, and its volume."""
    mean = points.mean(axis=0)
    _, _, axes = np.linalg.svd(points - mean, full_matrices=False)
    if np.linalg.det(axes) < 0:
        axes[2] = -axes[2]
    spans = (points - mean) @ axes.T
    low, high = np.percentile(spans, SPAN, axis=0)
    half = np.maximum((high - low) / 2, MIN_HALF)
    centre = mean + ((low + high) / 2) @ axes
    return {'centre': rounded(centre), 'rotation': rounded(quaternion(axes.T)), 'half': rounded(half)}, float(np.prod(half))


def split(points, needed, depth=0):
    """
    The boxes a joint's splats are hit by: one, or, where they stand in two masses one box would hold much empty air
    around (a T of torso and arms, an L of neck and back), the boxes of each mass in turn.
    """
    whole, volume = box(points)
    if depth == MAX_SPLITS or len(points) < 2 * needed:
        return [whole]
    sides = two_masses(points)
    if min(len(side) for side in sides) < needed or sum(box(side)[1] for side in sides) > FILL * volume:
        return [whole]
    return [part for side in sides for part in split(side, needed, depth + 1)]


def two_masses(points):
    """The points parted into two masses (k-means from the two ends of their main axis)."""
    mean = points.mean(axis=0)
    _, _, axes = np.linalg.svd(points - mean, full_matrices=False)
    along = (points - mean) @ axes[0]
    centres = np.array([points[np.argmin(along)], points[np.argmax(along)]])
    for _ in range(12):
        nearer = np.linalg.norm(points[:, None] - centres[None], axis=2).argmin(axis=1)
        if nearer.min() == nearer.max():
            break
        centres = np.array([points[nearer == side].mean(axis=0) for side in (0, 1)])
    return [points[nearer == side] for side in (0, 1)]


def fit(path):
    """Each carrying joint's box: its name, its centre, its rotation and its half extents, in the joint's bind frame."""
    gltf, accessor = read_glb(path)
    primitive = gltf['meshes'][0]['primitives'][0]['attributes']
    skin = gltf['skins'][0]
    names = [gltf['nodes'][node].get('name', f'joint{index}') for index, node in enumerate(skin['joints'])]
    inverse_bind = accessor(skin['inverseBindMatrices']).reshape(-1, 4, 4).transpose(0, 2, 1)
    points = accessor(primitive['POSITION'])
    opacity = accessor(primitive['_COLOR'])[:, 3] if '_COLOR' in primitive else np.ones(len(points))
    joints = accessor(primitive['JOINTS_0']).astype(np.int64)
    weights = accessor(primitive['WEIGHTS_0']).astype(np.float64)
    owner = joints[np.arange(len(points)), np.argmax(weights, axis=1)]
    if gltf['meshes'][0]['primitives'][0].get('mode', 4) == 4:
        points, owner = surface(points, owner, accessor(gltf['meshes'][0]['primitives'][0]['indices']).reshape(-1, 3))
        opacity = np.ones(len(points))
        owner = carriers(gltf, skin['joints'], names)[owner]
    solid = opacity >= MIN_OPACITY
    needed = max(MIN_SPLATS, int(MIN_SHARE * solid.sum()))
    boxes = []
    for index, name in enumerate(names):
        mine = points[solid & (owner == index)]
        if len(mine) < needed:
            continue
        local = (inverse_bind[index] @ np.c_[mine, np.ones(len(mine))].T).T[:, :3]
        # A few splats a joint moves lie far from the rest of its own (a skinning stray): they are not its body.
        spread = np.linalg.norm(local - np.median(local, axis=0), axis=1)
        local = local[spread <= STRAY * np.percentile(spread, 75)]
        boxes.extend({'joint': name} | box for box in split(local, needed))
    if not boxes:
        raise SystemExit(f'{path}: no joint carries {needed} solid splats, so it has no body to hit')
    return boxes


def surface(points, owner, triangles):
    """SURFACE points spread evenly over the mesh, each with the joint that moves most a corner of its triangle."""
    rng = np.random.default_rng(12163)
    a, b, c = (points[triangles[:, k]] for k in range(3))
    area = np.linalg.norm(np.cross(b - a, c - a), axis=1)
    picked = triangles[rng.choice(len(triangles), SURFACE, p=area / area.sum())]
    share = rng.dirichlet((1, 1, 1), SURFACE)
    return (points[picked] * share[:, :, None]).sum(axis=1), owner[picked[np.arange(SURFACE), share.argmax(axis=1)]]


def carriers(gltf, joints, names):
    """The joint that carries what each joint moves: itself, or for a helper the nearest joint above it that is none."""
    parent = {child: index for index, node in enumerate(gltf['nodes']) for child in node.get('children', [])}
    at = {node: index for index, node in enumerate(joints)}
    carrier = []
    for index in range(len(joints)):
        while HELPERS.match(names[index]):
            index = at[parent[joints[index]]]
        carrier.append(index)
    return np.array(carrier)


def rest_size(path, boxes):
    """How much room the boxes take in the bind pose, about the feet at the model's origin: half width (X), half depth (Z), height."""
    gltf, accessor = read_glb(path)
    skin = gltf['skins'][0]
    names = [gltf['nodes'][node].get('name', f'joint{index}') for index, node in enumerate(skin['joints'])]
    inverse_bind = accessor(skin['inverseBindMatrices']).reshape(-1, 4, 4).transpose(0, 2, 1)
    corners = []
    for box in boxes:
        x, y, z, w = box['rotation']
        turn = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                         [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                         [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
        bind = np.linalg.inv(inverse_bind[names.index(box['joint'])])
        for signs in np.array(np.meshgrid([-1, 1], [-1, 1], [-1, 1])).T.reshape(-1, 3):
            local = np.array(box['centre']) + turn @ (np.array(box['half']) * signs)
            corners.append((bind @ np.r_[local, 1])[:3])
    corners = np.array(corners)
    return rounded([np.abs(corners[:, 0]).max(), np.abs(corners[:, 2]).max(), corners[:, 1].max()])


def measured(character):
    """The body an enemy's boxes are fitted to: its gaussians, or the hybrid where that is its one body."""
    return character['bodies'].get('gaussians') or character['bodies']['hybrid']


def state_payload():
    pack = Path(__file__).resolve().parents[3] / 'content/worldrpg/packs/daggerfall.art-replacements'
    payload_path = pack / 'payload.json'
    payload = json.loads(payload_path.read_text())
    art = payload['artReplacements']
    for cid, character in art['splatEnemies']['characters'].items():
        character['hitBody'] = fit(pack.parent.parent.parent / measured(character)['path'])
        print(f'{cid}: {len(character["hitBody"])} boxes')
    for cid, character in art['splatPeople']['characters'].items():
        character['hitBody'] = fit(pack.parent.parent.parent / character.get('body', character.get('hybrid'))['path'])
        print(f'townsperson {cid}: {len(character["hitBody"])} boxes')
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')


def print_bodies():
    """Each bound mobile's body in the bind pose at the size it is drawn, in metres; a mobile drawn per gender gives each."""
    pack = Path(__file__).resolve().parents[3] / 'content/worldrpg/packs/daggerfall.art-replacements'
    characters = json.loads((pack / 'payload.json').read_text())['artReplacements']['splatEnemies']['characters']
    for cid, character in characters.items():
        if not character.get('hitBody') or not character.get('bindings'):
            continue
        body = pack.parent.parent.parent / measured(character)['path']
        scale = character.get('scale', 1)
        half_width, half_depth, height = (round(value * scale, 2) for value in rest_size(body, character['hitBody']))
        for binding in character['bindings']:
            print(json.dumps({'mobileId': binding['mobileId'], 'gender': binding.get('gender'), 'character': cid,
                              'body': {'halfWidth': half_width, 'halfDepth': half_depth, 'height': height}}))


if __name__ == '__main__':
    if sys.argv[1:] == ['--payload']:
        state_payload()
    elif sys.argv[1:] == ['--bodies']:
        print_bodies()
    elif len(sys.argv) == 2:
        print(json.dumps(fit(sys.argv[1]), indent=1))
    else:
        raise SystemExit(__doc__)
