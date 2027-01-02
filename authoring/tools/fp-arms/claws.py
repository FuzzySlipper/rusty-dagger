"""Grows the claw arms' meshes on the first-person skeleton (run under Blender 5 by authoring/tools/fp-arms/build.sh;
authoring/tools/fp-arms/README.md).

usage: blender -b --factory-startup --python authoring/tools/fp-arms/claws.py -- SKELETON.json OUT_DIR

Each set is written as OUT_DIR/NAME.npz: its mesh, weights and painted sheet, which arms.py puts on the skeleton with a beast's
legs and clips.
"""
import json
import math
import sys
from pathlib import Path

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

sys.path.append(str(Path(__file__).parent))
from noise import lattice_noise  # noqa: E402

skeleton_path, out = (Path(path) for path in sys.argv[sys.argv.index("--") + 1:])
# The arm sets grown on the skeleton (claws()), each with its fur from dark to light. The first is in the colours of the classic WEAPON11 frames, the boar's in its hide's
# on the refreshed paper doll.
CLAW_FUR = {
    "claws": ((.16, .1, .06), (.23, .15, .07), (.34, .22, .11), (.4, .25, .15), (.51, .31, .19), (.55, .34, .22)),
    "claws-boar": ((.08, .06, .06), (.14, .1, .09), (.22, .15, .13), (.3, .2, .17), (.38, .25, .21), (.45, .31, .26)),
}
# Their texture, at about the weapons' 2 mm cells, and the colours they share.
CLAW_TEXTURE = 512
MOTTLE = ((.07, .07, .07), (.12, .12, .12))
SKIN = ((.2, .14, .15), (.33, .2, .22), (.45, .28, .31), (.54, .34, .38))
NAIL = ((.07, .07, .07), (.12, .12, .12), (.23, .23, .23), (.31, .31, .31))
FINGERS = ("index", "middle", "ring", "pinky", "thumb")
def head(rig, bone):
    """Where a joint rests: of an armature, or of a plain table of joints."""
    return rig[bone].copy() if isinstance(rig, dict) else rig.data.bones[bone].head_local.copy()


def digit(rig, side, finger):
    """A digit's joints from the knuckle, and its tip past the last joint."""
    joints = [head(rig, f"{finger}_0{i}_{side}") for i in (1, 2, 3)]
    return [*joints, joints[2] + (joints[2] - joints[1]) * .9]


def curling(rig, side, finger):
    """The way a digit curls at rest: the fingers together, toward the palm, and the thumb its own way."""
    bend = Vector()
    for name in ("thumb",) if finger == "thumb" else FINGERS[:4]:
        joints = digit(rig, side, name)
        bend += (joints[2] - joints[1]).normalized() - (joints[1] - joints[0]).normalized()
    return bend.normalized()


def tube(bm, points, radii, sides, each=None):
    """Closed rings of `radii` down `points`; each(vert, ring) marks a vertex of ring number `ring`."""
    first = previous = None
    for at, (centre, radius) in enumerate(zip(points, radii)):
        ahead = (points[min(at + 1, len(points) - 1)] - points[max(at - 1, 0)]).normalized()
        across = ahead.cross(Vector((0, 1, 0)) if abs(ahead.y) < .9 else Vector((1, 0, 0))).normalized()
        up = across.cross(ahead)
        ring = []
        for step in range(sides):
            turn = 2 * math.pi * step / sides
            vert = bm.verts.new(centre + (across * math.cos(turn) + up * math.sin(turn)) * radius)
            if each:
                each(vert, at)
            ring.append(vert)
        if previous:
            for step in range(sides):
                bm.faces.new((previous[step], previous[(step + 1) % sides], ring[(step + 1) % sides], ring[step]))
        first = first or ring
        previous = ring
    bm.faces.new(reversed(first))
    bm.faces.new(previous)


def arm_bones(rig, side):
    """The arm's bones from shoulder to hand, each with the stretch of the arm it carries."""
    # The rig numbers its twist joints from the wrist.
    shoulder, elbow, near, far, wrist = (head(rig, f"{n}_{side}") for n in ("upperarm", "lowerarm", "lowerarm_twist_02", "lowerarm_twist_01", "hand"))
    return [(f"upperarm_{side}", shoulder, elbow), (f"lowerarm_{side}", elbow, near), (f"lowerarm_twist_02_{side}", near, far), (f"lowerarm_twist_01_{side}", far, wrist),
            (f"hand_{side}", wrist, head(rig, f"middle_01_{side}"))]


