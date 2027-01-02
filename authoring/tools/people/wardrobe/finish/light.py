"""light.py ID BOOK DIR: paint the light. DIR/pigment.glb (dyes and skin, no light) -> DIR/lit.glb with form, cast shadow,
creases, muscle, highlights and hair in its colour, laid as strokes. Everything comes from rules on the clothed body in its
standing pose: a high key lamp with real cast shadows, the open sky, tension creases from armpit, waist and hem, and muscle and
bone laid along the joints. So a changed body, cut or dye needs no repainting by hand: run it again."""

import io
import json
import re
import struct
import sys
import time
from pathlib import Path

import numba as nb
import numpy as np
from PIL import Image
from scipy.ndimage import distance_transform_edt, gaussian_filter
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation as Ro

# Three people are painted at once.
nb.set_num_threads(6)

CT = {5120: "i1", 5121: "u1", 5122: "<i2", 5123: "<u2", 5125: "<u4", 5126: "<f4"}
NC = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}
re_eye = re.compile("^(eye|teeth)", re.I)
re_hard = re.compile(r"boot|belt|strap|pouch|satchel|sole|button|stud|plate|bone")
ease = lambda a, b, x: (lambda t: t * t * (3 - 2 * t))(np.clip((x - a) / (b - a), 0, 1))
unit = lambda v: v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-9)
lum = lambda c: c @ np.array([0.30, 0.59, 0.11], "f4")


def load(f):
    b = open(f, "rb").read()
    n = struct.unpack("<I", b[12:16])[0]
    return json.loads(b[20 : 20 + n]), b[28 + n :]


def acc(j, b, i):
    a = j["accessors"][i]
    v = j["bufferViews"][a["bufferView"]]
    t = np.dtype(CT[a["componentType"]])
    c = NC[a["type"]]
    o = v.get("byteOffset", 0) + a.get("byteOffset", 0)
    s = v.get("byteStride", 0)
    if s and s != t.itemsize * c:
        x = np.lib.stride_tricks.as_strided(np.frombuffer(b, t, 1, o), (a["count"], c), (s, t.itemsize)).copy()
    else:
        x = np.frombuffer(b, t, a["count"] * c, o).reshape(a["count"], c)
    if a.get("normalized"):
        x = x / np.iinfo(t).max
    return x


