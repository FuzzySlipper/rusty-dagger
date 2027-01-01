"""A human skeleton on a parahuman's own joints: every bone one rigid piece of the joint it turns with, its ends on the joints'
middles. The bones are BodyParts3D's (bones/CREDITS.md beside the clips): millimetres, Z up, facing -Y, the left at +X."""

from pathlib import Path

import numpy as np
from scipy.interpolate import PchipInterpolator

from glb import simplify

CRANIUM = {6310: 1500, 6385: 600, 6472: 600, 6411: 900, 6391: 900, 6478: 900, 6485: 1000, 6309: 400, 6380: 1300, 6468: 1300}
CRANIUM |= {6397: 700, 6483: 700, 6376: 110, 6465: 110, 6383: 150, 6470: 150, 6374: 110, 6463: 110, 6384: 180, 6471: 180}
CRANIUM |= {6486: 150, 6399: 2000}
JAW = 6399
TEETH = range(1254, 1282)
# from the skull down
SPINE = (3176, 3177, 3161, 3164, 3167, 3170, 3172, 3158, 3160, 3163, 3166, 3169, 3171, 3173, 3174, 3175, 3154, 3155, 3156)
SPINE += (3157, 3159, 3162, 3165, 3168)
DISKS = (3202, 3213, 3218, 3219, 3220, 3221, 3222, 3223, 3224, 3203, 3204, 3205, 3206, 3207, 3208, 3209, 3210, 3211, 3212, 3214, 3215)
DISKS += (3216, 3217)
RIBS = (3228, 3229, 3230, 3231, 3232, 3233, 3234, 3235, 3236, 3225, 3226, 3227)
GRISTLE = (3239, 3242, 3245, 3248, 3251, 3254, 3255, 3668, 3669, 3667)
BREAST = (3178, 3290, 3153)
CARPUS = (3257, 3261, 3268, 3276, 3278, 3283, 3284, 3285)
TARSUS = (3280, 3256, 3258, 3307, 3264, 3267, 3271, 3241, 3244, 3247, 3250, 3253)
TOES = (3329, 3182, 3328, 3293, 3179, 3311, 3294, 3180, 3312, 3295, 3181, 3315, 3298, 3185)
# each finger's bones, and the hinges they run between, from the wrist to the tip
FINGERS = {
    "index": ((3243, 3313, 3296, 3183), ((271, -123, 783), (287, -140, 721), (296, -154, 689), (305, -171, 674), (307, -186, 663))),
    "middle": ((3246, 3316, 3299, 3186), ((258, -121, 782), (268, -140, 721), (274, -161, 687), (275, -178, 665), (276, -195, 654))),
    "ring": ((3249, 3317, 3291, 3187), ((246, -121, 783), (247, -140, 725), (248, -158, 692), (249, -178, 672), (249, -194, 665))),
    "pinky": ((3252, 3314, 3297, 3184), ((235, -122, 784), (232, -142, 732), (225, -156, 707), (224, -171, 688), (222, -182, 677))),
    "thumb": ((3240, 3318, 3188), ((278, -130, 794), (304, -148, 763), (314, -160, 739), (319, -174, 719))),
}
WRIST, ELBOW = (249, -119, 805), (218, -65, 1036)
EYES = (0, -147, 1515)
# the middle of the brain: the faces of the skull that look at it are never seen
BRAIN = (0, -68, 1552)


def unit(v):
    return v / np.linalg.norm(v)


def here(p):
    """a place among the source's bones in the figure's own way round, in metres"""
    return np.asarray(p, float)[..., [0, 2, 1]] * [0.001, 0.001, -0.001]


def basis(way, across):
    y = unit(np.cross(way, across))
    return np.stack([np.cross(y, way), y, way], 1)


def segment(a, b, to, end, across, roll, thick=1.0, reach=1.0, twist=None):
    """lays what runs from a to b between two other places; `twist` rolls its far end another way"""
    w, W = unit(b - a), unit(end - to)
    L, M = np.linalg.norm(b - a), np.linalg.norm(end - to)
    S, T = basis(w, across), basis(W, roll)
    turn = 0.0
    if twist is not None:
        x = T.T @ unit(twist - W * (twist @ W))
        turn = np.arctan2(x[1], x[0])

    def f(p):
        q = (p - a) @ S
        t = np.clip(q[:, 2] / L, 0, 1) * turn
        x, y = q[:, 0] * np.cos(t) - q[:, 1] * np.sin(t), q[:, 0] * np.sin(t) + q[:, 1] * np.cos(t)
        return np.stack([x * thick, y * thick, q[:, 2] * M / L * reach], 1) @ T.T + to

    return f