def arm_weights(bones, at):
    """Which of the arm's `bones` carry the point `at`: the nearest, shared with its neighbour near the joint between them."""
    def along(a, b):
        return min(max((at - a).dot(b - a) / (b - a).length_squared, 0), 1)
    nearest_at = min(range(len(bones)), key=lambda i: (at - bones[i][1].lerp(bones[i][2], along(*bones[i][1:]))).length)
    name, a, b = bones[nearest_at]
    t = along(a, b)
    if t < .25 and nearest_at > 0:
        share = .5 + 2 * t
        return {name: share, bones[nearest_at - 1][0]: 1 - share}
    if t > .75 and nearest_at + 1 < len(bones):
        share = .5 + 2 * (1 - t)
        return {name: share, bones[nearest_at + 1][0]: 1 - share}
    return {name: 1}


def ramp(colours, value):
    """`colours`' nearest step for `value` (N) from 0 to 1."""
    table = np.array(colours)
    return table[np.clip((value * len(table)).astype(int), 0, len(table) - 1)]


def paint(mesh, surface, forearm, fur_ramp):
    """
    Paints the claw arms' colours by what each texel is, the fur in `fur_ramp`: `surface` holds each vertex's kind, 0 fur, 1 bare finger and 2 nail.
    Fur streaks run down the arm (`forearm`, a rotation into a frame along it) and mottles black as the classic frames do.
    """
    size = CLAW_TEXTURE
    where = np.zeros((size, size, 3))
    kind = np.full((size, size), -1.0)
    mesh.calc_loop_triangles()
    uvs = mesh.uv_layers.active.data
    for triangle in mesh.loop_triangles:
        corners = np.array([uvs[i].uv for i in triangle.loops]) * size
        low = np.maximum(np.floor(corners.min(axis=0)).astype(int) - 1, 0)
        high = np.minimum(np.ceil(corners.max(axis=0)).astype(int) + 1, size - 1)
        xs, ys = np.meshgrid(np.arange(low[0], high[0] + 1), np.arange(low[1], high[1] + 1))
        a, b, c = corners
        area = (b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1])
        if abs(area) < 1e-9:
            continue
        px, py = xs + .5, ys + .5
        wb = ((px - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (py - a[1])) / area
        wc = ((b[0] - a[0]) * (py - a[1]) - (px - a[0]) * (b[1] - a[1])) / area
        wa = 1 - wb - wc
        inside = (wa >= -.02) & (wb >= -.02) & (wc >= -.02)
        verts = triangle.vertices
        points = [np.array(mesh.vertices[v].co) for v in verts]
        kinds = [surface[v] for v in verts]
        rows, columns = ys[inside], xs[inside]
        where[rows, columns] = wa[inside, None] * points[0] + wb[inside, None] * points[1] + wc[inside, None] * points[2]
        kind[rows, columns] = wa[inside] * kinds[0] + wb[inside] * kinds[1] + wc[inside] * kinds[2]
    filled = kind >= 0
    points = where[filled].copy()
    # Both arms read alike: the left's x folded onto the right's.
    points[:, 0] = -np.abs(points[:, 0])
    down = points @ np.array(forearm).T
    streak = lattice_noise(down, np.array((.55, .55, 3.2)), 1)
    tone = lattice_noise(down, np.array((5, 5, 9)), 2)
    patch = lattice_noise(down, np.array((1.5, 1.5, 3.2)), 3)
    fur = np.clip(streak * .75 + tone * .55 - .27, 0, .999)
    colours = ramp(fur_ramp, fur)
    mottled = patch + (streak - .5) * .5 > .7
    colours[mottled] = ramp(MOTTLE, streak[mottled])
    kinds = kind[filled]
    bare = (kinds >= .5) & (kinds < 1.5)
    colours[bare] = ramp(SKIN, np.clip(tone[bare] * .6 + streak[bare] * .5, 0, .999))
    nail = kinds >= 1.5
    colours[nail] = ramp(NAIL, np.clip(streak[nail] * .9 - .1, 0, .999))
    image = np.zeros((size, size, 3))
    image[filled] = colours
    # Cells beside an island take its colour, so the nearest sample at its edge never reads the empty sheet.
    for _ in range(6):
        grown = filled.copy()
        for axis, shift in ((0, 1), (0, -1), (1, 1), (1, -1)):
            near = np.roll(filled, shift, axis) & ~grown
            image[near] = np.roll(image, shift, axis)[near]
            grown |= near
        filled = grown
    return image


def claws(name, skeleton, path):
    """
    A beast's arms, the set `name`, grown on the shared skeleton: an arm and palm fused from tubes down the bones, a finger and
    curved nail on each digit and a shag of fur shards. Writes the mesh to `path` in the skeleton's space, with its paint.
    """
    bpy.ops.wm.read_factory_settings(use_empty=True)
    # Blender's space, in cm about the eye: +X left, -Y ahead, +Z up.
    rig = {joint: Vector((x, -z, y)) * 100 for joint, (x, y, z) in skeleton["joints"].items()}

    mesh = bpy.data.meshes.new(name)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    bm = bmesh.new()
    for side in "lr":
        bones = arm_bones(rig, side)
        shoulder, elbow, wrist = bones[0][1], bones[0][2], bones[-1][1]
        tube(bm, [shoulder.lerp(elbow, .35), shoulder.lerp(elbow, .7), elbow, elbow.lerp(wrist, .3), elbow.lerp(wrist, .6), elbow.lerp(wrist, .88), wrist],
             [7, 6.6, 5.8, 6.2, 5.2, 4.2, 3.9], 10)
        for finger in FINGERS[:4]:
            knuckle = head(rig, f"{finger}_01_{side}")
            tube(bm, [wrist, wrist.lerp(knuckle, .5), knuckle], [3.4, 3, 1.9], 8)
        tube(bm, [wrist, head(rig, f"thumb_01_{side}")], [2.6, 1.9], 8)
    bm.to_mesh(mesh)
    bm.free()
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    remesh = obj.modifiers.new("fuse", "REMESH")
    remesh.mode = "VOXEL"
    remesh.voxel_size = .45
    bpy.ops.object.modifier_apply(modifier=remesh.name)
    smooth = obj.modifiers.new("smooth", "SMOOTH")
    smooth.iterations = 6
    smooth.factor = .6
    bpy.ops.object.modifier_apply(modifier=smooth.name)
    decimate = obj.modifiers.new("low", "DECIMATE")
    decimate.ratio = 3000 / len(mesh.polygons)
    bpy.ops.object.modifier_apply(modifier=decimate.name)

    groups = {}

    def weigh(vert, weights):
        for bone, share in weights.items():
            if bone not in groups:
                groups[bone] = obj.vertex_groups.new(name=bone).index
            vert[deform][groups[bone]] = share

    bm = bmesh.new()
    bm.from_mesh(mesh)
    deform = bm.verts.layers.deform.verify()
    kind = bm.verts.layers.float.new("kind")
    bm.normal_update()
    arm = list(bm.verts)
    random = np.random.default_rng(11)
    for vert in arm:
        weigh(vert, arm_weights(arm_bones(rig, "l" if vert.co.x > 0 else "r"), vert.co))
        vert[kind] = 0.0
    # The shag: a three-sided shard on a random spot of the arm, lying back toward the hand, sharing the spot's weights.
    faces = list(bm.faces)
    shards = set()
    for face in (faces[i] for i in random.integers(0, len(faces), 900)):
        side = "l" if face.calc_center_median().x > 0 else "r"
        bones = arm_bones(rig, side)
        centre = face.calc_center_median()
        down = (bones[-1][1] - bones[1][1]).normalized() if (centre - bones[1][1]).dot(bones[-1][1] - bones[1][1]) > 0 else (bones[0][2] - bones[0][1]).normalized()
        out = face.normal
        lie = (down * .95 + out * .3).normalized()
        across = out.cross(down).normalized()
        wide = random.uniform(.4, .7)
        tip = bm.verts.new(centre + lie * random.uniform(1.2, 2.4))
        base = [bm.verts.new(centre + across * wide * math.cos(turn) + down.cross(across) * wide * math.sin(turn) - out * .4)
                for turn in (0, 2.1, 4.2)]
        source = face.verts[0]
        for vert in (tip, *base):
            vert[deform] = source[deform]
            vert[kind] = 0.0
        for i in range(3):
            shards.add(bm.faces.new((base[i], base[(i + 1) % 3], tip)))
    for side in "lr":
        hand = f"hand_{side}"
        for finger in FINGERS:
            bend = curling(rig, side, finger)
            joints = digit(rig, side, finger)
            names = [f"{finger}_0{i}_{side}" for i in (1, 2, 3)]
            base = joints[0] - (joints[1] - joints[0]).normalized() * 1.2
            # Each ring (where it sits, how thick, what carries it, what it is): fur to the first knuckle, bare beyond.
            rings = [(base, 1.05, {hand: 1}, 0), (joints[0], 1.15, {hand: .5, names[0]: .5}, 0),
                     (joints[0].lerp(joints[1], .5), 1, {names[0]: 1}, 0), (joints[1], 1.05, {names[0]: .5, names[1]: .5}, 1),
                     (joints[1].lerp(joints[2], .5), .9, {names[1]: 1}, 1), (joints[2], .95, {names[1]: .5, names[2]: .5}, 1),
                     (joints[2].lerp(joints[3], .5), .85, {names[2]: 1}, 1), (joints[3], .7, {names[2]: 1}, 1)]

            def mark(vert, ring, rings=rings):
                weigh(vert, rings[ring][2])
                vert[kind] = float(rings[ring][3])

            tube(bm, [r[0] for r in rings], [r[1] for r in rings], 8, mark)
            ahead = (joints[3] - joints[2]).normalized()
            length = 5.5 if finger == "thumb" else 7
            steps = [i / 5 for i in range(6)]

            def nail(vert, ring, last=names[2]):
                weigh(vert, {last: 1})
                vert[kind] = 1.2 if ring == 0 else 2.0

            tube(bm, [joints[3] - ahead + ahead * length * t + bend * length * .45 * t * t for t in steps],
                 [.8 * (1 - t) ** .8 + .03 for t in steps], 6, nail)
    surface = [0.0] * len(bm.verts)
    bm.verts.index_update()
    for vert in bm.verts:
        surface[vert.index] = vert[kind]
    bm.verts.layers.float.remove(kind)
    bm.normal_update()
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    for face in bm.faces:
        face.smooth = face not in shards
    bm.to_mesh(mesh)
    bm.free()

    mesh.uv_layers.new(name="UVMap")
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(island_margin=.004)
    bpy.ops.object.mode_set(mode="OBJECT")
    wrist, elbow = head(rig, "hand_r"), head(rig, "lowerarm_r")
    down = (wrist - elbow).normalized()
    across = down.cross(Vector((0, 1, 0))).normalized()
    image = paint(mesh, surface, Matrix((across, across.cross(down), down)), CLAW_FUR[name])
    corners = [i for triangle in mesh.loop_triangles for i in triangle.loops]
    to_gltf = np.array(((1, 0, 0), (0, 0, 1), (0, -1, 0)))
    joints = [group.name for group in obj.vertex_groups]
    weights = np.zeros((len(mesh.vertices), len(joints)))
    for vert in mesh.vertices:
        for group in vert.groups:
            weights[vert.index, group.group] = group.weight
    vertices = [mesh.loops[i].vertex_index for i in corners]
    np.savez_compressed(path, joints=joints, image=image[::-1],
                        at=np.array([mesh.vertices[v].co for v in vertices]) @ to_gltf.T / 100,
                        normal=np.array([mesh.corner_normals[i].vector for i in corners]) @ to_gltf.T,
                        uv=np.array([mesh.uv_layers.active.data[i].uv for i in corners]) * (1, -1) + (0, 1), weights=weights[vertices])


skeleton = json.loads(skeleton_path.read_text())
out.mkdir(parents=True, exist_ok=True)
for name in CLAW_FUR:
    claws(name, skeleton, out / f"{name}.npz")
print("BUILT", out)