def trs(t, q, s):
    x, y, z, w = q
    M = np.eye(4)
    M[:3, :3] = np.array(
        [
            [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
        ]
    ) * np.asarray(s)
    M[:3, 3] = t
    return M


def worlds(j, b, clip=None, t=0):
    L = [
        {
            "translation": n.get("translation", [0, 0, 0]),
            "rotation": n.get("rotation", [0, 0, 0, 1]),
            "scale": n.get("scale", [1, 1, 1]),
        }
        for n in j["nodes"]
    ]
    if clip:
        A = next(a for a in j["animations"] if a["name"] == clip)
        for c in A["channels"]:
            if c["target"]["path"] == "weights":
                continue
            s = A["samplers"][c["sampler"]]
            T = acc(j, b, s["input"]).ravel()
            V = acc(j, b, s["output"])
            L[c["target"]["node"]][c["target"]["path"]] = V[min(np.searchsorted(T, t), len(T) - 1)].astype(float)
    W = [None] * len(L)
    par = {c: i for i, n in enumerate(j["nodes"]) for c in n.get("children", [])}

    def w(i):
        if W[i] is None:
            m = (
                np.array(j["nodes"][i]["matrix"]).reshape(4, 4).T
                if "matrix" in j["nodes"][i]
                else trs(L[i]["translation"], L[i]["rotation"], L[i]["scale"])
            )
            W[i] = (w(par[i]) @ m) if i in par else m
        return W[i]

    return [w(i) for i in range(len(L))]


def raster(uv, I, S):
    """texel -> triangle and weights"""
    tri = np.full(S * S, -1, "i4")
    wa = np.zeros(S * S, "f4")
    wb = np.zeros(S * S, "f4")
    P = uv[I] * S - 0.5
    lo = np.floor(P.min(1)).astype(int)
    hi = np.ceil(P.max(1)).astype(int)
    lo = np.clip(lo, 0, S - 1)
    hi = np.clip(hi, 0, S - 1)
    ext = (hi - lo).max(1) + 1
    d = (P[:, 1, 0] - P[:, 0, 0]) * (P[:, 2, 1] - P[:, 0, 1]) - (P[:, 2, 0] - P[:, 0, 0]) * (P[:, 1, 1] - P[:, 0, 1])
    ok = np.abs(d) > 1e-9
    e0 = 0
    for e in (2, 3, 4, 6, 8, 12, 18, 28, 48, 96, 256, 2048):
        s = np.nonzero(ok & (ext > e0) & (ext <= e))[0]
        e0 = e
        g = np.stack(np.meshgrid(np.arange(e), np.arange(e)), -1).reshape(-1, 2)
        for q in np.array_split(s, max(1, len(s) * e * e // 6_000_000 + 1)):
            if not len(q):
                continue
            x = lo[q, 0][:, None] + g[None, :, 0]
            y = lo[q, 1][:, None] + g[None, :, 1]
            p = P[q]
            X = x - p[:, 0, 0][:, None]
            Y = y - p[:, 0, 1][:, None]
            D = d[q][:, None]
            v = (X * (p[:, 2, 1] - p[:, 0, 1])[:, None] - (p[:, 2, 0] - p[:, 0, 0])[:, None] * Y) / D
            w = ((p[:, 1, 0] - p[:, 0, 0])[:, None] * Y - X * (p[:, 1, 1] - p[:, 0, 1])[:, None]) / D
            u = 1 - v - w
            m = (u > -0.02) & (v > -0.02) & (w > -0.02) & (x < S) & (y < S)
            k = (y * S + x)[m]
            tri[k] = np.broadcast_to(q[:, None], m.shape)[m]
            wa[k] = u[m]
            wb[k] = v[m]
    k = np.nonzero(tri >= 0)[0]
    return k, tri[k], wa[k], wb[k]


# ---- noise -------------------------------------------------------------------------------------------------------------
@nb.njit(inline="always")
def _h(a, b, c, s):
    h = (a * 374761393 + b * 668265263 + c * 1274126177 + s * 974634777) & 0xFFFFFFFF
    h = ((h ^ (h >> 13)) * 1274126177) & 0xFFFFFFFF
    return ((h ^ (h >> 16)) & 0xFFFFFFFF) / 2147483648.0 - 1


def h3(a, b, c, s=0):
    h = (a * 374761393 + b * 668265263 + c * 1274126177 + s * 974634777) & 0xFFFFFFFF
    h = ((h ^ (h >> 13)) * 1274126177) & 0xFFFFFFFF
    return ((h ^ (h >> 16)) & 0xFFFFFFFF) / 2147483648.0 - 1


@nb.njit(parallel=True, fastmath=True, cache=True)
def _noise(p, s):
    o = np.empty(len(p), np.float32)
    for q in nb.prange(len(p)):
        x, y, z = p[q, 0], p[q, 1], p[q, 2]
        i = int(np.floor(x))
        j = int(np.floor(y))
        k = int(np.floor(z))
        x -= i
        y -= j
        z -= k
        x = x * x * (3 - 2 * x)
        y = y * y * (3 - 2 * y)
        z = z * z * (3 - 2 * z)
        v = 0.0
        for a in range(2):
            for b in range(2):
                for c in range(2):
                    v += _h(i + a, j + b, k + c, s) * (x if a else 1 - x) * (y if b else 1 - y) * (z if c else 1 - z)
        o[q] = v
    return o


def noise(p, s=0):
    return _noise(np.asarray(p, "f8"), s)


@nb.njit(parallel=True, fastmath=True, cache=True)
def _line(x, y, s):
    o = np.empty(len(x), np.float32)
    for q in nb.prange(len(x)):
        a = x[q]
        b = y[q]
        i = int(np.floor(a))
        j = int(np.floor(b))
        a -= i
        b -= j
        a = a * a * (3 - 2 * a)
        b = b * b * (3 - 2 * b)
        o[q] = (_h(i, j, 0, s) * (1 - a) + _h(i + 1, j, 0, s) * a) * (1 - b) + (
            _h(i, j + 1, 0, s) * (1 - a) + _h(i + 1, j + 1, 0, s) * a
        ) * b
    return o


def line(x, y=0, s=0):
    x = np.asarray(x, "f8")
    y = np.broadcast_to(np.asarray(y, "f8"), x.shape)
    return _line(x, np.ascontiguousarray(y), s)


def crease(v, sharp=0.55):
    """a noise value as cloth: broad swells parted by narrow valleys"""
    a = np.abs(v)
    return np.power(np.clip(a * 1.6, 0, 1), sharp) - 0.62


class Body:
    """joint places in the bind pose"""

    def __init__(s, j, b):
        N = j["nodes"]
        sk = j["skins"][0]
        ib = acc(j, b, sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
        s.at = {N[q]["name"]: np.linalg.inv(ib[i])[:3, 3] for i, q in enumerate(sk["joints"])}

    def __getitem__(s, k):
        return s.at[k]


def limb(p, a, b):
    """along 0..1, angle from the front (+ is outward), distance from the bone"""
    d = b - a
    L = np.linalg.norm(d)
    d = d / L
    side = np.sign(a[0]) or 1
    f = np.array([0, 0, 1.0]) - d * d[2]
    f /= np.linalg.norm(f)
    o = np.cross(d, f)
    o *= np.sign(o[0] * side) or 1
    r = p - a
    t = r @ d / L
    q = r - np.outer(r @ d, d)
    return t.astype("f4"), np.degrees(np.arctan2(q @ o, q @ f)).astype("f4"), np.linalg.norm(q, axis=1).astype("f4"), L


def lump(t, th, t0, th0, lt, lth, h):
    return h * np.exp(-(((t - t0) / lt) ** 2) - ((((th - th0 + 180) % 360) - 180) / lth) ** 2)


TORSO = {
    1: (
        # grooves: a way, how deep and how broad in millimetres
        [
            ([(0.06, 0.29), (0.39, 0.32), (0.62, 0.285), (0.80, 0.17)], 7, 12),
            ([(0, 0.10), (0, 0.30)], 2.4, 11),
            ([(0, 0.32), (0, 0.76)], 4.5, 7),
            ([(0.03, 0.47), (0.31, 0.45)], 3.6, 7),
            ([(0.03, 0.59), (0.31, 0.575)], 3.6, 7),
            ([(0.03, 0.71), (0.29, 0.70)], 3, 7),
            ([(0.37, 0.36), (0.40, 0.55), (0.31, 0.80)], 5, 12),
            ([(0.68, 0.34), (0.50, 0.42)], 3.6, 8),
            ([(0.72, 0.43), (0.53, 0.51)], 3.6, 8),
            ([(0.72, 0.52), (0.55, 0.60)], 3.2, 8),
        ],
        # and swellings: where, how large and how high
        [((0.42, 0.19), (0.26, 0.10), 5), ((0.17, 0.40), (0.11, 0.05), 3.5), ((0.17, 0.53), (0.11, 0.045), 3.5), ((0.17, 0.645), (0.11, 0.045), 3)],
    ),
    -1: (
        [
            ([(0, -0.06), (0, 0.85)], 7, 11),
            ([(0.27, 0.0), (0.29, 0.15), (0.42, 0.28)], 4.5, 12),
            ([(0.42, 0.28), (0.78, 0.20)], 3.6, 11),
            ([(0.13, 0.40), (0.34, 0.54), (0.50, 0.76)], 4.5, 13),
        ],
        [((0.15, 0.66), (0.08, 0.20), 4), ((0.54, 0.10), (0.17, 0.10), 5), ((0.50, 0.42), (0.17, 0.13), 4.5)],
    ),
}


def torso(p, B):
    """millimetres of muscle over a bare chest and back, by how far out towards the shoulder and how far down to the hips"""
    wide, top = B["upperarm_l"][:2]
    tall = top - B["pelvis"][1]
    q = np.stack([np.abs(p[:, 0]) / wide, (top - p[:, 1]) / tall], 1)
    size = np.array([wide, tall])
    on = ease(1.0, 0.84, q[:, 0]) * ease(0.95, 0.8, q[:, 1]) * ease(-0.14, -0.04, q[:, 1])
    h = np.zeros(len(p), "f4")
    for side, (grooves, swells) in TORSO.items():
        way = on * ease(-0.012, 0.02, side * (p[:, 2] - B["spine_04"][2]))
        for line, deep, broad in grooves:
            pts = np.array(line) * size
            far = np.full(len(p), 9.0)
            for u, v in zip(pts[:-1], pts[1:]):
                t = np.clip(((q * size - u) @ (v - u)) / ((v - u) @ (v - u)), 0, 1)
                far = np.minimum(far, np.linalg.norm(q * size - u - t[:, None] * (v - u), axis=1))
            h -= way * deep * np.exp(-((far / (1e-3 * broad)) ** 2))
        for c, r, high in swells:
            h += way * high * np.exp(-(((q - c) / r) ** 2).sum(1))
    return h


def muscle(p, B, o):
    """millimetres of muscle, bone and tendon by the joints"""
    h = np.zeros(len(p), "f4")
    d = o.get("muscle", 1.5)
    for s in ("l", "r"):
        for a, b, name in (
            ("upperarm_", "lowerarm_", "ua"),
            ("lowerarm_", "hand_", "fa"),
            ("thigh_", "calf_", "th"),
            ("calf_", "foot_", "ca"),
        ):
            t, th, r, L = limb(p, B[a + s], B[b + s])
            on = (
                ease(-0.12, 0.02, t)
                * ease(1.10, 0.98, t)
                * (r < (0.16 if name == "th" else 0.13 if name == "ca" else 0.10))
            )
            if name == "th":
                on = on * (p[:, 0] * B[a + s][0] > 0)
            if not on.any():
                continue
            if name == "ua":
                q = (
                    lump(t, th, 0.10, 75, 0.24, 55, 5)
                    + lump(t, th, 0.58, 0, 0.22, 42, 5.5)
                    + lump(t, th, 0.45, 165, 0.26, 46, 5)
                    - lump(t, th, 0.52, 72, 0.26, 13, 4.5)
                    - lump(t, th, 0.55, -70, 0.28, 14, 4)
                    - lump(t, th, 0.33, 48, 0.07, 60, 2.6)
                    - lump(t, th, 0.98, 5, 0.05, 60, 3)
                )
            elif name == "fa":
                q = (
                    lump(t, th, 0.20, 42, 0.20, 34, 5)
                    + lump(t, th, 0.26, -48, 0.24, 40, 4.5)
                    + lump(t, th, 0.30, 120, 0.26, 34, 4)
                    - lump(t, th, 0.30, 2, 0.28, 13, 4.5)
                    - lump(t, th, 0.34, 82, 0.30, 10, 3.4)
                    - lump(t, th, 0.34, 160, 0.32, 11, 3)
                    + lump(t, th, 0.80, -8, 0.18, 6, 2)
                    + lump(t, th, 0.80, -26, 0.18, 6, 1.8)
                    + lump(t, th, 0.97, 150, 0.04, 24, 4)
                    + lump(t, th, 0.97, 40, 0.04, 22, 2.4)
                )
            elif name == "th":
                q = (
                    lump(t, th, 0.50, 8, 0.32, 24, 4)
                    + lump(t, th, 0.80, -38, 0.13, 26, 6)
                    + lump(t, th, 0.68, 52, 0.24, 28, 4.5)
                    - lump(t, th, 0.72, -14, 0.20, 10, 3.4)
                    - lump(t, th, 0.72, 28, 0.22, 10, 3.2)
                    - lump(t, th, 0.62, 90, 0.34, 12, 3.4)
                    + lump(t, th, 1.0, 0, 0.075, 38, 8)
                    - lump(t, th, 0.98, -62, 0.10, 24, 4)
                    - lump(t, th, 0.98, 62, 0.10, 24, 4)
                    - lump(t, th, 0.88, 0, 0.045, 44, 2.4)
                )
            else:
                q = (
                    lump(t, th, 0.02, 0, 0.07, 30, 5)
                    - lump(t, th, 0.09, -50, 0.06, 26, 2)
                    - lump(t, th, 0.09, 50, 0.06, 26, 2)
                    + lump(t, th, 0.14, 0, 0.045, 20, 3)
                    + lump(t, th, 0.33, 34, 0.22, 20, 4)
                    - lump(t, th, 0.38, 14, 0.30, 13, 2.8)
                    - lump(t, th, 0.38, 64, 0.30, 14, 3)
                    + lump(t, th, 0.28, -128, 0.17, 34, 7)
                    + lump(t, th, 0.25, 138, 0.16, 32, 6)
                    - lump(t, th, 0.30, 180, 0.20, 9, 4)
                    - lump(t, th, 0.50, -150, 0.05, 60, 3.2)
                    - lump(t, th, 0.46, 150, 0.05, 50, 3)
                    + lump(t, th, 0.78, 180, 0.18, 13, 4)
                    - lump(t, th, 0.80, 132, 0.18, 16, 3)
                    - lump(t, th, 0.80, -132, 0.18, 16, 3)
                    + lump(t, th, 0.98, 95, 0.045, 22, 5)
                    + lump(t, th, 0.96, -95, 0.045, 22, 5)
                    - lump(t, th, 0.60, 75, 0.3, 6, 1.6)
                )
            h += q * on * d
        # hands: knuckles, the cords to the wrist, the hollows between
        w = B["hand_" + s]
        for k, f in enumerate(("index", "middle", "ring", "pinky")):
            for m, (n, a) in enumerate((("01", 3.4), ("02", 2.6), ("03", 1.8))):
                if f"{f}_{n}_{s}" in B.at:
                    c = B[f"{f}_{n}_{s}"]
                    e = ((p - c) ** 2).sum(1)
                    h += a * np.exp(-e / (0.0095 if m == 0 else 0.0075) ** 2) - 0.8 * a * np.exp(-e / 0.018**2) * 0
            a = B[f"{f}_01_{s}"]
            v = a - w
            L = np.linalg.norm(v)
            v /= L
            r = p - w
            t = r @ v / L
            e = np.linalg.norm(r - np.outer(r @ v, v), axis=1)
            near = e < 0.05
            h += np.where(
                near,
                2.0
                * np.exp(-((np.maximum(0, np.hypot(np.maximum(0, e - 0.014), 0)) / 0.004) ** 2))
                * np.exp(-((e / 0.022) ** 2))
                * ease(0.15, 0.4, t)
                * ease(1.05, 0.8, t),
                0,
            )
        # collar bone, and the cord of the neck
        for a, b, r, A in (
            (B["clavicle_" + s] + [0, 0.004, 0.045], B["upperarm_" + s] + [0, 0.035, 0.012], 0.012, 4.5),
            (
                B["neck_01"] + [np.sign(B["clavicle_" + s][0]) * 0.018, -0.035, 0.055],
                B["head"] + [np.sign(B["clavicle_" + s][0]) * 0.068, 0.035, -0.012],
                0.014,
                2.8,
            ),
        ):
            v = b - a
            L = np.linalg.norm(v)
            v = v / L
            q = p - a
            t = q @ v / L
            e = np.linalg.norm(q - np.outer(np.clip(q @ v, 0, L), v), axis=1)
            m = ease(-0.05, 0.1, t) * ease(1.1, 0.9, t)
            h += d * A * m * (np.exp(-((e / r) ** 2)) - 0.55 * np.exp(-(((e - 2.3 * r) / (1.1 * r)) ** 2)))
    return h + o.get("torso", 0) * torso(p, B)


def ring(ph, f, y, s):
    """noise that closes round the body"""
    y = np.broadcast_to(y, ph.shape)
    return noise(np.stack([np.sin(ph) * f + 3.1, np.cos(ph) * f + 7.7, y], 1), s)


def swell(v, edge=0.35):
    """a noise value as a fold: a rounded crest, a tighter valley"""
    v = np.clip(v * 1.5, -1, 1)
    return np.where(v > 0, np.sin(v * np.pi / 2), -np.power(-v, 1 - edge))


@nb.njit(parallel=True, fastmath=True, cache=True)
def _creases(u, v, Q, amp, wid, per):
    """each crease is a drawn curve Q[i] (points along it): a narrow valley with a rounded crest along one side, tapering to nothing at both ends"""
    n = len(u)
    m, K = Q.shape[0], Q.shape[1]
    o = np.zeros(n, np.float32)
    lo = np.empty((m, 2))
    hi = np.empty((m, 2))
    for i in range(m):
        for c in range(2):
            lo[i, c] = Q[i, :, c].min() - 7 * wid[i]
            hi[i, c] = Q[i, :, c].max() + 7 * wid[i]
    for t in nb.prange(n):
        low = 0.0
        high = 0.0
        for i in range(m):
            y = v[t]
            if y < lo[i, 1] or y > hi[i, 1]:
                continue
            x = u[t]
            if per > 0:
                mid = (lo[i, 0] + hi[i, 0]) * 0.5
                x = x - per * np.floor((x - mid) / per + 0.5)
            if x < lo[i, 0] or x > hi[i, 0]:
                continue
            best = 1e9
            sd = 0.0
            al = 0.0
            for k in range(K - 1):
                ax = Q[i, k, 0]
                ay = Q[i, k, 1]
                bx = Q[i, k + 1, 0] - ax
                by = Q[i, k + 1, 1] - ay
                L = bx * bx + by * by
                f = ((x - ax) * bx + (y - ay) * by) / L
                f = min(max(f, 0.0), 1.0)
                dx = x - ax - f * bx
                dy = y - ay - f * by
                d = dx * dx + dy * dy
                if d < best:
                    best = d
                    al = (k + f) / (K - 1)
                    sd = 1.0 if bx * dy - by * dx > 0 else -1.0
            d = np.sqrt(best) / (wid[i] * (1.35 - 0.8 * al))
            tp = min(1.0, al * 7.0) * min(1.0, (1 - al) * 1.15)
            tp = tp * (2 - tp)
            a = amp[i] * tp
            q = sd * d
            low = min(low, -a * np.exp(-d * d))
            high = max(
                high, 0.62 * a * np.exp(-(((q - 2.3) / 1.7) ** 2)) + 0.30 * a * np.exp(-(((q + 2.6) / 1.6) ** 2))
            )
            low -= 0.25 * a * np.exp(-d * d)
        o[t] = low + high
    return o


def bend(a, b, sag, K=12):
    """a curve from a to b that bows sideways by sag"""
    a = np.asarray(a, float)
    b = np.asarray(b, float)
    d = b - a
    m = (a + b) / 2 + sag * np.array([-d[1], d[0]])
    t = np.linspace(0, 1, K)[:, None]
    return (1 - t) ** 2 * a + 2 * t * (1 - t) * m + t * t * b


def drawn(u, v, C, per):
    if not C:
        return np.zeros(len(u), "f4")
    return _creases(
        np.asarray(u, "f8"),
        np.asarray(v, "f8"),
        np.stack([c[0] for c in C]),
        np.array([c[1] for c in C], float),
        np.array([c[2] for c in C], float),
        float(per),
    )


RB = 0.16
RS = 0.055


def torso_creases(B, o, y0, rng, skirted):
    """where cloth on a body pulls: from under the arms to breast and belt, up from the belt, across the slack over it"""
    C = []
    A = B["upperarm_l"]
    yb = float(A[1]) - 0.095
    H = yb - y0
    for side in (-1, 1):
        for back in (0, 1):
            e = 1.16 if not back else np.pi - 1.16
            for i in range(4):  # fan from the armpit
                f = (i + rng.uniform(-0.25, 0.25)) / 3
                an = np.radians(28 - 88 * f)
                L = rng.uniform(0.07, 0.13) * (1.15 if i in (1, 2) else 0.85)
                x0 = side * (e * RB + rng.uniform(-0.006, 0.006))
                y = yb + rng.uniform(-0.015, 0.02) - 0.012 * i
                dx = -side * np.cos(an) * L * (1 if not back else -1)
                C.append(
                    (
                        bend(
                            (x0, y),
                            (x0 + dx, y + np.sin(an) * L),
                            side * rng.uniform(0.06, 0.2) * (1 if not back else -1),
                        ),
                        rng.choice([2.6, 4.2, 7.5], p=[0.4, 0.35, 0.25]) * rng.uniform(0.85, 1.15),
                        rng.uniform(0.0036, 0.0056),
                    )
                )
    n = 17
    ps = (np.arange(n) + rng.uniform(-0.33, 0.33, n)) * 2 * np.pi / n  # up from the belt, long and short
    for q in ps:
        L = min(H * 0.62, rng.choice([0.035, 0.055, 0.09, 0.13], p=[0.3, 0.3, 0.25, 0.15]) * rng.uniform(0.8, 1.2))
        C.append(
            (
                bend((q * RB, y0 + 0.004), (q * RB + rng.uniform(-0.35, 0.35) * L, y0 + L), rng.uniform(-0.15, 0.15)),
                rng.choice([3.0, 5.0, 8.0], p=[0.35, 0.35, 0.3]) * rng.uniform(0.85, 1.15),
                rng.uniform(0.0034, 0.0052),
            )
        )
    for i in range(int(o.get("swags", 5))):  # slack hanging over the belt, bowed like a smile
        q = rng.uniform(-np.pi, np.pi)
        L = rng.uniform(0.08, 0.16)
        y = y0 + rng.uniform(0.035, 0.10)
        C.append(
            (
                bend(
                    (q * RB - L / 2, y + rng.uniform(0.005, 0.03)),
                    (q * RB + L / 2, y + rng.uniform(0.005, 0.03)),
                    -rng.uniform(0.10, 0.22),
                ),
                rng.uniform(3, 6),
                rng.uniform(0.0040, 0.0056),
            )
        )
    for i in range(6):  # light drags across breast and back
        q = rng.uniform(-np.pi, np.pi)
        L = rng.uniform(0.06, 0.12)
        y = y0 + H * rng.uniform(0.4, 0.95)
        a = np.radians(rng.uniform(-50, 50))
        C.append(
            (
                bend((q * RB, y), (q * RB + L * np.cos(a), y + L * np.sin(a)), rng.uniform(-0.2, 0.2)),
                rng.uniform(2.4, 4),
                rng.uniform(0.0045, 0.0065),
            )
        )
    return C


def skirt_creases(o, y0, y1, rng):
    """down from the belt: a crowd of short gathers, some that run on toward the hem"""
    C = []
    n = 30
    D = y0 - y1
    for q in (np.arange(n) + rng.uniform(-0.35, 0.35, n)) * 2 * np.pi / n:
        L = min(D * 0.9, rng.choice([0.05, 0.09, 0.16, 0.30], p=[0.34, 0.30, 0.22, 0.14]) * rng.uniform(0.8, 1.25))
        C.append(
            (
                bend(
                    (q * RB + rng.uniform(-0.1, 0.1) * L * 0.3, y0 - L), (q * RB, y0 - 0.004), rng.uniform(-0.04, 0.04)
                )[::-1],
                rng.uniform(5, 8.5),
                rng.uniform(0.0034, 0.0052),
            )
        )
    return C


def sleeve_creases(L, rng, out):
    """across the arm: rings that start deep on the inside and run up and over, crossing in lozenges, thickest where the sleeve ends or the elbow bends"""
    C = []
    n = max(5, int(L / 0.021))
    for i in range(n):
        y = (i + 0.5 + rng.uniform(-0.3, 0.3)) / n * L
        c = np.radians(-95 + rng.uniform(-28, 28))
        w = np.radians(rng.uniform(75, 150))
        sl = (1 if i % 2 else -1) * rng.uniform(0.012, 0.034)
        g = 1 if rng.random() < 0.7 else -1
        a = (c - g * w * 0.35) * RS
        b = (c + g * w * 0.65) * RS
        C.append(
            (
                bend((a, y + sl * 0.3), (b, y - abs(sl) * 1.1), rng.uniform(-0.22, 0.22)),
                rng.uniform(5.5, 9),
                rng.uniform(0.0034, 0.0050),
            )
        )
    for i in range(4):  # down from the cap of the shoulder
        th = np.radians(rng.uniform(-10, 150))
        l = rng.uniform(0.05, 0.10)
        y = L * rng.uniform(0.05, 0.35)
        C.append(
            (
                bend((th * RS, y), ((th + rng.uniform(-0.3, 0.3)) * RS, min(L * 1.02, y + l)), rng.uniform(-0.2, 0.2)),
                rng.uniform(1.8, 3.6),
                rng.uniform(0.0045, 0.0062),
            )
        )
    return C


def folds(p, name, B, o, y0, seed, CR={}):
    """millimetres of cloth: the creases drawn by the rules above over a few broad swells"""
    low = bool(re.search("skirt|cloak", name))
    if "cloak" in name:
        # it hangs from the shoulders, and no belt gathers it
        y0 = float(B["neck_01"][1]) - 0.05
    k = o.get("creases", 1.0)
    axis = B["spine_02"]
    ph = np.arctan2(p[:, 0], p[:, 2] - axis[2])
    y = p[:, 1]
    wx = noise(p * [7, 5, 7], seed + 1)
    wy = noise(p * [6, 6, 6], seed + 2)
    arm = np.zeros(len(p), "f4")
    h = np.zeros(len(p), "f4")
    key = (seed, name)
    if key not in CR:
        r = np.random.default_rng(seed * 31 + len(name))
        y1 = float(y.min())
        c = {
            "t": [] if low else torso_creases(B, o, y0, r, False),
            "s": skirt_creases(o, y0, y1, r) if low or y1 < y0 - 0.12 else [],
        }
        for i, s in enumerate(("l", "r")):
            A, E = B["upperarm_" + s], B["lowerarm_" + s]
            t, th, rr, L = limb(p, A, E)
            m = (rr < 0.13) & (np.abs(p[:, 0]) > abs(A[0]))
            end = float(np.quantile(t[m], 0.995)) * L if m.sum() > 50 and not low else 0.0
            c[s] = sleeve_creases(end, r, 1) if end > 0.05 else []
        CR[key] = c
    c = CR[key]
    mx = 0.0045 * noise(p * [38, 38, 38], seed + 3)
    my = 0.0045 * noise(p * [34, 34, 34], seed + 4)
    if not low:
        for i, s in enumerate(("l", "r")):
            A, E = B["upperarm_" + s], B["lowerarm_" + s]
            sx = np.sign(A[0])
            t, th, r, L = limb(p, A, E)
            a = (
                ease(0.02, 0.30, t)
                * ease(0.19, 0.13, r)
                * ease(0.62, 0.95, np.abs(p[:, 0]) / abs(A[0]))
                * (p[:, 0] * sx > 0)
            )
            arm = np.maximum(arm, a)
            if c[s]:
                h += a * drawn(np.radians(th) * RS + mx, t * L + my, c[s], 2 * np.pi * RS)
            h += (
                a
                * 3.0
                * swell(line(t * L * 13 + 0.8 * np.sin(np.radians(th + 40)) + 0.9 * wx, th / 200 + 7, seed + 11 + i))
            )
        w = 1 - arm
        h += w * ease(-0.004, 0.004, y - y0) * drawn(ph * RB + mx, y + my, c["t"], 2 * np.pi * RB)
        h += (
            w
            * ease(y0 + 0.03, y0 + 0.15, y)
            * 2.6
            * swell(line(y * 7.5 + np.abs(p[:, 0]) * 9 * (1 if seed % 2 else -1) + 1.3 * wx, wy * 0.5, seed + 31))
        )
    dn = np.maximum(y0 - y, 0)
    w = 1 - arm
    if c["s"]:
        h += w * (y < y0) * drawn(ph * RB + mx * (0.4 + dn * 2), y + my, c["s"], 2 * np.pi * RB)
    h += (
        w
        * ease(0.03, 0.25, dn)
        * (15 if low else 13)
        * swell(ring(ph + 0.16 * wx * ease(0, 0.5, dn) + dn * 0.12 * np.sin(ph + seed), 2.3, dn * 0.45, seed + 61))
    )
    return k * h


def height(p, name, B, o, y0, seed):
    return muscle(p, B, o) * 1e-3 if name == "Character" else folds(p, name, B, o, y0, seed) * 1e-3


# ---- light ---------------------------------------------------------------------------------------------------------------
@nb.njit(fastmath=True, cache=True)
def _depth(d, u, v, occ, cell):
    a0 = b0 = 1e9
    a1 = b1 = -1e9
    for i in range(len(occ)):
        a = occ[i, 0] * u[0] + occ[i, 1] * u[1] + occ[i, 2] * u[2]
        b = occ[i, 0] * v[0] + occ[i, 1] * v[1] + occ[i, 2] * v[2]
        a0 = min(a0, a)
        a1 = max(a1, a)
        b0 = min(b0, b)
        b1 = max(b1, b)
    a0 -= 3 * cell
    b0 -= 3 * cell
    z = np.full((int((a1 - a0) / cell) + 5, int((b1 - b0) / cell) + 5), -9.0, np.float32)
    for i in range(len(occ)):
        a = int((occ[i, 0] * u[0] + occ[i, 1] * u[1] + occ[i, 2] * u[2] - a0) / cell)
        b = int((occ[i, 0] * v[0] + occ[i, 1] * v[1] + occ[i, 2] * v[2] - b0) / cell)
        q = occ[i, 0] * d[0] + occ[i, 1] * d[1] + occ[i, 2] * d[2]
        if q > z[a, b]:
            z[a, b] = q
    return z, a0, b0


@nb.njit(parallel=True, fastmath=True, cache=True)
def _look(d, u, v, P, z, a0, b0, cell, bias):
    o = np.empty(len(P), np.float32)
    w, h = z.shape
    for i in nb.prange(len(P)):
        a = min(max(int((P[i, 0] * u[0] + P[i, 1] * u[1] + P[i, 2] * u[2] - a0) / cell), 0), w - 1)
        b = min(max(int((P[i, 0] * v[0] + P[i, 1] * v[1] + P[i, 2] * v[2] - b0) / cell), 0), h - 1)
        o[i] = 1.0 if z[a, b] < P[i, 0] * d[0] + P[i, 1] * d[1] + P[i, 2] * d[2] + bias else 0.0
    return o


SEEN = {}


def shade_from(d, P, occ, cell=0.0035, bias=0.006):
    """1 where nothing stands between a point and direction d; what stands in the way is worked out once a direction and kept for the whole body"""
    d = np.asarray(d, float)
    d = d / np.linalg.norm(d)
    u = np.cross(d, [0.13, 0.2, 0.97])
    u /= np.linalg.norm(u)
    v = np.cross(d, u)
    key = (id(occ), tuple(np.round(d, 6)))
    if key not in SEEN:
        SEEN[key] = _depth(d, u, v, occ, cell)
    return _look(d, u, v, np.asarray(P, "f8"), *SEEN[key], cell, bias)


@nb.njit(parallel=True, fastmath=True, cache=True)
def _lay(P, N, C, CN, D, V, rank, near, inv, length, width):
    n = len(P)
    who = np.empty(n, np.int64)
    edge = np.zeros(n, np.float32)
    ac = np.empty(n, np.float32)
    for t in nb.prange(n):
        best = -1.0
        r_ = inv[t]
        w = near[r_, 0]
        e_ = 0.0
        for i in range(near.shape[1]):
            q = near[r_, i]
            if rank[q] <= best:
                continue
            if N[t, 0] * CN[q, 0] + N[t, 1] * CN[q, 1] + N[t, 2] * CN[q, 2] < 0.35:
                continue
            a = P[t, 0] - C[q, 0]
            b = P[t, 1] - C[q, 1]
            c = P[t, 2] - C[q, 2]
            x = (a * D[q, 0] + b * D[q, 1] + c * D[q, 2]) / length
            y = (a * V[q, 0] + b * V[q, 1] + c * V[q, 2]) / width
            e = x * x + y * y * (1 + 0.35 * x)
            if e < 1:
                best = rank[q]
                w = q
                e_ = 1 - np.sqrt(max(e, 0.0))
        who[t] = w
        edge[t] = e_
        ac[t] = ((P[t, 0] - C[w, 0]) * V[w, 0] + (P[t, 1] - C[w, 1]) * V[w, 1] + (P[t, 2] - C[w, 2]) * V[w, 2]) / width
    return who, edge, ac


def strokes(P, N, dirn, length, width, rng, step, k=44, stray=0.16):
    """each texel takes its colour from the heart of the stroke lying on top of it"""
    n = len(P)
    pick = rng.permutation(n)[: int(3e6)]
    c = np.floor(P[pick] / step).astype("i8")
    _, first = np.unique(c @ np.array([73856093, 19349663, 83492791]), return_index=True)
    s = pick[first]
    C = P[s]
    CN = N[s]
    # which strokes are near changes slowly: ask once for each small cell
    cell = np.floor(P / (step * 0.45)).astype("i4")
    cell -= cell.min(0)
    w = cell.max(0).astype("i8") + 1
    key = (cell[:, 0].astype("i8") * w[1] + cell[:, 1]) * w[2] + cell[:, 2]
    _, f, inv = np.unique(key, return_index=True, return_inverse=True)
    _, near = cKDTree(C).query(P[f], k=min(k, len(C)), workers=6)
    near = near.astype("i4")
    D = dirn[s]
    a = rng.normal(0, stray, len(s))[:, None]
    D = unit(D * np.cos(a) + np.cross(CN, D) * np.sin(a))
    V = np.cross(CN, D)
    who, edge, y = _lay(
        P.astype("f4"),
        N.astype("f4"),
        C.astype("f4"),
        CN.astype("f4"),
        D.astype("f4"),
        V.astype("f4"),
        rng.random(len(s)).astype("f4"),
        near,
        inv.astype("i4"),
        length,
        width,
    )
    return s[who], edge, line(y * 5.5 + who * 3.7, who * 0.37, 5)


def spread(v, on, sg):
    """a blur that knows where the picture is"""
    w = np.maximum(gaussian_filter(on, sg), 1e-3)
    return np.stack([gaussian_filter(v[..., c] * on, sg) / w for c in range(v.shape[-1])], -1)


@nb.njit(parallel=True, fastmath=True, cache=True)
def _along(T, on, D, n, sig):
    """each texel takes the mean of what lies ahead and behind it along D (texels per step)"""
    h, w = T.shape
    o = T.copy()
    for y in nb.prange(h):
        for x in range(w):
            if not on[y, x]:
                continue
            s = T[y, x]
            W = 1.0
            for g in (-1.0, 1.0):
                a = float(x)
                b = float(y)
                dx = D[y, x, 0] * g
                dy = D[y, x, 1] * g
                for i in range(1, n + 1):
                    a += dx
                    b += dy
                    i0 = int(a + 0.5)
                    j0 = int(b + 0.5)
                    if i0 < 0 or j0 < 0 or i0 >= w or j0 >= h or not on[j0, i0]:
                        break
                    q = np.exp(-0.5 * (i / sig) ** 2)
                    s += q * T[j0, i0]
                    W += q
                    ex = D[j0, i0, 0]
                    ey = D[j0, i0, 1]
                    if ex * dx + ey * dy < 0:
                        ex = -ex
                        ey = -ey
                    dx = ex
                    dy = ey
            o[y, x] = s / W
    return o


def flow(tone, p, n, lead, k, S, reach, prior, near=0.006):
    """the way each shadow edge runs, or the lead where there is none, and the tone smoothed along it"""
    on = np.zeros(S * S, "f4")
    on[k] = 1
    on = on.reshape(S, S)
    put = lambda v: (lambda g: (g.__setitem__(k, v), g.reshape((S, S) + v.shape[1:]))[1])(
        np.zeros((S * S,) + v.shape[1:], "f4")
    )
    T = put(tone)
    P = put(p.astype("f4"))
    T1 = spread(T[..., None], on, 1.0)[..., 0]

    def d(v, ax):
        a = np.roll(v, -1, ax) - v
        b = v - np.roll(v, 1, ax)
        ea = on * np.roll(on, -1, ax)
        eb = on * np.roll(on, 1, ax)
        if v.ndim > 2:
            ea = ea[..., None]
            eb = eb[..., None]
        return (a * ea + b * eb) / np.maximum(ea + eb, 1)

    Pu, Pv = d(P, 1), d(P, 0)
    Tu, Tv = d(T1, 1), d(T1, 0)
    E = (Pu * Pu).sum(-1) + 1e-12
    F = (Pu * Pv).sum(-1)
    G = (Pv * Pv).sum(-1) + 1e-12
    det = np.maximum(E * G - F * F, 1e-16)
    g = ((G * Tu - F * Tv) / det)[..., None] * Pu + ((E * Tv - F * Tu) / det)[..., None] * Pv
    gl = np.linalg.norm(g, axis=-1, keepdims=True)
    g = g / np.maximum(gl, 1e-6) * np.minimum(gl, 60.0)
    px = float(np.median(np.sqrt(np.sqrt(det[on > 0]))))
    M = np.stack([g[..., a] * g[..., b] for a, b in ((0, 0), (0, 1), (0, 2), (1, 1), (1, 2), (2, 2))], -1)
    M = spread(M, on, near / px).reshape(-1, 6)[k]
    e1 = unit(lead - (lead * n).sum(1, keepdims=True) * n)
    e2 = np.cross(n, e1)
    mv = lambda v: np.stack(
        [
            M[:, 0] * v[:, 0] + M[:, 1] * v[:, 1] + M[:, 2] * v[:, 2],
            M[:, 1] * v[:, 0] + M[:, 3] * v[:, 1] + M[:, 4] * v[:, 2],
            M[:, 2] * v[:, 0] + M[:, 4] * v[:, 1] + M[:, 5] * v[:, 2],
        ],
        1,
    )
    m1 = mv(e1)
    a = (m1 * e1).sum(1)
    b = (m1 * e2).sum(1)
    c = (mv(e2) * e2).sum(1) + prior
    th = 0.5 * np.arctan2(2 * b, a - c) + np.pi / 2
    D = e1 * np.cos(th)[:, None] + e2 * np.sin(th)[:, None]
    D = D * np.where((D * e1).sum(1, keepdims=True) < 0, -1, 1)
    D3 = put(D.astype("f4"))
    du = (D3 * Pu).sum(-1)
    dv = (D3 * Pv).sum(-1)
    st = np.stack([(G * du - F * dv) / det, (E * dv - F * du) / det], -1)
    L = np.linalg.norm(st, axis=-1, keepdims=True)
    mm = 1 / np.maximum(L, 1e-6)
    st = (st * mm).astype("f4")
    px1 = float(np.median(mm[on > 0]))
    q = max(2, int(reach / px1))
    out = _along(T, on > 0, st, q, q / 2.0)
    return out.reshape(-1)[k], D.astype("f4"), px


@nb.njit(parallel=True, fastmath=True, cache=True)
def _soft(P, U, G, near, sa, sc):
    """x and z of each vertex from a straight line fitted through its neighbours along the pattern's own down"""
    o = P.copy()
    for i in nb.prange(len(P)):
        W = S = SS = 0.0
        A = np.zeros(2)
        B = np.zeros(2)
        for k in range(near.shape[1]):
            q = near[i, k]
            du = U[q, 0] - U[i, 0]
            dv = U[q, 1] - U[i, 1]
            a = du * G[i, 0] + dv * G[i, 1]
            c = du * G[i, 1] - dv * G[i, 0]
            w = np.exp(-0.5 * ((a / sa) ** 2 + (c / sc) ** 2))
            W += w
            S += w * a
            SS += w * a * a
            for t in range(2):
                A[t] += w * P[q, 2 * t]
                B[t] += w * a * P[q, 2 * t]
        det = SS * W - S * S
        for t in range(2):
            o[i, 2 * t] = (SS * A[t] - S * B[t]) / det if det > 1e-4 * W * W * sa * sa else A[t] / W
    return o


def normals(P, I):
    f = np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]])
    n = np.zeros_like(P)
    [np.add.at(n, I[:, c], f) for c in range(3)]
    return unit(n)


def pleats(P, I, N0, uv, y0, sa=0.032, sc=0.0036, turns=3):
    """cloth below the belt drawn smooth along its folds, measured on the flat pattern so one fold never pulls on the next: the settled drape leaves its triangles as teeth on every pleat edge"""
    _, f, inv = np.unique(np.round(P, 5), axis=0, return_index=True, return_inverse=True)
    inv = inv.ravel()
    wn = np.bincount(inv).astype(float)
    weld = lambda v: np.stack([np.bincount(inv, v[:, c]) / wn for c in range(3)], 1)
    e = np.concatenate([I[:, [0, 1]], I[:, [1, 2]]])
    U = uv * np.median(
        np.linalg.norm(P[e[:, 0]] - P[e[:, 1]], axis=1)
        / np.maximum(np.linalg.norm(uv[e[:, 0]] - uv[e[:, 1]], axis=1), 1e-9)
    )
    a = U[I[:, 1]] - U[I[:, 0]]
    b = U[I[:, 2]] - U[I[:, 0]]
    ya = P[I[:, 1], 1] - P[I[:, 0], 1]
    yb = P[I[:, 2], 1] - P[I[:, 0], 1]
    d = a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0]
    d = np.where(np.abs(d) < 1e-10, 1e-10, d)
    g = np.stack([(ya * b[:, 1] - yb * a[:, 1]) / d, (yb * a[:, 0] - ya * b[:, 0]) / d], 1) * np.abs(d)[:, None]
    G = np.zeros((len(P), 2))
    [np.add.at(G, I[:, c], g) for c in range(3)]
    tr = cKDTree(U)
    _, wide = tr.query(U, k=60, workers=6)
    G = unit(G[wide].sum(1))
    _, near = tr.query(U, k=260, workers=6)
    t = inv[I]
    t = t[(t[:, 0] != t[:, 1]) & (t[:, 1] != t[:, 2]) & (t[:, 0] != t[:, 2])]
    amt = ease(y0 - 0.01, y0 - 0.09, P[:, 1])[:, None]
    p = P.astype("f8")
    for _ in range(turns):
        p = p + (_soft(p, U, G, near, sa, sc) - p) * amt
        p = weld(p)[inv]
    q = weld(p)
    n = normals(q, t)
    sg = np.sign((n[inv] * N0).sum())
    return p, unit(N0 * (1 - amt) + n[inv] * sg * amt)