def load(folder, want):
    """{id: (points, triangles)}, each bone no finer than it is asked for"""
    raw = {}
    for i in want:
        P, T = [], []
        for line in (Path(folder) / f"FJ{i}.obj").read_text().splitlines():
            if line.startswith("v "):
                P.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("f "):
                T.append([int(x.split("/")[0]) - 1 for x in line.split()[1:4]])
        P, same = np.unique(here(P).round(5), axis=0, return_inverse=True)
        T = same.ravel()[np.array(T)]
        if i in CRANIUM and i != JAW:
            n = np.cross(P[T[:, 1]] - P[T[:, 0]], P[T[:, 2]] - P[T[:, 0]])
            d = P[T].mean(1) - here(BRAIN)
            T = T[(n * d).sum(1) > -0.25 * np.linalg.norm(n, axis=1) * np.linalg.norm(d, axis=1)]
        raw[i] = P, T
    return simplify(raw, want)


def assemble(B, folder, stout=1.0, jaw=0.0, size=1.0):
    """[(what it is, joint, points, triangles)] for the whole skeleton of a figure whose joints rest at B. `stout` thickens the
    limbs' bones, `jaw` drops the lower jaw, in degrees, and `size` enlarges the skull."""
    want = CRANIUM | dict.fromkeys(TEETH, 110) | dict.fromkeys(SPINE, 420) | dict.fromkeys(DISKS, 60) | dict.fromkeys(RIBS, 420)
    want |= dict.fromkeys(GRISTLE, 110) | dict.fromkeys(BREAST, 400) | dict.fromkeys(CARPUS, 90) | dict.fromkeys(TARSUS, 170)
    want |= dict.fromkeys(TOES, 80) | {3277: 420, 3286: 460, 3262: 620, 3259: 700, 3282: 620, 3260: 320, 3275: 120, 3288: 1100}
    want |= {3279: 1000, 3237: 300, 3393: 1000, 3256: 320, 3280: 260}
    want |= {i: 110 if k else 180 for ids, _ in FINGERS.values() for k, i in enumerate(ids)}
    S = load(folder, want)
    out = []

    def put(i, joint, f, kind, mirror=True):
        """one bone, and with `mirror` its twin on the right, which the figure's own symmetry places"""
        P, T = S[i]
        Q = f(P)
        out.append((kind, joint, Q, T))
        if mirror:
            out.append((kind, joint[:-1] + "r" if joint.endswith("_l") else joint, Q * [-1, 1, 1], T[:, ::-1]))

    X = np.array([1.0, 0, 0])
    ahead = np.array([0, 0, 1.0])
    # the skull hangs on the eyes; the jaw turns on its joints before the ears
    eyes = (B["eye.L"] + B["eye.R"]) / 2
    k = np.clip((B["eye.L"][0] - B["eye.R"][0]) / 0.0605, 1.0, 1.1)
    hinge = here((0, -92, 1500))
    c, s = np.cos(np.radians(jaw)), np.sin(np.radians(jaw))

    def skull(p):
        q = (p - here(EYES)) * [1.02 * k, k, k] + eyes
        return (q - B["head"]) * size + B["head"]

    def chin(p):
        q = p - hinge
        return skull(np.stack([q[:, 0], q[:, 1] * c - q[:, 2] * s, q[:, 1] * s + q[:, 2] * c], 1) + hinge)

    for i in CRANIUM:
        put(i, "head", chin if i == JAW else skull, "skull", False)
    for i in TEETH:
        put(i, "head", chin if (i - 1254) % 14 < 7 else skull, "tooth", False)
    # the pelvis between the hips
    hip = here((87.6, -78.9, 811.2))
    mid = (B["thigh_l"] + B["thigh_r"]) / 2
    kp = np.clip(B["thigh_l"][0] / hip[0], 0.9, 1.2)

    def pelvis(p):
        return (p - hip * [0, 1, 1]) * kp + mid

    put(3288, "pelvis", pelvis, "flat")
    put(3393, "pelvis", pelvis, "flat", False)
    # the spine from there up through the trunk's joints to the skull, and the ribs with it
    line = np.array([S[i][0].mean(0) for i in DISKS])[::-1]
    line = np.concatenate([line, [S[3176][0].mean(0) + [0, 0.004, 0.006]]])
    neck = int(np.argmin(np.abs(line[:, 1] - (S[3172][0].mean(0) + S[3158][0].mean(0))[1] / 2)))
    foot, top = pelvis(line[:1])[0], skull(line[-1:])[0]
    rise = PchipInterpolator(line[[0, neck, -1], 1], [foot[1], B["neck_01"][1], top[1]], extrapolate=True)
    trunk = np.array([foot, *(B[f"spine_0{i}"] for i in (2, 3, 4)), B["neck_01"], top])
    trunk = trunk[np.argsort(trunk[:, 1])]
    # the trunk's joints run ahead of its spine
    lean = PchipInterpolator(trunk[:, 1], trunk[:, 2] - np.interp(trunk[:, 1], [foot[1], B["spine_03"][1], B["spine_04"][1], top[1]], [0, 0.03, 0.03, 0]), extrapolate=True)
    bend = PchipInterpolator(line[:, 1], line[:, 2], extrapolate=True)
    shoulder = here((162.7, -75.9, 1315.8))
    kx = np.clip(B["upperarm_l"][0] / shoulder[0], 0.92, 1.12)

    def rib(p):
        y = rise(p[:, 1])
        return np.stack([p[:, 0] * kx, y, lean(y) + (p[:, 2] - bend(np.clip(p[:, 1], line[0, 1], line[-1, 1]))) * 0.94 * kx], 1)

    links = ("pelvis", "spine_01", "spine_02", "spine_03", "spine_04", "neck_01", "head")
    heights = [B[n][1] for n in links]
    for i in (*SPINE, *DISKS):
        y = rib(S[i][0]).mean(0)[1]
        # the two highest turn with the skull
        joint = "head" if i in SPINE[:2] else links[max(1, int(np.searchsorted(heights, y)) - 1)]
        put(i, joint, rib, "disk" if i in DISKS else "spine", False)
    for i in RIBS:
        put(i, "spine_04" if i != 3227 else "spine_03", rib, "rib")
    for i in GRISTLE:
        put(i, "spine_04", rib, "gristle")
    for i in BREAST:
        put(i, "spine_04", rib, "flat", False)
    # the shoulder
    ks = (kx + 1) / 2
    blade = lambda p: (p - shoulder) * ks + B["upperarm_l"]
    put(3279, "clavicle_l", blade, "flat")
    a, b = here((18, -146, 1322)), here((140, -62, 1346))
    put(3237, "clavicle_l", segment(a, b, rib(a[None])[0], blade(b[None])[0], ahead, ahead, stout), "long")
    # the arm: the forearm's two bones cross as its palm turns in
    arm, elbow, wrist = B["upperarm_l"], B["lowerarm_l"], B["hand_l"]
    put(3262, "upperarm_l", segment(shoulder, here(ELBOW), arm, elbow, X, np.cross(ahead, elbow - arm), stout), "long")
    across = B["index_01_l"] - B["pinky_01_l"]
    fore = segment(here(ELBOW), here(WRIST), elbow, wrist, X, np.cross(ahead, wrist - elbow), stout, twist=across)
    for i in (3277, 3286):
        put(i, "lowerarm_l", fore, "long")
    palm = segment(here(WRIST), here((257, -140, 724)), wrist, B["middle_01_l"], X, across, 1.02)
    for i in CARPUS:
        put(i, "hand_l", palm, "knuckle")
    for name, (ids, marks) in FINGERS.items():
        marks = here(marks)
        joints = [f"{name}_0{n}_l" for n in (1, 2, 3)]
        ends = [B[n] for n in joints]
        ends.append(ends[2] + unit(ends[2] - ends[1]) * (0.023 if name == "thumb" else 0.017))
        if name != "thumb":
            ends.insert(0, palm(marks[:1])[0])
            joints.insert(0, "hand_l")
        for n, i in enumerate(ids):
            f = segment(marks[n], marks[n + 1], ends[n], ends[n + 1], X, across, 1.06 * stout, 1.015)
            put(i, joints[n], f, "knuckle")
    # the leg
    knee = S[3259][0][S[3259][0][:, 1] < S[3259][0][:, 1].min() + 0.03]
    knee = (knee.min(0) + knee.max(0)) / 2
    ankle = here((70, -76, -8))
    thigh, calf, foot = B["thigh_l"], B["calf_l"], B["foot_l"]
    upper = segment(hip, knee, thigh, calf, X, np.cross(ahead, calf - thigh), stout)
    put(3259, "thigh_l", upper, "long")
    lower = segment(knee, ankle, calf, foot, X, np.cross(ahead, foot - calf), stout)
    for i in (3282, 3260):
        put(i, "calf_l", lower, "long")
    put(3275, "calf_l", upper, "flat")
    # the foot flat on the ground, from under the ankle to the ball and the toes beyond it
    ball = here((112, -178, -50))
    flat = np.array([1.0, 0, 1.0])
    w, W = unit((ball - ankle) * flat), unit((B["ball_l"] - foot) * flat)
    ratio = np.linalg.norm((B["ball_l"] - foot) * flat) / np.linalg.norm((ball - ankle) * flat)
    low = here((0, 0, -70))[1]
    up = foot[1] / (ankle[1] - low)
    side = lambda v: np.array([v[2], 0, -v[0]])

    def sole(p):
        q = p - ankle
        return foot * flat + np.outer(q @ w * ratio, W) + np.outer(q @ side(w) * 1.02, side(W)) + np.outer((p[:, 1] - low) * up, [0, 1, 0])

    for i in TARSUS:
        put(i, "foot_l", sole, "knuckle")
    for i in TOES:
        put(i, "ball_l", sole, "knuckle")
    return out