def follow(P, I, uv, J, w, nj, y0, reach=0.014, turns=3):
    """which bones hanging cloth follows, changing gently across it: the fifth strongest is taken off the other four, so none is ever dropped at a stroke"""
    from scipy.sparse import csr_matrix

    n = len(P)
    _, inv = np.unique(np.round(P, 5), axis=0, return_inverse=True)
    inv = inv.ravel()
    wn = np.bincount(inv).astype(float)
    e = np.concatenate([I[:, [0, 1]], I[:, [1, 2]]])
    U = uv * np.median(
        np.linalg.norm(P[e[:, 0]] - P[e[:, 1]], axis=1)
        / np.maximum(np.linalg.norm(uv[e[:, 0]] - uv[e[:, 1]], axis=1), 1e-9)
    )
    D = csr_matrix((w.ravel(), (np.repeat(np.arange(n), J.shape[1]), J.ravel())), (n, nj)).toarray()
    d, q = cKDTree(U).query(U, k=40, workers=6)
    g = np.exp(-0.5 * (d / reach) ** 2)
    A = csr_matrix(((g / g.sum(1, keepdims=True)).ravel(), (np.repeat(np.arange(n), 40), q.ravel())), (n, n))
    We = csr_matrix((1 / wn[inv], (inv, np.arange(n))), (len(wn), n))
    amt = ease(y0 - 0.01, y0 - 0.09, P[:, 1])[:, None]
    for _ in range(turns):
        D = D + (A @ D - D) * amt
        D = (We @ D)[inv]
    o = np.argsort(-D, 1)[:, :5]
    t = np.take_along_axis(D, o, 1)
    t = np.maximum(t[:, :4] - t[:, 4:5] * np.minimum(1, amt * 4), 0)
    t /= t.sum(1, keepdims=True)
    return o[:, :4], t


def mend(v, p, n, k, S, reach=0.006):
    """cloth cut for the picture meets again on the body: near a cut, both sides take their shared mean"""
    on = np.zeros(S * S, bool)
    on[k] = True
    on = on.reshape(S, S)
    d = distance_transform_edt(on).ravel()[k]
    near = np.nonzero(d <= 6)[0]
    src = near[::3]
    tr = cKDTree(p[src])
    q, w = tr.query(p[near], k=24, workers=6)
    g = np.exp(-((q / (reach * 0.45)) ** 2)) * ((n[src][w] * n[near][:, None]).sum(-1) > 0.5) + 1e-9
    m = (v[src][w] * g).sum(1) / g.sum(1)
    a = np.clip((6 - d[near]) / 5, 0, 1)
    o = v.copy()
    o[near] = v[near] * (1 - a) + m * a
    return o


def srgb(c):
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * np.power(np.maximum(c, 0), 1 / 2.4) - 0.055)


def paint(alb, t, kind, o, spec, bounce, cool):
    """a tone 0..1 over a pigment: deep, half-tone, light, highlight, each with its own colour"""
    a = np.clip(alb, 0.012, 0.97)
    L = lum(a)[:, None]
    t = t[:, None]
    if kind == "skin":
        fair = np.clip((float(L.mean()) - 0.12) / 0.35, 0, 1)
        deep = np.power(a, 1.5 - 0.25 * fair) * (0.17 + 0.17 * fair) * np.array([1.18, 0.76, 0.72])
        half = np.power(a, 1.15) * (0.68 + 0.08 * fair) * np.array([1.12, 0.85, 0.76])
        # `lift_skin`: how far light bleaches it
        lift = o.get("lift_skin", 1.0)
        lite = a + (1 - a) * np.array([0.30, 0.215, 0.15]) * (0.55 + 0.6 * L) * lift
        top = lite + (1 - lite) * np.array([0.50, 0.40, 0.30]) * lift
    else:
        # each pigment of a patterned cloth is lit as its own dye
        m = a.max(1, keepdims=True)
        pale = 1 - ease(0.12, 0.2, m - a.min(1, keepdims=True))
        blue = ease(-0.03, 0.03, a[:, 2:] - a[:, :1])
        cold = np.array([1.10, 0.88, 0.86]) * (1 - blue) + np.array([0.80, 0.90, 1.16]) * blue
        cold = cold * (1 - pale) + np.array([1.16, 0.90, 0.80]) * pale
        deep = np.power(a, 1.32) * (0.29 + 0.01 * pale) * cold
        half = (
            np.power(a, 1.2)
            * (0.66 + 0.04 * pale)
            * (np.array([0.96, 0.97, 1.03]) * (1 - pale) + np.array([1.04, 0.96, 0.93]) * pale)
        )
        dye = np.clip(a / m, 0.25, 1) * (1 - 0.45 * pale) + 0.45 * pale
        # `lift`: how far light bleaches a dye; black leather keeps its black
        dye = dye * o.get("lift", 1.0)
        lite = a + (1 - a) * np.array([0.26, 0.245, 0.19]) * (0.35 + 0.8 * L) * dye * (0.74 + 0.26 * pale)
        top = lite + (1 - lite) * np.array([0.46, 0.43, 0.34]) * (0.45 * o.get("lift", 1.0) + 0.55 * dye)
    s = [0, 0.40, 0.72, 1.0]
    c = [deep, half, lite, top]
    r = np.zeros_like(a)
    for i in range(3):
        f = ease(s[i], s[i + 1], t) if i != 1 else np.clip((t - s[1]) / (s[2] - s[1]), 0, 1)
        m = (t >= s[i]) & ((t < s[i + 1]) | (i == 2))
        r = np.where(m, c[i] * (1 - f) + c[i + 1] * f, r)
    r = r + bounce[:, None] * np.array([0.16, 0.075, 0.03]) * (0.4 + L)
    r = r + (1 - r) * spec[:, None] * (np.array([0.62, 0.44, 0.30]) if kind == "skin" else np.array([0.35, 0.33, 0.27]))
    return np.clip(r, 0, 1)


def scarred(a, p, B, way):
    """an old cut across the face, through the points of `way`, in half the distance between the eyes from between them"""
    eye = B["eye.L"]
    q = (p[:, :2] - [0, eye[1]]) / abs(eye[0])
    far = np.full(len(p), 9.0)
    for u, v in zip(np.array(way[:-1], float), np.array(way[1:], float)):
        t = np.clip(((q - u) @ (v - u)) / ((v - u) @ (v - u)), 0, 1)
        far = np.minimum(far, np.linalg.norm(q - u - t[:, None] * (v - u), axis=1))
    far = np.where(p[:, 2] > eye[2] - 0.01, far, 9)[:, None]
    skin = np.median(a[far[:, 0] < 0.4], 0)
    line, lip = np.exp(-((far / 0.05) ** 2)), np.exp(-(((far - 0.1) / 0.045) ** 2))
    return a * (1 - 0.25 * lip) * (1 - line) + (0.5 * skin + [0.42, 0.32, 0.27]) * line


def daubed(a, p, B, o):
    """paint drawn on the skin with two fingers, along the same sort of ways as a scar and the same on both sides of the face"""
    eye = B["eye.L"]
    q = np.stack([np.abs(p[:, 0]), p[:, 1] - eye[1]], 1) / abs(eye[0])
    far = np.full(len(p), 9.0)
    for way in o["ways"]:
        for u, v in zip(np.array(way[:-1], float), np.array(way[1:], float)):
            t = np.clip(((q - u) @ (v - u)) / ((v - u) @ (v - u)), 0, 1)
            far = np.minimum(far, np.linalg.norm(q - u - t[:, None] * (v - u), axis=1))
    far = np.where(p[:, 2] > eye[2] - 0.05, far, 9) + 0.05 * noise(p * 160, 91)
    k = ease(o.get("wide", 0.17), 0.6 * o.get("wide", 0.17), far) * ease(-0.55, 0.15, noise(p * [420, 90, 420], 92))
    return a * (1 - 0.88 * k[:, None]) + 0.88 * k[:, None] * np.array([int(o["color"][i : i + 2], 16) / 255 for i in (1, 3, 5)])


def deathly(a, p, B, o):
    """a face that is not alive: `lips` in that colour, and `sunk` the colour round the eyes, in the cheeks and at the temples"""
    dye = lambda c: np.array([int(c[i : i + 2], 16) for i in (1, 3, 5)], "f4") / 255
    eye = B["eye.L"]
    # in half the distance between the eyes, so it fits any face
    x, y = np.abs(p[:, 0]) / abs(eye[0]), (p[:, 1] - eye[1]) / abs(eye[0])
    face = ease(-4.6, -3.9, y) * (x < 4)
    if "sunk" in o:
        place = lambda u, v, w, h, lean=0: np.exp(-((((x - u) + lean * (y - v)) / w) ** 2 + ((y - v) / h) ** 2))
        k = np.maximum(0.75 * place(1, -0.12, 0.62, 0.5), np.maximum(0.55 * place(1.5, -1.65, 0.34, 0.8, 0.35), 0.4 * place(2.0, 0.9, 0.4, 0.6)))
        k = (k * face * ease(0.2, 0.5, lum(a)))[:, None]
        a = a * (1 - k) + a * dye(o["sunk"]) * 1.25 * k
    if "lips" in o:
        k = (ease(0.12, 0.2, a[:, 0] - a[:, 1]) * face * ease(-1.0, -1.3, y) * ease(1.3, 1.0, x))[:, None]
        a = a * (1 - k) + k * dye(o["lips"]) * (0.7 + 0.3 * lum(a) / 0.5)[:, None]
    return a


def mirrored(Ng, soft):
    """what a beaten plate shows, 0..1: the bright sky in what faces up, a dark horizon across it, the warm ground below, and
    its edges rubbed bright; `soft` is the face around each place"""
    eye = np.array([0, 0.12, 1.0]) * np.where(Ng[:, 2:] < 0, -1, 1) + Ng * [0.9, 0, 0]
    eye = unit(eye)
    up = 2 * (Ng * eye).sum(1) * Ng[:, 1] - eye[:, 1]
    t = np.interp(up, [-1, -0.45, -0.12, 0.02, 0.16, 0.5, 1], [0.34, 0.46, 0.38, 0.24, 0.52, 0.72, 0.95])
    edge = (Ng - soft) @ np.array([-0.35, 0.8, 0.3])
    return np.clip(t + 0.9 * np.clip(edge, -0.3, 0.45), 0, 1)


def steel(a, t, p, seed):
    """a tone over plate: cold in the dark and near white in the light, mottled by the forge, with scratches and a little rust"""
    k = (a / max(float(lum(a).mean()), 1e-3)) * np.clip(float(lum(a).mean()) / 0.27, 0.5, 1.5)
    stops = np.array([[0.030, 0.031, 0.036], [0.155, 0.16, 0.18], [0.36, 0.37, 0.39], [0.74, 0.745, 0.74]])
    m = noise(p * 26, seed + 71)
    n = noise(p * 75, seed + 72)
    t = np.clip(t + 0.07 * m + 0.05 * n, 0, 1)
    c = np.stack([np.interp(t, [0, 0.34, 0.66, 1], stops[:, i]) for i in range(3)], 1) * k
    hue = noise(p * 17, seed + 73)[:, None]
    c = c * (1 + np.clip(hue, 0, 1) * [-0.07, 0.03, -0.02] + np.clip(-hue, 0, 1) * [0.07, 0.01, -0.06])
    cut = line(noise(p * 21, seed + 74) * 3.4 + p[:, 1] * 9, p[:, 0] * 4, seed + 75)
    cut = ease(0.90, 0.97, np.abs(cut) / max(float(np.abs(cut).max()), 1e-3)) * (noise(p * 33, seed + 76) > 0.12)
    c = c * (1 - 0.62 * cut[:, None])
    rust = ease(0.42, 0.66, noise(p * 48, seed + 77) * 0.7 + noise(p * 130, seed + 78) * 0.45)[:, None] * 0.75
    return np.clip(c * (1 - rust) + np.array([0.20, 0.072, 0.032]) * (0.35 + 1.1 * t[:, None]) * rust, 0, 1)


def hair(parts, B, W, j, b, occ, seed, o, sheen=1.0):
    """the head's hair as one painted mass: a picture laid on the head like a cap, its strands following the locks, lit from above with a band of sheen; the locks themselves drawn in toward one smooth outline"""
    H = [q for q in parts if q["n"] in ("hair.main", "hair.scalp")]
    curly = len(H) == 1
    S = 1024
    R0 = 0.46
    c = B["head"] + [0, 0.085, 0.005]
    M = H[0]["M"][0]
    mv = lambda x: (x - H[0]["P"][0]) @ M.T + H[0]["X"][0]

    def flat(d):
        th = np.arccos(np.clip(d[:, 1], -1, 1))
        ph = np.arctan2(d[:, 0], d[:, 2])
        return np.stack([0.5 + R0 * th / np.pi * np.sin(ph), 0.5 + R0 * th / np.pi * np.cos(ph)], 1)

    out = np.zeros((256, 256))
    vec = np.zeros((256, 256, 3))
    on = np.zeros((256, 256))
    lay = H[0] if curly else next(q for q in H if q["n"] == "hair.main")
    near_ = lambda P: P[:, 1] > c[1] - 0.17
    # the outline: how far the hair stands out each way
    T = lay["P"][lay["I"]]
    ok = near_(T.mean(1))
    T = T[ok]
    g = np.random.default_rng(1)
    w = g.dirichlet([1, 1, 1], (len(T), 24))
    X = np.einsum("tkc,tcd->tkd", w, T).reshape(-1, 3)
    r = np.linalg.norm(X - c, axis=1)
    uv = (flat((X - c) / r[:, None]) * 256).astype(int)
    np.maximum.at(out, (uv[:, 1], uv[:, 0]), r)
    on = out > 0
    u = lay["uv"][lay["I"][ok]].astype(float)
    e1 = T[:, 1] - T[:, 0]
    e2 = T[:, 2] - T[:, 0]
    d1 = u[:, 1] - u[:, 0]
    d2 = u[:, 2] - u[:, 0]
    det = d1[:, 0] * d2[:, 1] - d2[:, 0] * d1[:, 1]
    det = np.where(np.abs(det) < 1e-9, 1e9, det)
    dv = unit((-e1 * d2[:, :1] + e2 * d1[:, :1]) / det[:, None])
    dv = np.repeat(dv, 24, 0)
    hit = r > out[uv[:, 1], uv[:, 0]] - 0.004
    [np.add.at(vec[..., a], (uv[hit, 1], uv[hit, 0]), dv[hit, a]) for a in range(3)]
    ix = distance_transform_edt(~on, return_distances=False, return_indices=True)
    out = out[ix[0], ix[1]]
    vec = vec[ix[0], ix[1]]
    from scipy.ndimage import maximum_filter

    env = gaussian_filter(out, 9.0) if curly else gaussian_filter(maximum_filter(out, 5), 2.6)
    vec = np.stack([gaussian_filter(vec[..., a], 2.2) for a in range(3)], -1)
    from scipy.ndimage import map_coordinates

    at = lambda G, q: map_coordinates(G, [q[:, 1] * 256 - 0.5, q[:, 0] * 256 - 0.5], order=1, mode="nearest")
    # the picture's sheet
    yy, xx = np.mgrid[0:S, 0:S]
    q = np.stack([(xx + 0.5) / S, (yy + 0.5) / S], -1).reshape(-1, 2)
    z = (q - 0.5) / R0 * np.pi
    th = np.linalg.norm(z, axis=1)
    k = np.nonzero(th < np.pi * 0.97)[0]
    z = z[k]
    th = th[k]
    sn = np.sin(th) / np.maximum(th, 1e-6)
    d = np.stack([z[:, 0] * sn, np.cos(th), z[:, 1] * sn], 1)
    p = c + d * at(env, q[k])[:, None]
    Pm = np.zeros((S, S, 3))
    Pm.reshape(-1, 3)[k] = p
    n = unit(np.cross(np.gradient(Pm, axis=0), np.gradient(Pm, axis=1)).reshape(-1, 3)[k])
    n *= np.sign((n * d).sum(1, keepdims=True))
    n = np.where(np.isfinite(n), n, d)
    if curly:
        f = o.get("curl", 85.0)
        e = 0.05
        a = noise(p * f * 0.55, seed + 1) * 2.6 * np.pi
        e1 = unit(np.cross(d, [0.3, 0.2, 0.93]))
        D = e1 * np.cos(a)[:, None] + np.cross(d, e1) * np.sin(a)[:, None]
    else:
        D = np.stack([at(vec[..., a], q[k]) for a in range(3)], 1)
    D = unit(D - (D * n).sum(1, keepdims=True) * n)
    # its steps on the picture, for drawing along
    im = lambda v: (lambda g_: (g_.__setitem__(k, v), g_.reshape((S, S) + v.shape[1:]))[1])(
        np.zeros((S * S,) + v.shape[1:], "f4")
    )
    Pu = np.gradient(Pm, axis=1)
    Pv = np.gradient(Pm, axis=0)
    D3 = im(D.astype("f4"))
    E = (Pu * Pu).sum(-1) + 1e-12
    F = (Pu * Pv).sum(-1)
    G = (Pv * Pv).sum(-1) + 1e-12
    dt = np.maximum(E * G - F * F, 1e-16)
    du = (D3 * Pu).sum(-1)
    dw = (D3 * Pv).sum(-1)
    st = np.stack([(G * du - F * dw) / dt, (E * dw - F * du) / dt], -1)
    L = np.linalg.norm(st, axis=-1, keepdims=True)
    st = (st / np.maximum(L, 1e-6)).astype("f4")
    live = np.zeros(S * S, bool)
    live[k] = True
    live = live.reshape(S, S)
    g = np.random.default_rng(seed)

    def strands(size, reach):
        w = gaussian_filter(g.normal(size=(S, S)), size).astype("f4")
        w = _along(w, live, st, reach, reach / 2.0)
        return (w / w[live].std()).reshape(-1)[k]

    X = mv(p)
    Nn = n @ M.T
    Dw = D @ M.T
    sky = np.zeros(len(k))
    GA = np.pi * (3 - 5**0.5)
    body = occ
    for i in range(20):
        y = 1 - (i + 0.5) / 20 * 1.1
        rr = np.sqrt(max(0, 1 - y * y))
        v = np.array([rr * np.cos(i * GA), y, rr * np.sin(i * GA)])
        sky += np.maximum(Nn @ v, 0) * shade_from(v, X + Nn * 0.012, body, bias=0.012) / 7.5
    fine, mid, lock = (
        (strands(0.7, 14), strands(1.6, 20), strands(4.0, 34))
        if curly
        else (strands(0.75, 60), strands(1.8, 70), strands(5.5, 90))
    )
    K = unit(
        np.stack(
            [
                np.full(len(k), -0.24),
                np.full(len(k), 0.86),
                0.46 * np.sign(Nn[:, 2]) * np.minimum(1, np.abs(Nn[:, 2]) * 3),
            ],
            1,
        )
    )
    V = unit(Nn * [1, 0.35, 1])
    Hh = unit(K + V)
    lit = np.clip((Nn * K).sum(1) * 0.75 + 0.25, 0, 1)
    td = (Dw * Hh).sum(1) + 0.045 * mid + 0.05 * lock
    band = np.power(np.maximum(0, 1 - td * td), 22 if not curly else 9) * np.clip((Nn * Hh).sum(1), 0, 1) ** 3
    tone = (
        0.10
        + 0.34 * lit
        + 0.24 * np.clip(sky, 0, 1.1)
        + (0.085 * lock + 0.06 * mid + 0.045 * fine) * (1.15 if curly else 1.0)
        + band * (0.30 + 0.10 * mid + 0.06 * fine) * sheen * np.clip(sky * 1.3, 0, 1)
    )
    tone = np.clip(tone, 0, 1.02)
    who, edge, br = strokes(
        p,
        n,
        D.astype("f4"),
        0.030 if not curly else 0.008,
        0.0021 if not curly else 0.0022,
        g,
        0.0034 if not curly else 0.003,
        stray=0.07,
    )
    cover = 0.55 * np.clip(0.5 + edge * 1.1 + 0.3 * br, 0, 1)
    tone = tone * (1 - cover) + (tone[who] + 0.05 * h3(who, who * 0, who * 0, 3)) * cover
    m = j["materials"][lay["p"]["material"]]
    fac = np.array(m["pbrMetallicRoughness"].get("baseColorFactor", [1, 1, 1, 1])[:3])
    C = acc(j, b, lay["p"]["attributes"]["COLOR_0"]).astype("f8")
    full = (
        np.iinfo(CT[j["accessors"][lay["p"]["attributes"]["COLOR_0"]]["componentType"]]).max if C.max() > 1.01 else 1.0
    )
    base = srgb(np.clip(fac * (C[:, :3] / full).max(0) * 0.52, 0, 1))
    base = np.array(o.get("hair", base), float)
    Lb = float(lum(base))
    a = np.clip(base * (1 + 0.10 * h3(who, who * 0, who * 0, 9)[:, None] * np.array([1, 0.2, -1.0])), 0.012, 1)
    dark = Lb < 0.2
    # fair hair takes a golden light, red hair a coppery one
    red = float(ease(1.7, 2.6, base[0] / max(base[1], 1e-3)))
    gold = np.array([0.30, 0.235, 0.085]) * (1 - red) + np.array([0.27, 0.13, 0.05]) * red
    glint = np.array([0.52, 0.44, 0.22]) * (1 - red) + np.array([0.48, 0.30, 0.15]) * red
    deep = np.power(a, 1.25) * (0.34 if not dark else 0.45) * np.array([1.05, 0.92, 0.85])
    half = a * (0.78 if not dark else 0.8) * (np.array([1.06, 0.97, 0.80]) if not dark else 1)
    lite = a + (1 - a) * (gold if not dark else np.array([0.062, 0.057, 0.058]))
    top = lite + (1 - lite) * (glint if not dark else np.array([0.165, 0.175, 0.20]))
    t = tone[:, None]
    col = np.zeros_like(a)
    ss = [0, 0.34, 0.66, 1.0]
    cc = [deep, half, lite, top]
    for i in range(3):
        f = np.clip((t - ss[i]) / (ss[i + 1] - ss[i]), 0, 1)
        col = np.where((t >= ss[i]) | (i == 0), cc[i] * (1 - f) + cc[i + 1] * f, col)
    pic = np.zeros((S * S, 3))
    pic[k] = np.clip(col, 0, 1)
    pic = pic.reshape(S, S, 3)
    pic = Image.fromarray((np.clip(pic, 0, 1) * 255 + 0.5).astype("u1"))
    new = []
    for q in H:
        P = q["P"]
        r = np.linalg.norm(P - c, axis=1)
        dr = (P - c) / r[:, None]
        e = at(env, flat(dr))
        on_ = ease(c[1] - 0.19, c[1] - 0.15, P[:, 1])
        deepness = np.clip(e - r, -0.02, 0.03)
        if q is lay:
            k_ = o.get("smooth", 0.85 if curly else 0.62)
            r2 = r + (e - r).clip(-0.03, 0.017 if not curly else 0.03) * k_ * on_ * ease(
                0.004, 0.012, np.abs(e - r) + 0.008
            )
            P2 = c + dr * r2[:, None]
        else:
            P2 = P
        if curly:
            # the cap's edge lies down on the skin, so no daylight shows between hair and temple
            _, wi = np.unique(np.round(P, 5), axis=0, return_inverse=True)
            wi = wi.ravel()
            t_ = wi[q["I"]]
            e_ = np.sort(np.concatenate([t_[:, [0, 1]], t_[:, [1, 2]], t_[:, [2, 0]]]), 1)
            u_, c_ = np.unique(e_, axis=0, return_counts=True)
            rim = np.isin(wi, u_[c_ == 1].ravel())
            sk = next(x for x in parts if x["n"] == "Character")
            if rim.any():
                db, _ = cKDTree(P[rim]).query(P)
                s_ = ease(0, 0.014, db)[:, None]
                ds, ni = cKDTree(sk["P"]).query(P2)
                on_skin = sk["P"][ni] - sk["N"][ni] * 0.0015
                P2 = P2 * s_ + on_skin * (1 - s_)
                print(
                    "   rim",
                    int(rim.sum()),
                    "stood off the skin by up to",
                    np.round(1000 * np.quantile(ds[rim], [0.5, 0.95]), 1),
                    "mm",
                )
        fe = np.stack(
            [
                at(gr, flat(dr))
                for gr in (
                    im(n.astype("f4"))[2::4, 2::4, 0],
                    im(n.astype("f4"))[2::4, 2::4, 1],
                    im(n.astype("f4"))[2::4, 2::4, 2],
                )
            ],
            1,
        )
        N2 = normals(P2, q["I"])
        N2 *= np.sign((N2 * q["N"]).sum()) or 1
        mixn = (0.72 * on_)[:, None]
        N2 = unit(N2 * (1 - mixn) + unit(fe) * mixn)
        # hair that hangs clear of the head goes on in the colours it leaves the head with
        th = np.arccos(np.clip(dr[:, 1], -1, 1))
        fall = np.where(th > 1.8, 1.8 + (th - 1.8) * 0.3, th) if (on_ < 0.5).any() else th
        ph = np.arctan2(dr[:, 0], dr[:, 2])
        uv = flat(np.stack([np.sin(fall) * np.sin(ph), np.cos(fall), np.sin(fall) * np.cos(ph)], 1))
        C = acc(j, b, q["p"]["attributes"]["COLOR_0"]).astype("f8")
        C = C / full if C.max() > 1.01 else C
        al = C[:, 3:4] if C.shape[1] > 3 else np.ones((len(C), 1))
        f = np.clip(1 - 0.62 * ease(0.0025, 0.013, deepness) * on_, 0, 1) if q is lay and not curly else np.ones(len(C))
        f = f * (1 if q is lay else 0.72)
        new.append((q, P2, N2, uv, np.concatenate([np.repeat(f[:, None], 3, 1), al], 1)))
    return pic, new


def upheld(parts):
    """stands a staff upright and clear of its bearer, as the clips carry it: at rest it lies across the palm"""
    own = [q for q in parts if re.search("staff|orb|ball", q["n"])]
    if not own:
        return
    wood, orb = (next(q for q in own if end in q["n"]) for end in ("staff", "orb"))
    c = wood["X"].mean(0)
    turn = Ro.align_vectors([[0, 1, 0]], [unit(orb["X"].mean(0) - c)])[0].as_matrix()
    for q in own:
        q["X"] = (q["X"] - c) @ turn.T + c + [-0.3, 0, 0.2]
        q["M"] = turn @ q["M"]


def sky_on(N, P, occ):
    """how much of the sky each place has, by the way it faces"""
    sky = np.zeros(len(P), "f4")
    tot = 0
    GA = np.pi * (3 - 5**0.5)
    for i in range(30):
        y = 1 - (i + 0.5) / 30 * 1.12
        r = np.sqrt(max(0, 1 - y * y))
        D = np.array([r * np.cos(i * GA), y, r * np.sin(i * GA)])
        w = 0.35 + 0.65 * max(y, 0)
        sky += w * np.maximum(N @ D, 0) * shade_from(D, P, occ).astype("f4")
        tot += w * 0.5
    return sky / (tot * 0.62)


def lamp_on(N, front, P, occ, jit, n):
    """the lamp high to one side on what faces ahead, and its twin behind on the rest, their shadows softened by n rays"""
    key = np.zeros(len(P), "f4")
    for z, wt in ((1, front), (-1, 1 - front)):
        K = np.array([-0.24, 0.86, 0.46 * z])
        K /= np.linalg.norm(K)
        sh = 0
        for i in range(n):
            sh = sh + shade_from(K + jit[i], P, occ)
        key += wt * np.clip((N @ K + 0.16) / 1.16, 0, 1) * (0.10 + 0.90 * sh / n)
    return key


def toned(N, P, occ, jit, want):
    """how light each place is under the lamp and the sky, the middle of them `want`; `occ` is what throws a shadow on them"""
    sky = sky_on(N, P, occ)
    key = lamp_on(N, ease(-0.30, 0.30, N[:, 2]), P, occ, jit * 0.14, 8)
    tone = 0.58 * key + 0.42 * sky - 0.12 * np.maximum(-N[:, 1], 0)
    lo, mid, hi = np.quantile(tone, [0.04, 0.5, 0.985])
    return np.where(tone < mid, want * np.clip((tone - lo) / (mid - lo), 0.12, 1), want + (0.92 - want) * np.clip((tone - mid) / (hi - mid), 0, 1.1))


def warmed(a, tone, lift=1.0):
    """colours as that light leaves them: deep and warm in the shade, and pale where it falls full"""
    t = tone[:, None]
    deep = np.power(a, 1.2) * np.array([0.50, 0.43, 0.38])
    lite = a + (1 - a) * np.array([0.20, 0.16, 0.10]) * lift
    return np.where(t < 0.5, deep + (a - deep) * ease(0, 0.5, t), a + (lite - a) * ease(0.5, 1, t))


def furred(q, C, occ, jit, o):
    """tufts of fur lit point by point, for their colours are their points' own; other tufts throw no shadow on them"""
    N = unit(np.einsum("vab,vb->va", q["M"], q["N"]))
    tone = toned(N, q["X"] + N * 0.010, occ, jit, o.get("mid_fur", 0.46))
    return np.c_[np.power(warmed(srgb(C[:, :3]), tone, o.get("lift_fur", 1.0)), 2.2), np.ones(len(C))]


def run(v, book, folder):
    t0 = time.time()
    man = json.loads(Path(book).read_text())["people"][v]
    o = man.get("light", {})
    j, b = load(Path(folder) / ("beast.glb" if "beast" in man else "laid.glb" if "remains" in man else "pigment.glb"))
    B = Body(j, b)
    W = worlds(j, b, "Standing-Idle", 1.0)
    sk = j["skins"]
    seed = man.get("seed") or int(v)
    rng = np.random.default_rng(seed)
    parts = []
    for n in j["nodes"]:
        if "mesh" not in n:
            continue
        p = j["meshes"][n["mesh"]]["primitives"][0]
        a = p["attributes"]
        P = acc(j, b, a["POSITION"]).astype("f8")
        I = acc(j, b, p["indices"]).reshape(-1, 3).astype("i8")
        S = sk[n["skin"]]
        ib = acc(j, b, S["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)
        J = np.stack([W[q] for q in S["joints"]]) @ ib
        w = acc(j, b, a["WEIGHTS_0"]).astype("f8")
        w /= w.sum(1, keepdims=True)
        Ji = acc(j, b, a["JOINTS_0"]).astype(int)
        M = np.einsum("vk,vkab->vab", w, J[Ji])
        X = np.einsum("vab,vb->va", M[:, :3, :3], P) + M[:, :3, 3]
        parts.append(
            dict(
                n=n["name"],
                p=p,
                P=P,
                I=I,
                M=M[:, :3, :3],
                X=X,
                J=J,
                Ji=Ji,
                w=w,
                uv=acc(j, b, a["TEXCOORD_0"]) if "TEXCOORD_0" in a else None,
                N=acc(j, b, a["NORMAL"]).astype("f8"),
            )
        )
    upheld(parts)
    fresh = {}
    waist = next((q for q in parts if ".belt." in q["n"] or "sash" in q["n"]), None)
    y0 = float(np.median(waist["P"][:, 1])) if waist else float(B["spine_01"][1])
    for q in parts:
        if re.search("^garment.(tunic|skirt|shirt)$", q["n"]):
            P1, N1 = pleats(q["P"], q["I"], q["N"], q["uv"], y0)
            mv = np.linalg.norm(P1 - q["P"], axis=1)
            q["X"] = q["X"] + np.einsum("vab,vb->va", q["M"], P1 - q["P"])
            q["P"], q["N"] = P1, N1
            a = q["p"]["attributes"]
            Ji, w = follow(P1, q["I"], q["uv"], q["Ji"], q["w"], len(q["J"]), y0)
            M = np.einsum("vk,vkab->vab", w, q["J"][Ji])
            q["M"] = M[:, :3, :3]
            q["X"] = np.einsum("vab,vb->va", q["M"], P1) + M[:, :3, 3]
            fresh[a["JOINTS_0"]] = Ji.astype("<u2")
            fresh[a["WEIGHTS_0"]] = w
            fresh[a["POSITION"]] = P1
            fresh[a["NORMAL"]] = N1
            print(
                f"  {v} {q['n']} pleats moved up to {1000 * np.quantile(mv, 0.99):.1f} mm, {time.time() - t0:.1f} s",
                flush=True,
            )
    # what stands in the light: every surface, as points under 3 mm apart
    occ, smooth = [], []
    for q in parts:
        if re_eye.search(q["n"]) or ".flame" in q["n"]:
            continue
        T = q["X"][q["I"]]
        e = np.linalg.norm(np.cross(T[:, 1] - T[:, 0], T[:, 2] - T[:, 0]), axis=1) / 2
        k = rng.choice(len(T), int(min(900000, e.sum() / 2.4e-6)), p=e / e.sum())
        r = np.sqrt(rng.random((len(k), 1)))
        s = rng.random((len(k), 1))
        occ.append(T[k, 0] * (1 - r) + T[k, 1] * r * (1 - s) + T[k, 2] * r * s)
        if ".fur" not in q["n"]:
            smooth.append(occ[-1])
    occ, smooth = (np.concatenate(v).astype("f4") for v in (occ, smooth))
    maps = {}
    jit = np.random.default_rng(seed + 9).normal(0, 1, (10, 3))
    print(f"  {v} {len(occ)} points stand in the light, {time.time() - t0:.1f} s", flush=True)
    for q in parts:
        m = j["materials"][q["p"]["material"]]
        tx = m.get("pbrMetallicRoughness", {}).get("baseColorTexture")
        nm = q["n"]
        if tx is None or re_eye.search(nm) or nm.startswith("hair") or "lining" in nm or "shorts" in nm or ".fur" in nm:
            continue
        im = j["textures"][tx["index"]]["source"]
        bv = j["bufferViews"][j["images"][im]["bufferView"]]
        pic = Image.open(io.BytesIO(b[bv.get("byteOffset", 0) :][: bv["byteLength"]])).convert("RGB")
        pic = (
            pic.resize((2048, 2048), Image.LANCZOS)
            if pic.size[0] == 1024 and re.search(o.get("fine", "tunic|shirt$|skirt"), nm)
            else pic
        )
        S = pic.size[0]
        alb = np.asarray(pic, "f4").reshape(-1, 3) / 255
        s0 = min(S, 1024)
        k, tri, wa, wb = raster(q["uv"], q["I"], s0)
        f = q["I"][tri]
        ww = np.stack([wa, wb, 1 - wa - wb], 1)
        mixv = lambda x: np.einsum("tk,tk...->t...", ww, x[f]).astype("f4")
        p0 = mixv(q["P"])
        X = mixv(q["X"])
        n0 = unit(mixv(q["N"]))
        M = mixv(q["M"])
        skin = nm == "Character"
        cloth = nm.startswith("garment.") and not re_hard.search(nm)
        metal = ".plate." in nm
        bone = ".bone" in nm
        kind = "skin" if skin else "cloth"
        # creases and muscle bend the light, not the mesh
        if skin or cloth:
            e = 0.0016
            h = height(p0, nm, B, o, y0, seed)
            G = np.stack([(height(p0 + np.eye(3)[c] * e, nm, B, o, y0, seed) - h) / e for c in range(3)], 1).astype(
                "f4"
            )
            G -= (G * n0).sum(1, keepdims=True) * n0
            if skin:
                head = ease(B["neck_01"][1] + 0.055, B["neck_01"][1] + 0.10, p0[:, 1]) * (np.abs(p0[:, 0]) < 0.13)
                G *= (1 - head)[:, None]
                h = h * (1 - head)
            gl = np.linalg.norm(G, axis=1, keepdims=True)
            G = G / (1 + gl * 0.45)
            n1 = unit(n0 - o.get("bend_" + kind, 2.1 if skin else 1.7) * G)
        else:
            h = np.zeros(len(k), "f4")
            n1 = n0
        N = unit(np.einsum("tab,tb->ta", M, n1))
        Ng = unit(np.einsum("tab,tb->ta", M, n0))
        # the sky, the lamp high to one side, and its twin behind
        P3 = X + Ng * 0.004
        sky = sky_on(N, P3, occ)
        front = ease(-0.30, 0.30, Ng[:, 2])
        if skin or metal:
            # hollows and ridges of the features, from the difference between each place and its surroundings
            g_ = np.zeros((s0 * s0, 3), "f4")
            g_[k] = Ng
            on_ = np.zeros(s0 * s0, "f4")
            on_[k] = 1
            soft = (
                np.stack([gaussian_filter(g_[:, c].reshape(s0, s0), s0 / 1024 * 7) for c in range(3)], -1)
                / np.maximum(gaussian_filter(on_.reshape(s0, s0), s0 / 1024 * 7), 1e-3)[..., None]
            )
            soft = soft.reshape(-1, 3)[k]
        if skin:
            relief = ((Ng - soft) @ np.array([-0.30, 0.85, 0.35])) * head
        key = lamp_on(N, front, P3, occ, jit * (0.17 if skin else 0.10), 10 if skin else 8)
        view = unit(Ng * [1, 0.35, 1])
        K = unit(
            np.stack(
                [
                    np.full(len(k), -0.24),
                    np.full(len(k), 0.86),
                    0.46 * np.sign(Ng[:, 2]) * np.minimum(1, np.abs(Ng[:, 2]) * 3),
                ],
                1,
            )
        )
        H = unit(K + view)
        gloss = np.maximum((N * H).sum(1), 0)
        s = (np.power(gloss, 26) * 0.55 + np.power(gloss, 7) * 0.16 if skin else np.power(gloss, 9) * 0.22) * np.clip(
            key * 1.6 - 0.25, 0, 1
        )
        lift = np.clip(h / (0.004 if skin else 0.005), -1, 1)
        turn = N[:, 0] * 0.30 + np.power(np.abs(Ng[:, 0]), 1.5) * 0.55
        tone = (
            0.62 * key
            + 0.36 * sky
            - 0.30 * turn
            - 0.16 * np.maximum(-N[:, 1], 0)
            + o.get("ridge_" + kind, 0.19 if skin else 0.17) * lift
            + (o.get("features", 1.0) * relief if skin else 0)
        )
        if skin:
            for e_ in ("eye.L", "eye.R"):
                v_ = p0 - B[e_]
                out_ = np.exp(-(((v_[:, 0] / 0.021) ** 2 + ((v_[:, 1] - 0.004) / 0.0135) ** 2) ** 1.2))
                tone = tone - 0.34 * out_ * head
        lo, mid, hi = np.quantile(tone, [0.04, 0.5, 0.985])
        want = o.get("mid_" + kind, 0.43 if skin else 0.44)
        tone = np.where(
            tone < mid,
            want * np.clip((tone - lo) / (mid - lo), 0, 1.0),
            want + (0.96 - want) * np.clip((tone - mid) / (hi - mid), 0, 1.1),
        )
        amt = o.get("amount", 1.0) * (1 if skin or cloth or bone else 0.7)
        tone = want + (tone - want) * amt
        if metal:
            tone = mirrored(Ng, soft) * (0.35 + 0.65 * np.clip(sky * 1.1, 0, 1)) * 0.62 + 0.38 * tone
        if skin:
            tone = np.where(head > 0.5, want + 0.06 + (tone - want) * o.get("face", 1.2), tone)
            # a hood's shade, deepest at the brow
            tone = tone - o.get("shade", 0) * head * ease(B["head"][1] - 0.03, B["head"][1] + 0.09, p0[:, 1])
        if skin or cloth:
            sl = np.clip(gl[:, 0] * o.get("line_" + kind, 0.9 if skin else 0.6), 0, 1) * np.clip(-lift, 0, 1)
            tone = tone - (0.30 if skin else 0.26) * sl * (1 - head if skin else 1)
        # broad shadow keeps its colour; only the creases go deep
        px = float(np.median(np.linalg.norm(np.diff(p0[:4000], axis=0), axis=1)))
        if skin or cloth or nm in o.get("as", {}):
            on_ = np.zeros(s0 * s0, "f4")
            on_[k] = 1
            on_ = on_.reshape(s0, s0)
            g_ = np.zeros((s0 * s0, 1), "f4")
            g_[k, 0] = tone
            wide = spread(g_.reshape(s0, s0, 1), on_, 0.012 / px).ravel()[k]
            tone = tone - wide
            wide = want + (wide - want) * (1.0 if skin else 0.95 if "skirt" in nm else o.get("broad", 1.08))
            tone = tone + wide
            fl_ = o.get("floor_" + kind, 0.16 if skin else 0.22)
            soft_ = fl_ + 0.10 * np.logaddexp(0, (wide - fl_) / 0.10)
            tone = soft_ + (tone - wide) * (1.0 if skin else 1.15)
        # strokes run along the edges of light and shadow, and where there are none along the form
        down = np.array([0, -1, 0.0]) - n0 * (-n0[:, 1:2])
        lead = unit(np.cross(n0, down)) if skin or not cloth else unit(down)
        tone, fold, _ = (
            flow(
                tone,
                p0,
                n0,
                lead,
                k,
                s0,
                (0.050 if "skirt" in nm else 0.022 if cloth else 0.010),
                (6.0 if skin else 3.0),
            )
            if skin or cloth
            else (tone, lead, 0)
        )
        bounce = np.clip(-N[:, 1] - 0.05, 0, 1) * 0.55 * np.clip(sky * 1.4, 0, 1)
        lo_ = dict(tone=tone, s=s, bounce=bounce, fold=fold)
        if s0 != S:
            miss = np.ones(s0 * s0, bool)
            miss[k] = False
            ix = distance_transform_edt(miss.reshape(s0, s0), return_distances=False, return_indices=True)
            k, tri, wa, wb = raster(q["uv"], q["I"], S)
            f = q["I"][tri]
            ww = np.stack([wa, wb, 1 - wa - wb], 1)
            p0 = mixv(q["P"])
            n0 = unit(mixv(q["N"]))
            yy = np.clip(((k // S) + 0.5) * s0 / S - 0.5, 0, s0 - 1.001)
            xx = np.clip(((k % S) + 0.5) * s0 / S - 0.5, 0, s0 - 1.001)
            old = np.nonzero(~miss)[0]

            def up(v):
                g = np.zeros((s0 * s0,) + v.shape[1:], "f4")
                g[old] = v
                g = g.reshape((s0, s0) + v.shape[1:])[ix[0], ix[1]]
                y = yy.astype(int)
                x = xx.astype(int)
                fy = (yy - y).astype("f4")
                fx = (xx - x).astype("f4")
                if v.ndim > 1:
                    fy = fy[:, None]
                    fx = fx[:, None]
                return (g[y, x] * (1 - fx) + g[y, x + 1] * fx) * (1 - fy) + (
                    g[y + 1, x] * (1 - fx) + g[y + 1, x + 1] * fx
                ) * fy

            tone, s, bounce, fold = (up(lo_[q_]) for q_ in ("tone", "s", "bounce", "fold"))
            fold = unit(fold)
            head = (
                ease(B["neck_01"][1] + 0.055, B["neck_01"][1] + 0.10, p0[:, 1]) * (np.abs(p0[:, 0]) < 0.13)
                if skin
                else 0
            )
        a = alb[k] * (np.array(o.get("skin", [1, 1, 1]), "f4") if skin else 1)
        if skin and ("lips" in o or "sunk" in o):
            a = deathly(a, p0, B, o)
        if skin and "scar" in o:
            a = scarred(a, p0, B, o["scar"])
        if skin and "daub" in o:
            a = daubed(a, p0, B, o["daub"])
        # laid as strokes: broad ones block in the planes, small ones pick out the forms
        size = o.get("size", 1.0) * (1 if not skin else 0.62)
        r = tone.copy()
        hue = np.zeros(len(k), "f4")
        for L_, W_, st, mx, fl in ((0.034, 0.0062, 0.0088, 0.55, 0.05), (0.021, 0.0028, 0.0048, 0.62, 0.04)):
            if not (skin or cloth):
                L_, W_, st = L_ * 0.6, W_ * 0.6, st * 0.6
            who, edge, br = strokes(p0, n0, fold, L_ * size, W_ * size, rng, st * size, stray=0.16 if skin else 0.10)
            st_t = tone[who] + fl * h3(who, who * 0, who * 0, 3).astype("f4")
            near_ = np.exp(-(((tone[who] - tone) / 0.13) ** 2))
            fine = mx * ((1 - head * 0.55) * (1.0 if W_ > 0.004 else 0.55) if skin else 1.0) * near_
            cover = fine * np.clip(0.55 + edge * 1.1 + 0.30 * br, 0, 1)
            r = r * (1 - cover) + st_t * cover
            hue = hue * (1 - cover) + cover * h3(who, who * 0, who * 0, 9).astype("f4")
        if cloth:
            r = mend(r, p0, n0, k, S)
        r = np.clip(r, 0, 1.02)
        if metal:
            col = steel(a, r, p0, seed)
        else:
            col = paint(
                a,
                r * (1 - 0.10 * head) if skin else r,
                # no blood shows through a skin of stone, and it does through a horse's coat
                o.get("as", {}).get(nm, kind),
                o,
                s * o.get("gloss_" + kind, 1.0) * ((1 - 0.55 * head) if skin else 1),
                bounce * (1 if skin else 0.45),
                lum(a.mean(0)[None])[0] > 0.42 or a.mean(0)[2] > a.mean(0)[0],
            )
        if skin:
            la = lum(a)
            fm = np.median(la[head > 0.5]) if (head > 0.5).any() else 1.0
            drawn = np.clip(la / fm, 0.12, 1.15)
            col = col * (1 - head[:, None] * (1 - np.power(drawn, 1.15)[:, None]))
        half = 1 - np.abs(np.clip(r, 0, 1) * 2 - 1)
        col = col * (
            1
            + hue[:, None]
            * half[:, None]
            * (np.array([0.10, 0.0, -0.10]) if not skin else np.array([0.07, -0.01, -0.06]))
        )
        out = np.zeros((S * S, 3), "f4")
        out[k] = np.clip(col, 0, 1)
        miss = np.ones(S * S, bool)
        miss[k] = False
        ix = distance_transform_edt(miss.reshape(S, S), return_distances=False, return_indices=True)
        out = out.reshape(S, S, 3)[ix[0], ix[1]]
        maps[im] = Image.fromarray((out * 255 + 0.5).astype("u1"))
        print(
            f"  {v} {nm} {S}px {len(k)} texels, tone {lo:.2f} {mid:.2f} {hi:.2f}, {time.time() - t0:.1f} s", flush=True
        )
    over = {}
    for q in parts:
        if ".fur" in q["n"]:
            i = q["p"]["attributes"]["COLOR_0"]
            over[i] = furred(q, acc(j, b, i).astype("f8"), smooth, jit, o)

    def app(C, **kw):
        nonlocal b
        b = b + b"\0" * (-len(b) % 4)
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(b), "byteLength": C.size * 4})
        j["accessors"].append(
            {
                "bufferView": len(j["bufferViews"]) - 1,
                "componentType": 5126,
                "count": len(C),
                "type": "VEC%d" % C.shape[1],
                **kw,
            }
        )
        b = b + C.astype("<f4").tobytes()
        return len(j["accessors"]) - 1

    pic, new = hair(parts, B, W, j, b, occ, seed, o) if any(q["n"] in ("hair.main", "hair.scalp") for q in parts) else (None, [])
    if new:
        f = io.BytesIO()
        pic.save(f, "PNG", compress_level=1)
        f = f.getvalue()
        b = b + b"\0" * (-len(b) % 4)
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(b), "byteLength": len(f)})
        b = b + f + b"\0" * (-len(f) % 4)
        j["images"].append({"mimeType": "image/png", "bufferView": len(j["bufferViews"]) - 1})
        j["textures"].append({"source": len(j["images"]) - 1})
        ht = len(j["textures"]) - 1
    for q, P2, N2, uv, C in new:
        a = q["p"]["attributes"]
        a.pop("TANGENT", None)
        m = j["materials"][q["p"]["material"]]
        a.update(
            POSITION=app(P2, min=P2.min(0).tolist(), max=P2.max(0).tolist()),
            NORMAL=app(N2),
            TEXCOORD_0=app(uv),
            COLOR_0=app(C),
        )
        j["materials"].append(
            {
                "name": m.get("name", "hair"),
                "doubleSided": m.get("doubleSided", False),
                "pbrMetallicRoughness": {
                    "baseColorFactor": [1, 1, 1, 1],
                    "metallicFactor": 0,
                    "roughnessFactor": 0.92,
                    "baseColorTexture": {"index": ht},
                },
                **({"alphaMode": m["alphaMode"]} if m.get("alphaMode") == "BLEND" else {}),
            }
        )
        q["p"]["material"] = len(j["materials"]) - 1
    print(f"  {v} {len(new)} parts of hair painted, {time.time() - t0:.1f} s", flush=True)
    for q in parts:
        a = q["p"]["attributes"]
        if q["n"].lower().startswith("eye") and "COLOR_0" in a and a["COLOR_0"] not in over:
            C = acc(j, b, a["COLOR_0"]).astype("f8")
            ct = j["accessors"][a["COLOR_0"]]["componentType"]
            C = C / np.iinfo(CT[ct]).max if ct != 5126 and C.max() > 1.01 else C
            y = q["P"][:, 1]
            y = (y - y.min()) / (y.max() - y.min())
            C[:, :3] *= (0.74 - 0.34 * ease(0.52, 0.72, y))[:, None]
            over[a["COLOR_0"]] = C
    for i, C in fresh.items():
        ac = j["accessors"][i]
        C = C if C.dtype == "<u2" else C.astype("<f4")
        ac.update(
            componentType=5123 if C.dtype == "<u2" else 5126,
            byteOffset=0,
            type="VEC%d" % C.shape[1],
            min=C.min(0).tolist(),
            max=C.max(0).tolist(),
        )
        ac.pop("normalized", None)
        b = b + b"\0" * (-len(b) % 4)
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(b), "byteLength": C.nbytes})
        ac["bufferView"] = len(j["bufferViews"]) - 1
        b = b + C.tobytes()
    for i, C in over.items():
        ac = j["accessors"][i]
        ac.update(componentType=5126, byteOffset=0)
        ac.pop("normalized", None)
        ac.pop("min", None)
        ac.pop("max", None)
        j["bufferViews"].append({"buffer": 0, "byteOffset": len(b), "byteLength": C.size * 4})
        ac["bufferView"] = len(j["bufferViews"]) - 1
        b = b + C.astype("<f4").tobytes()
    # write the pictures back
    nb = bytearray()
    img = {im["bufferView"]: i for i, im in enumerate(j["images"])}
    for i, bv in enumerate(j["bufferViews"]):
        if i in img and img[i] in maps:
            f = io.BytesIO()
            maps[img[i]].save(f, "PNG", compress_level=1)
            data = f.getvalue()
            j["images"][img[i]]["mimeType"] = "image/png"
        else:
            data = b[bv.get("byteOffset", 0) :][: bv["byteLength"]]
        nb += b"\0" * (-len(nb) % 4)
        bv["byteOffset"] = len(nb)
        bv["byteLength"] = len(data)
        nb += data
    nb += b"\0" * (-len(nb) % 4)
    j["buffers"][0]["byteLength"] = len(nb)
    s = json.dumps(j).encode()
    s += b" " * (-len(s) % 4)
    (Path(folder) / "lit.glb").write_bytes(
        b"glTF"
        + struct.pack("<II", 2, 28 + len(s) + len(nb))
        + struct.pack("<I", len(s))
        + b"JSON"
        + s
        + struct.pack("<I", len(nb))
        + b"BIN\0"
        + bytes(nb)
    )
    print(v, "lit in", round(time.time() - t0, 1), "s")


if __name__ == "__main__":
    run(*sys.argv[1:])
